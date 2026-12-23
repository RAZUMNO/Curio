using System.Buffers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Curio.Core.Export;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Library;
using Curio.Core.Tags;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Export;

/// <summary>
/// Writes the planned files of an export (spec §8.3, §8.4), the only code that writes outside the library. It never
/// overwrites, and the only files it deletes are its own temporary ones (<c>~curio-&lt;token&gt;-&lt;seq&gt;.part</c>).
/// Every folder it writes into is, by its real path, inside the real target and outside the library.
/// <para>
/// Each file gets one outcome in <c>export_items.done</c>, and the rest go on. A full target disk and a target that is gone
/// set this job aside (<see cref="ExportSetAsideException"/>); a files folder that is not there pauses the type. Either way
/// the job continues later with the same names.
/// </para>
/// </summary>
public sealed class ExportJob(LibrarySession session, ExportPlanner planner, TagService tags, IMarkOfTheWeb motw, IFreeSpace space, IFinalPaths finals)
{
    public const string JobType = "export";

    /// <summary>Above imports, so that an export does not wait for thousands of them.</summary>
    public const int Priority = 1;

    public const string DiskFullReason = "disk_full";
    public const string TargetMissingReason = "export_target_missing";

    /// <summary>The <c>last_error</c> of an export that is set aside.</summary>
    public static IReadOnlyList<string> SetAsideReasons { get; } = [DiskFullReason, TargetMissingReason];

    /// <summary>The <c>last_error</c> of an export of a folder that was deleted before its names were planned.</summary>
    public const string FolderGoneReason = "export_folder_gone";

    /// <summary>
    /// The <c>last_error</c> of an export whose pattern no longer works when its names are planned: a tag group it names was
    /// deleted meanwhile.
    /// </summary>
    public const string PatternInvalidReason = "export_pattern_invalid";

    /// <summary>An export that ended only until its target can be written to again.</summary>
    public static bool IsSetAside(JobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job is { Type: JobType, State: JobState.Failed, LastError: { } error } && SetAsideReasons.Contains(error);
    }

    // export_items.done
    public const string Exported = "exported";
    public const string AlreadyThere = "already_there";
    public const string Renamed = "renamed";
    public const string Missing = "missing";
    public const string Damaged = "damaged";
    public const string InTrash = "in_trash";
    public const string Gone = "gone";
    public const string Failed = "failed";

    // export_items.detail of a failed file (and ExportPlanner.PathTooLong)
    public const string OutsideTarget = "outside_target";
    public const string NotAFolder = "not_a_folder";
    public const string NameTaken = "name_taken";
    public const string BadName = "bad_name";
    public const string AccessDenied = "access_denied";
    public const string IoFailed = "io_failed";
    public const string TooLarge = "file_too_large";

    // export_items.text_file
    public const string TextWritten = "written";
    public const string TextLeftAlone = "left_alone";
    public const string TextFailed = "failed";

    // HRESULT_FROM_WIN32(ERROR_FILE_TOO_LARGE): what the drive's format cannot hold.
    private const int ErrorFileTooLarge = unchecked((int)0x800700DF);

    private const int MaxNames = 1_000;
    private const int BufferBytes = 1 << 20;

    private static readonly StringComparison PathCase =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>The payload of a new job: the request and a token of its own.</summary>
    public static string Payload(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return JsonSerializer.Serialize(
            request.ToPayload() with { Token = RandomNumberGenerator.GetHexString(8, lowercase: true) }, JobJson.Default.ExportJobPayload);
    }

    public JobHandler AsJobHandler() => async (job, progress, ct) =>
    {
        await RunAsync(job, progress, ct).ConfigureAwait(false);
        return null;
    };

    /// <summary>
    /// Removes the temporary file that a cancelled export may have left: that of its first file without an outcome. Nothing
    /// for a job that is not a cancelled export, or whose target or folder is not there or not to be written into.
    /// </summary>
    public Task SweepAsync(long jobId) => Task.Run(() =>
    {
        ExportJobPayload? payload;
        Item? item;
        using (var c = session.Db.OpenReader())
        {
            using (var cmd = c.Cmd("SELECT payload FROM jobs WHERE id = $id AND type = $type AND state = 'cancelled'")
                       .P("$id", jobId).P("$type", JobType))
            {
                if (cmd.ExecuteScalar() is not string json) return;
                payload = Read(json);
            }

            item = Pending(c, jobId, 1).FirstOrDefault();
        }

        if (payload?.Token is not { } token || item is null) return;
        if (RealTarget(payload.Target) is { } target) RemoveLeftPart(jobId, target, token, item);
    });

    // The temporary file that a run which stopped may have left for `item`, if its folder is there and may be written into.
    // `target` is a real path.
    private void RemoveLeftPart(long jobId, string target, string token, Item item)
    {
        try
        {
            if (Parts(item.Path) is not { } parts) return;
            var (folder, failure) = Folder(target, parts, new ExportWalls(session.Layout, finals), create: false);
            if (failure is null) DeletePart(Path.Combine(folder, PartName(token, item.Seq)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"A temporary file of export {jobId} stays: {e.Message}");
        }
    }

    /// <summary><see cref="SweepAsync"/> for every cancelled export with files left: at open.</summary>
    public async Task SweepCancelledAsync()
    {
        var jobs = new List<long>();
        using (var c = session.Db.OpenReader())
        using (var cmd = c.Cmd("""
                   SELECT id FROM jobs j WHERE type = $type AND state = 'cancelled'
                      AND EXISTS (SELECT 1 FROM export_items WHERE job_id = j.id AND done IS NULL)
                   """).P("$type", JobType))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) jobs.Add(r.GetInt64(0));
        }

        foreach (var job in jobs) await SweepAsync(job).ConfigureAwait(false);
    }

    private async Task RunAsync(JobRecord job, IProgress<double> progress, CancellationToken ct)
    {
        var payload = Read(job.Payload);
        if (payload?.Token is not { } token) throw new InvalidOperationException("The export job has no readable payload.");
        var request = ExportRequest.From(payload);
        try
        {
            await planner.PlanAsync(job.Id, request, ct).ConfigureAwait(false);
            session.Crash.Hit(CrashPoint.ExportAfterPlan);
            RequireFilesRoot();
            var target = RealTarget(request.Target) ?? throw new ExportSetAsideException(TargetMissingReason);
            List<Item> items;
            using (var c = session.Db.OpenReader()) items = Pending(c, job.Id, -1);
            // Its file may be gone or in the Trash by now: then nothing below would come to its folder.
            if (items.Count > 0) RemoveLeftPart(job.Id, target, token, items[0]);
            var run = new Run(job.Id, request, token, target);
            if (request.TextFiles) LoadNames(run);
            try
            {
                for (var i = 0; i < items.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await OneAsync(run, items[i], ct).ConfigureAwait(false);
                    progress.Report((i + 1) / (double)items.Count);
                }
            }
            finally
            {
                // Once more, when whatever held them has likely let go.
                foreach (var part in run.Left) TryDeletePart(part);
            }
        }
        catch (ExportSetAsideException)
        {
            ct.ThrowIfCancellationRequested();   // cancelled is cancelled, whatever else went wrong
            throw;
        }
        catch (Exception e) when (e is SqliteException && DiskFull.Is(e))
        {
            // The library's own disk: that holds every export.
            throw new PauseQueueException(JobScheduler.StoreErrorReason, e);
        }
        catch (Exception e) when (DiskFull.Is(e))
        {
            ct.ThrowIfCancellationRequested();
            throw new ExportSetAsideException(DiskFullReason, e);
        }
    }

    // Every name the job's rows have or were given, so that no numbered name takes one, or its text file.
    private void LoadNames(Run run)
    {
        using var c = session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT rel_path, done, detail FROM export_items WHERE job_id = $job").P("$job", run.Job);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var path = r.GetString(0);
            run.Take(path);
            if (r.GetStringOrNull(1) == Renamed && r.GetStringOrNull(2) is { } name)
                run.Take(path[..(path.LastIndexOf('/') + 1)] + name);
        }
    }

    private async Task OneAsync(Run run, Item item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Result result;
        try
        {
            result = await WriteAsync(run, item, ct).ConfigureAwait(false);
        }
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && !DiskFull.Is(e))
        {
            // Whatever this was, a drive that is gone is not this file's failure.
            if (!Directory.Exists(run.Request.Target)) throw new ExportSetAsideException(TargetMissingReason, e);
            if (!session.ProveFilesRoot()) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason, e);
            System.Diagnostics.Trace.TraceWarning($"Export of file {item.File} failed: {e.Message}");
            result = new Result(Failed, e is UnauthorizedAccessException ? AccessDenied : IoFailed);
        }

        // Not ct: what was written is recorded.
        await session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(
                    "UPDATE export_items SET done = $done, detail = $detail, text_file = $text WHERE job_id = $job AND seq = $seq", tx)
                .P("$done", result.Done).P("$detail", result.Detail).P("$text", result.Text).P("$job", run.Job).P("$seq", item.Seq);
            return cmd.ExecuteNonQuery();
        }).ConfigureAwait(false);
    }

    private async Task<Result> WriteAsync(Run run, Item item, CancellationToken ct)
    {
        if (ReadFile(item.File) is not { } file) return new Result(Gone);
        if (file.Trashed) return new Result(InTrash);
        RequireFilesRoot();
        var stored = session.Layout.StoredPath(file.Sha, file.Ext);
        if (session.Files.Stat(stored) is not { } stat)
        {
            // Not there: the folder first (a drive pulled), then what became of the file meanwhile.
            if (!session.ProveFilesRoot()) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
            return ReadFile(item.File) is not { } now ? new Result(Gone) : new Result(now.Trashed ? InTrash : Missing);
        }

        if (!Directory.Exists(run.Request.Target)) throw new ExportSetAsideException(TargetMissingReason);
        if (Parts(item.Path) is not { } parts) return new Result(Failed, BadName);
        var walls = new ExportWalls(session.Layout, finals);
        var (folder, failure) = Folder(run.Target, parts, walls, create: true);
        if (failure is not null) return new Result(Failed, failure);

        var part = Path.Combine(folder, PartName(run.Token, item.Seq));
        DeletePart(part);
        var copied = false;
        var crashed = false;
        try
        {
            var relPath = item.Path;
            var next = 2;
            var lost = 0;   // renames that lost the name to another writer
            while (next <= MaxNames + 1 && lost < MaxNames)
            {
                var name = relPath[(relPath.LastIndexOf('/') + 1)..];
                var path = Path.Combine(folder, name);
                var done = relPath == item.Path ? Exported : Renamed;
                var detail = relPath == item.Path ? null : name;
                var there = Look(path);
                var ours = there == Entry.File && await HoldsAsync(path, file.Size, file.Sha.ToArray(), ct).ConfigureAwait(false);
                // A numbered name is chosen here, not by the plan: its text file must be free for this picture too.
                var usable = relPath == item.Path || !run.Request.TextFiles || TextIsFree(run, relPath, folder, ours);
                if (usable && there == Entry.Nothing)
                {
                    if (!copied)
                    {
                        if (space.AvailableBytes(folder) < file.Size + DiskFull.ReserveBytes) throw new ExportSetAsideException(DiskFullReason);
                        // Comparing names can have taken long: the folder is looked at again before anything is put into it.
                        // One that is gone is made level by level as before, never by the file store on the way.
                        if (!Directory.Exists(folder))
                        {
                            if (!Directory.Exists(run.Request.Target)) throw new ExportSetAsideException(TargetMissingReason);
                            var (again, why) = Folder(run.Target, parts, walls, create: true);
                            if (why is not null) return new Result(Failed, why);
                            if (!string.Equals(again, folder, PathCase)) return new Result(Failed, OutsideTarget);
                        }

                        if (!IsStillSafe(run, folder, walls)) return new Result(Failed, OutsideTarget);
                        var written = new StrongBox<long>();
                        try
                        {
                            if (!await CopyAsync(stored, part, file, written, ct).ConfigureAwait(false)) return new Result(Damaged);
                        }
                        catch (IOException e) when (e.HResult == ErrorFileTooLarge || (DiskFull.Is(e) && HasRoom(folder, file.Size - written.Value)))
                        {
                            // Said outright, or "full" with room to spare: this drive's format cannot hold a file this big (FAT32: 4 GB).
                            return new Result(Failed, TooLarge);
                        }

                        copied = true;
                        if (file.Zone is { } zone) motw.WriteZone(part, zone);
                        SetModified(part, stat.LastWriteMs);
                        session.Crash.Hit(CrashPoint.ExportAfterCopy);
                    }

                    ct.ThrowIfCancellationRequested();
                    if (!IsStillSafe(run, folder, walls)) return new Result(Failed, OutsideTarget);
                    if (!TryRename(part, path))
                    {
                        lost++;   // taken meanwhile: looked at again
                        continue;
                    }

                    copied = false;
                    session.Crash.Hit(CrashPoint.ExportAfterRename);
                }
                else if (usable && ours)
                {
                    done = relPath == item.Path ? AlreadyThere : Renamed;
                    if (copied)
                    {
                        // Another writer put these bytes there first: the text file needs the temporary name.
                        TryDeletePart(part);
                        copied = false;
                    }
                }
                else
                {
                    if (ExportNames.Numbered(run.Request.Target, item.Path, next++) is not { } numbered)
                        return new Result(Failed, ExportPlanner.PathTooLong);
                    relPath = numbered;
                    continue;
                }

                var text = run.Request.TextFiles ? await TextAsync(run, item, file, folder, name, walls).ConfigureAwait(false) : null;
                session.Crash.Hit(CrashPoint.ExportAfterText);
                if (run.Request.TextFiles) run.Take(relPath);
                return new Result(done, detail, text);
            }

            return new Result(Failed, NameTaken);
        }
        catch (SimulatedCrashException)
        {
            crashed = true;   // a real crash would leave the temporary file
            throw;
        }
        finally
        {
            if (!crashed && !TryDeletePart(part)) run.Left.Add(part);
        }
    }

    // Whether the picture at `relPath` may have its text file: no row of the job has either name, and no text file is there,
    // unless the picture there has our bytes (then it is this export's own, from before a restart).
    private static bool TextIsFree(Run run, string relPath, string folder, bool ours)
    {
        var textPath = TagTextFile.PathFor(relPath);
        return !run.Has(relPath) && !run.Has(textPath)
               && (ours || Look(Path.Combine(folder, textPath[(textPath.LastIndexOf('/') + 1)..])) == Entry.Nothing);
    }

    // The text file beside the picture named `name` (spec §8.4): written like it, and never over anything.
    // No cancellation: the picture is there, and its outcome is recorded with its text file.
    private async Task<string?> TextAsync(Run run, Item item, FileRow file, string folder, string name, ExportWalls walls)
    {
        var textName = TagTextFile.PathFor(name);
        // A stored ".txt" file is its own text file's name.
        if (string.Equals(textName, name, StringComparison.OrdinalIgnoreCase)) return TextLeftAlone;
        string lines;
        using (var c = session.Db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
        {
            var shown = TagTextFile.Read(c, tx, [item.File], tags.Graph, []);
            lines = TagTextFile.Lines(shown.TryGetValue(item.File, out var own) ? own : [], file.Rating);
        }

        if (lines.Length == 0) return null;
        var bytes = Encoding.UTF8.GetBytes(lines);
        var path = Path.Combine(folder, textName);
        var part = Path.Combine(folder, PartName(run.Token, item.Seq));
        var sha = SHA256.HashData(bytes);
        try
        {
            if (Look(path) == Entry.Nothing)
            {
                if (!IsStillSafe(run, folder, walls)) return TextFailed;
                var stream = session.Files.CreateNew(part);
                await using (stream.ConfigureAwait(false))
                {
                    await stream.WriteAsync(bytes).ConfigureAwait(false);
                    session.Files.Flush(stream);
                }

                if (!IsStillSafe(run, folder, walls)) return TextFailed;
                if (TryRename(part, path)) return TextWritten;
            }

            return Look(path) == Entry.File && await HoldsAsync(path, bytes.Length, sha, CancellationToken.None).ConfigureAwait(false)
                ? TextWritten
                : TextLeftAlone;
        }
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException) && !DiskFull.Is(e) && Directory.Exists(run.Request.Target))
        {
            System.Diagnostics.Trace.TraceWarning($"The text file of file {item.File} was not written: {e.Message}");
            return TextFailed;
        }
    }

    // False when the stored bytes are not the file's.
    private async Task<bool> CopyAsync(string stored, string part, FileRow file, StrongBox<long> written, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferBytes);
        long size = 0;
        try
        {
            var source = session.Files.OpenRead(stored);
            await using (source.ConfigureAwait(false))
            {
                var copy = session.Files.CreateNew(part);
                await using (copy.ConfigureAwait(false))
                {
                    int read;
                    while (size <= file.Size && (read = await source.ReadAsync(buffer.AsMemory(0, BufferBytes), ct).ConfigureAwait(false)) > 0)
                    {
                        sha.AppendData(buffer, 0, read);
                        await copy.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        size += read;
                        written.Value = size;
                    }

                    session.Files.Flush(copy);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return size == file.Size && sha.GetHashAndReset().AsSpan().SequenceEqual(file.Sha.ToArray());
    }

    // False also when the free space cannot be told: then a full disk is taken at its word.
    private bool HasRoom(string folder, long left)
    {
        var free = space.AvailableBytes(folder);
        return free != long.MaxValue && free > left + DiskFull.ReserveBytes;
    }

    // Whether the file at `path` has exactly these bytes. One that cannot be read counts as different, on purpose: the
    // name is left to it and the next one is taken, which at worst writes a second copy and never touches the first.
    private async Task<bool> HoldsAsync(string path, long size, byte[] sha, CancellationToken ct)
    {
        try
        {
            if (session.Files.Stat(path) is not { } stat || stat.Size != size) return false;
            var stream = session.Files.OpenRead(path);
            await using (stream.ConfigureAwait(false))
                return (await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).AsSpan().SequenceEqual(sha);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // False when the name is taken.
    private bool TryRename(string from, string to)
    {
        try
        {
            session.Files.MoveAtomic(from, to);
            return true;
        }
        catch (IOException e) when (!DiskFull.Is(e) && Look(to) != Entry.Nothing)
        {
            return false;
        }
    }

    private static void SetModified(string path, long ms)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime);
        }
        catch (Exception e) when ((e is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException) && !DiskFull.Is(e))
        {
            // The copy is whole; only its time is not kept.
        }
    }

    private enum Entry { Nothing, File, Other }

    // What is at the path itself: a link is not followed, and counts as neither a file of ours nor free.
    private static Entry Look(string path)
    {
        var attributes = new FileInfo(path).Attributes;
        if ((int)attributes == -1) return Entry.Nothing;
        return (attributes & FileAttributes.Directory) != 0 || Links.IsLink(path, attributes) ? Entry.Other : Entry.File;
    }

    private void DeletePart(string part)
    {
        if (Look(part) != Entry.Nothing) session.Files.Delete(part);
    }

    private bool TryDeletePart(string part)
    {
        try
        {
            DeletePart(part);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning($"'{part}' stays: {e.Message}");
            return false;
        }
    }

    private static string PartName(string token, int seq) => $"~curio-{token}-{seq}.part";

    // The names between the "/" of a planned path; null when one of them could lead elsewhere (the rows come from the database).
    private static string[]? Parts(string relPath)
    {
        var parts = relPath.Split('/');
        return parts.All(p => p is not ("" or "." or "..") && !p.Contains('\\') && !p.Contains('\0')
                              && (!OperatingSystem.IsWindows() || WindowsPathRules.IsValidFileName(p)))
            ? parts
            : null;
    }

    private static string? RealTarget(string target) =>
        LibraryPaths.Normalize(target) is { } full && Directory.Exists(full) ? RealPaths.Real(full) : null;

    // The real folder of the file, below the real target, made one level at a time with the check at each level. Without
    // `create` a folder that is not there is returned as it would be.
    private static (string Folder, string? Failure) Folder(string target, string[] parts, ExportWalls walls, bool create)
    {
        var folder = target;
        if (!IsAllowed(target, folder, walls)) return (folder, OutsideTarget);
        foreach (var part in parts.AsSpan(0, parts.Length - 1))
        {
            var next = Path.Combine(folder, part);
            var real = RealPaths.Real(next);
            if (!IsAllowed(target, real, walls)) return (folder, OutsideTarget);
            if (!Directory.Exists(real))
            {
                var there = Look(next);
                if (there == Entry.File) return (folder, NotAFolder);
                if (there == Entry.Other) return (folder, OutsideTarget);   // a link that leads nowhere
                if (create)
                {
                    Directory.CreateDirectory(real);
                    real = RealPaths.Real(next);
                    if (!IsAllowed(target, real, walls)) return (folder, OutsideTarget);
                }
            }

            folder = real;
        }

        return (folder, null);
    }

    // `folder` is a real path: inside the target, outside the library, and with no link left on the way down.
    private static bool IsAllowed(string target, string folder, ExportWalls walls)
    {
        if (walls.Block(folder)) return false;
        if (!string.Equals(folder, target, PathCase) && !folder.StartsWith(LibraryPaths.WithSeparator(target), PathCase)) return false;
        for (var at = folder; at is not null && at.Length > target.Length; at = Path.GetDirectoryName(at))
        {
            var attributes = new FileInfo(at).Attributes;
            if ((int)attributes != -1 && Links.IsLink(at, attributes)) return false;
        }

        return true;
    }

    // Right before a write: the folder is still where it was found to be.
    private bool IsStillSafe(Run run, string folder, ExportWalls walls)
    {
        if (!Directory.Exists(run.Request.Target)) throw new ExportSetAsideException(TargetMissingReason);
        return Directory.Exists(folder)
               && string.Equals(RealPaths.Real(folder), folder, PathCase)
               && IsAllowed(run.Target, folder, walls);
    }

    private void RequireFilesRoot()
    {
        if (!session.FilesRootAvailable) throw new PauseQueueException(LibrarySession.FilesRootUnavailableReason);
    }

    private static ExportJobPayload? Read(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, JobJson.Default.ExportJobPayload);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<Item> Pending(SqliteConnection c, long job, int limit)
    {
        using var cmd = c.Cmd(
                "SELECT seq, file_id, rel_path FROM export_items WHERE job_id = $job AND done IS NULL ORDER BY seq LIMIT $limit")
            .P("$job", job).P("$limit", limit);
        using var r = cmd.ExecuteReader();
        var items = new List<Item>();
        while (r.Read()) items.Add(new Item(r.GetInt32(0), r.GetInt64(1), r.GetString(2)));
        return items;
    }

    private FileRow? ReadFile(long id)
    {
        using var c = session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT sha256, ext, size, status, motw_zone, rating FROM files WHERE id = $id").P("$id", id);
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return new FileRow(
            Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1), r.GetInt64(2), r.GetString(3) == "trashed", r.GetInt32OrNull(4),
            r.IsDBNull(5) ? null : (FileRating)r.GetInt32(5));
    }

    private sealed record Run(long Job, ExportRequest Request, string Token, string Target)
    {
        /// <summary>Temporary files that could not be deleted when their file ended.</summary>
        public List<string> Left { get; } = [];

        private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>A picture's name below the target, and its text file's, are spoken for.</summary>
        public void Take(string relPath)
        {
            _names.Add(Composed(relPath));
            _names.Add(Composed(TagTextFile.PathFor(relPath)));
        }

        public bool Has(string relPath) => _names.Contains(Composed(relPath));

        private static string Composed(string path) => path.Normalize(NormalizationForm.FormC);
    }

    private sealed record Item(int Seq, long File, string Path);

    private sealed record FileRow(Hash256 Sha, string Ext, long Size, bool Trashed, int? Zone, FileRating? Rating);

    private sealed record Result(string Done, string? Detail = null, string? Text = null);
}
