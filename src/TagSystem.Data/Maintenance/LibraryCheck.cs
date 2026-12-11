using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Library;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Maintenance;

/// <summary>What start-up repair did with the files in <c>.staging</c>.</summary>
/// <param name="Finished">Moved into the store (or <c>.trash</c>): commits whose rename never happened.</param>
/// <param name="Deleted"><c>.part</c> files, staged copies nothing needs, and copies whose row's file was already in place.</param>
/// <param name="Kept">Held in Import review, possibly needed by a waiting import job, not named like a staged file, or not movable.</param>
public sealed record StagingRepairResult(int Finished, int Deleted, int Kept);

/// <summary>
/// Start-up repair and the library check (spec §8, §9.2, ST-M1-1). The DB is the truth: a file is moved where its row
/// says, a row whose file is gone is reported, a stored file without a row is adopted (or held for review), and a
/// problem it cannot fix becomes a finding. Nothing is ever deleted except <c>.part</c> files, staged copies nothing
/// references, copies whose row's file is confirmed in place (<see cref="TrashService"/>'s idempotent move), and
/// <c>.trash</c> files whose purge already committed. Files whose names are not <c>&lt;sha256&gt;.&lt;ext&gt;</c> are
/// left alone and not reported. Each step holds the <see cref="MaintenanceGate"/> shared for its own duration only (never
/// nested, so a files-root move gets in between steps), and file moves go through <see cref="TrashService"/>'s entries
/// under <see cref="LibrarySession.TrashMoves"/>.
/// </summary>
public sealed class LibraryCheck
{
    private const string Missing = "missing";
    private const string HashMismatch = "hash_mismatch";
    private const string UnknownInTrash = "unknown_in_trash";
    private const string CheckFailed = "check_failed";
    private const string Trashed = "trashed";

    private readonly LibrarySession _s;
    private readonly ImportPipeline _pipeline;

    public LibraryCheck(LibrarySession session, ImportPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pipeline);
        _s = session;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Start-up repair of <c>.staging</c> (ST-M1-1). Runs at start-up, before import jobs resume and before Import review
    /// actions are offered: every <c>.part</c> file goes (a copy is never resumed). A staged <c>&lt;sha256&gt;.&lt;ext&gt;</c>
    /// whose row exists is moved where the row says, or dropped when the row's file is already there with the same bytes;
    /// held files stay; any other staged copy is deleted, unless an import job is queued (also when its queue is paused) or
    /// running: import jobs do not record the bytes they staged, so any of them may come back for it.
    /// </summary>
    public async Task<StagingRepairResult> RepairStagingAsync()
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(CancellationToken.None).ConfigureAwait(false);
        var layout = _s.Layout;
        var files = _s.Files;
        int finished = 0, deleted = 0, kept = 0;
        IReadOnlySet<string> held;
        bool jobsWaiting;
        using (var c = _s.Db.OpenReader())
        {
            held = ImportReviewRepository.StagedNames(c);
            jobsWaiting = ImportJobsWaiting(c, null);
        }

        var mismatches = new List<(long FileId, string Path, string Actual)>();
        foreach (var st in files.Enumerate(layout.StagingDir).OrderBy(s => s.Path, StringComparer.Ordinal).ToList())
        {
            var name = Path.GetFileName(st.Path);
            try
            {
                if (name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
                {
                    files.Delete(st.Path);
                    deleted++;
                }
                else if (held.Contains(name) || !TryParseStoreName(name, out var sha, out var ext))
                {
                    kept++;
                }
                else if (TrashService.PlaceStaged(_s, st.Path, sha, ext) is var placed && placed != TrashService.StagedPlacement.NoRow)
                {
                    if (placed == TrashService.StagedPlacement.Moved) finished++;
                    else deleted++;
                }
                else if (jobsWaiting || IsNowReferenced(name, sha, ext))
                {
                    kept++;
                }
                else
                {
                    files.Delete(st.Path);
                    deleted++;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                kept++;
                Trace.TraceWarning($"Start-up repair: '{st.Path}' is kept: {e.Message}");
                if (TryParseStoreName(name, out var sha, out _) && await TargetMismatchAsync(sha).ConfigureAwait(false) is { } m)
                    mismatches.Add(m);
            }
        }

        if (mismatches.Count > 0)
        {
            var now = _s.Clock.NowMs;
            await _s.Db.Writer.RunAsync((c, tx) =>
            {
                foreach (var (id, path, actual) in mismatches) FindingsRepository.SetFile(c, tx, id, HashMismatch, path, actual, now);
                return 0;
            }).ConfigureAwait(false);
        }

        return new StagingRepairResult(finished, deleted, kept);
    }

    /// <summary>
    /// Checks one shard <c>files/xx/</c> against its rows (spec §8): a file left where the row's old status put it (a trash
    /// or restore interrupted after its commit) is moved where the row says; a row whose file is in neither place nor
    /// waiting in <c>.staging</c> for its rename is reported missing; a file whose size or last-write time differs from the
    /// row, or that has an open finding, is re-hashed (a mismatch is reported, a match updates <c>disk_mtime</c>); a stored
    /// file without a row is adopted through <see cref="ImportPipeline.AdoptStoredAsync"/>. An I/O error on one file becomes a
    /// <c>check_failed</c> finding and the slice goes on. Cancellable between files.
    /// </summary>
    public Task CheckShardAsync(byte shard, CancellationToken ct) => CheckShardCoreAsync(shard, rehashAll: false, null, ct);

    /// <summary>
    /// Sweeps <c>.trash</c>: a file whose bytes have a row is put where the row says (a live file's verified duplicate goes);
    /// a file without a row whose SHA-256 is <c>deleted</c> is the leftover of a purge that committed, and goes; any other
    /// file is reported <c>unknown_in_trash</c> and left alone.
    /// </summary>
    public async Task CheckTrashAsync(CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var layout = _s.Layout;
        var found = new List<PathFinding>();
        foreach (var st in _s.Files.Enumerate(layout.TrashDir).OrderBy(s => s.Path, StringComparer.Ordinal).ToList())
        {
            ct.ThrowIfCancellationRequested();
            if (!TryParseStoreName(Path.GetFileName(st.Path), out var sha, out var ext)) continue;   // not ours
            try
            {
                var (fileId, unknown) = SweepTrashFile(st.Path, sha, ext);
                if (fileId is long id) TrashService.PlaceFile(_s, id);
                else if (unknown) found.Add(new PathFinding(UnknownInTrash, st.Path, null));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found.Add(new PathFinding(CheckFailed, st.Path, e.Message));
            }
        }

        await ReplaceUnderAsync(layout.TrashDir, found, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The start-up check, after <see cref="RepairStagingAsync"/>: every shard (one slice each, with the gate taken per
    /// slice), then <c>.trash</c>, then the Import review items whose staged file is gone (reported <c>missing</c>, so the
    /// panel can offer Skip), then <c>PRAGMA quick_check</c> (a failure is a <c>check_failed</c> finding without file or path).
    /// </summary>
    public async Task RunStartupSlicesAsync(CancellationToken ct)
    {
        for (var shard = 0; shard < 256; shard++)
        {
            await CheckShardAsync((byte)shard, ct).ConfigureAwait(false);
            await Task.Yield();
        }

        await CheckTrashAsync(ct).ConfigureAwait(false);
        await CheckReviewAsync(ct).ConfigureAwait(false);
        await CheckDatabaseAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Check library, on demand (spec §8): every shard as in <see cref="CheckShardAsync"/>, but every file is re-hashed;
    /// then <c>.trash</c> and the Import review items. Reports progress from 0 to 1, per file.
    /// </summary>
    public async Task VerifyAllAsync(IProgress<double> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        long total;
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT count(*) FROM files WHERE storage='store'"))
        {
            total = (long)cmd.ExecuteScalar()!;
        }

        long done = 0;
        void FileDone() => progress.Report(Math.Min(1.0, ++done / (double)Math.Max(1, total)));
        for (var shard = 0; shard < 256; shard++) await CheckShardCoreAsync((byte)shard, rehashAll: true, FileDone, ct).ConfigureAwait(false);
        await CheckTrashAsync(ct).ConfigureAwait(false);
        await CheckReviewAsync(ct).ConfigureAwait(false);
        progress.Report(1.0);
    }

    public IReadOnlyList<Finding> ListFindings()
    {
        using var c = _s.Db.OpenReader();
        return FindingsRepository.List(c);
    }

    /// <summary>SHA-256 of a file, streamed through <paramref name="files"/>.</summary>
    public static async Task<Hash256> Sha256Async(IFileStore files, string path, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(files);
        var stream = files.OpenRead(path);
        await using (stream.ConfigureAwait(false))
        {
            return Hash256.FromBytes(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
        }
    }

    /// <summary>
    /// True for a library file name: 64 lowercase hex digits (the SHA-256), a dot, and a valid extension
    /// (<see cref="ExtensionPolicy.IsValidExtension"/>). Anything else is not the library's and is left alone.
    /// </summary>
    internal static bool TryParseStoreName(string name, out Hash256 sha, out string ext)
    {
        sha = default;
        ext = "";
        if (name.Length < 66 || name[64] != '.') return false;
        var hex = name.AsSpan(0, 64);
        foreach (var ch in hex)
        {
            if (!char.IsAsciiHexDigitLower(ch)) return false;
        }

        var e = name[65..];
        if (!ExtensionPolicy.IsValidExtension(e)) return false;
        sha = Hash256.FromBytes(Convert.FromHexString(hex));
        ext = e;
        return true;
    }

    private async Task CheckShardCoreAsync(byte shard, bool rehashAll, Action? fileDone, CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var shardName = shard.ToString("x2", CultureInfo.InvariantCulture);
        var shardDir = Path.Combine(layout.FilesRoot, shardName);
        IReadOnlyList<FileRow> rows;
        HashSet<long> flagged;
        using (var c = _s.Db.OpenReader())
        {
            rows = FilesRepository.ListShard(c, null, shard);
            flagged = FindingsRepository.FileIdsWithFindings(c);
        }

        // Listed after the rows are read: a row committed meanwhile and renamed in is found by its own Stat below, and a
        // listed file without a row in this snapshot is looked up again by the adoption.
        var listed = new Dictionary<string, FileStat>(StringComparer.Ordinal);
        foreach (var st in _s.Files.Enumerate(shardDir)) listed.TryAdd(Path.GetFileName(st.Path), st);

        var writes = new SliceWrites();
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            FileStat? inStore = listed.Remove($"{row.Sha256.ToHex()}.{row.Ext}", out var st) ? st : null;
            var isFlagged = flagged.Contains(row.Id);
            try
            {
                await CheckRowAsync(row, inStore, rehashAll || isFlagged, isFlagged, writes, layout, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                writes.Problem(row.Id, CheckFailed, Expected(layout, row), e.Message);
            }

            fileDone?.Invoke();
        }

        var rowShas = rows.Select(r => r.Sha256).ToHashSet();
        var found = new List<PathFinding>();
        foreach (var (name, st) in listed.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            // Not a library name, a name in the wrong shard, or a second name for bytes that have a row: left alone.
            if (!TryParseStoreName(name, out var sha, out _) || LibraryLayout.Shard(sha) != shardName || rowShas.Contains(sha)) continue;
            try
            {
                var adopted = await _pipeline.AdoptStoredAsync(st.Path, ct).ConfigureAwait(false);
                if (adopted.Kind == ImportOutcomeKind.Failed)
                    found.Add(new PathFinding(adopted.Reason == ImportPipeline.ContentMismatch ? HashMismatch : CheckFailed, st.Path, adopted.Reason));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found.Add(new PathFinding(CheckFailed, st.Path, e.Message));
            }
        }

        var now = _s.Clock.NowMs;
        var prefix = shardDir + Path.DirectorySeparatorChar;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            writes.Apply(c, tx, now);
            FindingsRepository.ReplaceUnder(c, tx, prefix, found, now);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    /// <param name="inStore">The row's store file as listed, or null when the listing did not have it.</param>
    /// <param name="rehash">Re-hash even when size and last-write time match (Check library, or an open finding).</param>
    private async Task CheckRowAsync(FileRow row, FileStat? inStore, bool rehash, bool flagged, SliceWrites writes, LibraryLayout layout,
        CancellationToken ct)
    {
        var files = _s.Files;
        string? placeError = null;
        // A trash or restore whose file step never ran: the file is where the row's old status put it. PlaceFile re-reads
        // the row under TrashMoves, so a trash or restore running now is not undone.
        var misplaced = row.Status == Trashed ? inStore is not null : inStore is null && files.Exists(layout.TrashPath(row.Sha256, row.Ext));
        if (misplaced)
        {
            try
            {
                TrashService.PlaceFile(_s, row.Id);
            }
            catch (IOException e)
            {
                placeError = e.Message;   // the target holds other bytes (both kept), or the move failed
            }

            FileRow? now;
            using (var c = _s.Db.OpenReader()) now = FilesRepository.GetById(c, null, row.Id);
            if (now is null) return;   // purged meanwhile
            row = now;
            inStore = null;
        }

        var expected = Expected(layout, row);
        var stat = row.Status == Trashed ? files.Stat(expected) : inStore ?? files.Stat(expected);
        if (stat is null)
        {
            // Committed, not yet renamed: an import or Import anyway in progress, or a commit start-up repair finishes.
            if (row.Status != Trashed && files.Exists(layout.StagedPath(row.Sha256, row.Ext))) return;
            stat = files.Stat(expected);   // renamed between the two looks
            if (stat is null)
            {
                writes.Problem(row.Id, Missing, expected, null);
                return;
            }
        }

        var s = stat.Value;
        if (rehash || placeError is not null || s.Size != row.Size || s.LastWriteMs != row.DiskMtime)
        {
            Hash256 actual;
            try
            {
                actual = await Sha256Async(files, expected, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return;   // trashed or restored meanwhile: the next check looks where it went
            }

            if (actual != row.Sha256)
            {
                writes.Problem(row.Id, HashMismatch, expected, actual.ToHex());
                return;
            }

            if (placeError is not null)
            {
                writes.Problem(row.Id, CheckFailed, expected, placeError);
                return;
            }

            if (s.LastWriteMs != row.DiskMtime) writes.DiskMtime(row.Id, s.LastWriteMs);
        }

        if (flagged) writes.Clear(row.Id);
    }

    /// <summary>
    /// Under TrashMoves (the purge removes its leftovers under it), so the row and known hash are read and the file deleted
    /// in one step. Returns the row's id when a row names these bytes under this extension (the caller places it), and
    /// whether the file is unknown.
    /// </summary>
    private (long? FileId, bool Unknown) SweepTrashFile(string path, Hash256 sha, string ext)
    {
        lock (_s.TrashMoves)
        {
            using var c = _s.Db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);   // one snapshot
            if (FilesRepository.GetBySha(c, tx, sha) is { } row)
                return (string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase) ? row.Id : null, false);   // another name: left alone
            if (KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha.ToArray()) is not { Status: KnownHashStatus.Deleted }) return (null, true);
            _s.Files.Delete(path);   // the purge committed; its file step never ran
            return (null, false);
        }
    }

    /// <summary>Import review items whose staged file is gone (spec §5): reported <c>missing</c> with the item's id, so the panel can offer Skip.</summary>
    private async Task CheckReviewAsync(CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var layout = _s.Layout;
        var items = new List<(long Id, string Name)>();
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT id, staged_name FROM import_review ORDER BY id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) items.Add((r.GetInt64(0), r.GetString(1)));
        }

        var found = items.Select(i => (i.Id, Path: Path.Combine(layout.StagingDir, i.Name)))
            .Where(i => !_s.Files.Exists(i.Path))
            .Select(i => new PathFinding(Missing, i.Path, $"import_review:{i.Id}"))
            .ToList();
        await ReplaceUnderAsync(layout.StagingDir, found, ct).ConfigureAwait(false);
    }

    /// <summary><c>PRAGMA quick_check</c> (spec §9.1): a failure is one <c>check_failed</c> finding without file or path, cleared once it passes.</summary>
    private async Task CheckDatabaseAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("PRAGMA quick_check(20)"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) lines.Add(r.GetString(0));
        }

        var failure = lines is ["ok"] ? null : string.Join('\n', lines);
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.SetLibrary(c, tx, CheckFailed, failure, now);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    private Task ReplaceUnderAsync(string directory, List<PathFinding> found, CancellationToken ct)
    {
        var now = _s.Clock.NowMs;
        var prefix = directory + Path.DirectorySeparatorChar;
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.ReplaceUnder(c, tx, prefix, found, now);
            return 0;
        }, ct);
    }

    private static string Expected(LibraryLayout layout, FileRow row) =>
        row.Status == Trashed ? layout.TrashPath(row.Sha256, row.Ext) : layout.StoredPath(row.Sha256, row.Ext);

    private static bool ImportJobsWaiting(SqliteConnection c, SqliteTransaction? tx)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM jobs WHERE type=$t AND state IN ('queued', 'running'))", tx).P("$t", ImportPipeline.JobType);
        return (long)cmd.ExecuteScalar()! == 1;
    }

    /// <summary>Read again just before a delete: a review row or a row with these bytes under this extension, or an import job, appeared.</summary>
    private bool IsNowReferenced(string name, Hash256 sha, string ext)
    {
        using var c = _s.Db.OpenReader();
        using var tx = c.BeginTransaction(deferred: true);
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM import_review WHERE staged_name = $n COLLATE NOCASE)", tx).P("$n", name);
        return (long)cmd.ExecuteScalar()! == 1
               || FilesRepository.GetBySha(c, tx, sha) is { } row && string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase)
               || ImportJobsWaiting(c, tx);
    }

    /// <summary>
    /// After a failed staged placement: the row's file where its status puts it, when that file exists and holds other
    /// bytes (reported <c>hash_mismatch</c>; the staged copy, perhaps the only good one, stays).
    /// </summary>
    private async Task<(long FileId, string Path, string Actual)?> TargetMismatchAsync(Hash256 sha)
    {
        FileRow? row;
        using (var c = _s.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
        if (row is null) return null;
        var target = Expected(_s.Layout, row);
        try
        {
            if (!_s.Files.Exists(target)) return null;
            var actual = await Sha256Async(_s.Files, target, CancellationToken.None).ConfigureAwait(false);
            return actual == row.Sha256 ? null : (row.Id, target, actual.ToHex());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A slice's DB changes, written in one transaction at its end.</summary>
    private sealed class SliceWrites
    {
        private readonly List<(long Id, string Kind, string Path, string? Detail)> _problems = [];
        private readonly List<long> _cleared = [];
        private readonly List<(long Id, long Mtime)> _mtimes = [];

        public void Problem(long id, string kind, string path, string? detail) => _problems.Add((id, kind, path, detail));

        public void Clear(long id) => _cleared.Add(id);

        public void DiskMtime(long id, long mtime) => _mtimes.Add((id, mtime));

        public void Apply(SqliteConnection c, SqliteTransaction tx, long now)
        {
            foreach (var (id, mtime) in _mtimes) FilesRepository.UpdateDiskMtime(c, tx, id, mtime);
            foreach (var id in _cleared) FindingsRepository.ClearFile(c, tx, id);
            foreach (var (id, kind, path, detail) in _problems) FindingsRepository.SetFile(c, tx, id, kind, path, detail, now);
        }
    }
}
