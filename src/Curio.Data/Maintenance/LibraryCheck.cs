using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Maintenance;

/// <summary>What start-up repair did with the files in <c>.staging</c>.</summary>
/// <param name="Finished">Moved into the store (or <c>.trash</c>): commits whose rename never happened.</param>
/// <param name="Deleted">Temp files (<see cref="LibraryLayout.IsStagingTempName"/>), staged copies nothing needs, and copies whose row's file was already in place.</param>
/// <param name="Kept">Held in Import review, possibly needed by a waiting import job, not named like a staged file, not movable, or
/// a copy of a row's bytes under another extension while that row's file is missing (or cannot be seen).</param>
/// <param name="Restored">Set when a backup had been restored: what bringing the two together did.</param>
public sealed record StagingRepairResult(int Finished, int Deleted, int Kept, RestoreReconcileResult? Restored = null);

/// <summary>
/// Start-up repair and the library check (spec §8, §9.2, ST-M1-1). The DB is the truth: a file is moved where its row
/// says, a row whose file is gone is reported, a stored file without a row is adopted (or held for review), and a
/// problem it cannot fix becomes a finding. Nothing is ever deleted except staging temp files, staged copies nothing
/// references, copies whose row's file is confirmed in place (<see cref="TrashPlacement"/>'s idempotent move), and
/// <c>.trash</c> files whose purge already committed. Files whose names are not <c>&lt;sha256&gt;.&lt;ext&gt;</c> are
/// left alone and not reported. A folder that cannot be listed is reported and the check goes on. A look for one file in a
/// folder that cannot be listed finds nothing, so a row is reported missing only when every folder its file was looked
/// for in lists; until then the row is left as it is and the folder is reported. While the files root cannot be reached
/// (<see cref="LibraryPaths.CanReachFilesRoot"/>) its folders would look missing, so one <c>check_failed</c> on the root
/// (<see cref="FilesRootUnreachable"/>) is all a step records, and the findings and rows inside are left as they were.
/// Steps that look at files also take turns: the gate's shared holders run together, so <see cref="VerifyAllAsync"/> and the
/// start-up check would otherwise work on the same shard at once (and report each other's moves as failures).
/// Each step holds the <see cref="MaintenanceGate"/> shared for its own duration only (never
/// nested, so a files-root move gets in between steps), and file moves go through <see cref="TrashPlacement"/>'s entries
/// under <see cref="LibrarySession.TrashMoves"/>.
/// </summary>
public sealed partial class LibraryCheck
{
    // The kinds and details of findings, public so that the App gives each its own words (FindingText).

    /// <summary>Kind: a row's file is not in the store, or (no row) a held copy is not in <c>.staging</c>.</summary>
    public const string Missing = "missing";

    /// <summary>Kind: a file holds other bytes than its row or its name says.</summary>
    public const string HashMismatch = "hash_mismatch";

    /// <summary>Kind: a file in <c>.trash</c> that nothing accounts for.</summary>
    public const string UnknownInTrash = "unknown_in_trash";

    /// <summary>Kind: a file, a folder or the database could not be checked, or has a problem with no kind of its own.</summary>
    public const string CheckFailed = "check_failed";

    /// <summary>A row's status, not a finding.</summary>
    public const string Trashed = "trashed";

    /// <summary>Detail of a row's <c>check_failed</c>: its file is gone, and its bytes wait in <c>.staging</c> under another extension (the path).</summary>
    public const string StagedUnderAnotherExtension = "staged_under_another_extension";

    /// <summary>Detail prefix (then the row's id) of a <c>check_failed</c> on a second store name for bytes that have a row.</summary>
    public const string DuplicateOf = "duplicate_of:";

    /// <summary>
    /// Detail of the <c>check_failed</c> on the files root (its path with a trailing separator) while the root cannot be
    /// reached (<see cref="LibraryPaths.CanReachFilesRoot"/>): its folders would look missing, so nothing in them is checked.
    /// </summary>
    public const string FilesRootUnreachable = "files_root_unreachable";

    /// <summary>Detail prefix (then the item's id) of a <c>missing</c> finding on an Import review item's held copy.</summary>
    public const string HeldCopyOf = "import_review:";

    /// <summary>Detail of the <c>hash_mismatch</c> on a stored file without a row whose bytes do not match its name.</summary>
    public const string ContentMismatch = ImportPipeline.ContentMismatch;

    /// <summary>Detail of the <c>check_failed</c> on a stored file without a row whose bytes already wait in Import review.</summary>
    public const string AlreadyHeld = ImportReasons.AlreadyHeld;

    /// <summary>
    /// Detail of the <c>check_failed</c> on a stored file without a row that is not taken in, because nothing shows that the
    /// files folder is this library's own (it may be another's).
    /// </summary>
    public const string FolderNotProven = "folder_not_proven";

    /// <summary>Detail of the <c>check_failed</c> on a stored file without a row with an extension Curio does not adopt.</summary>
    public const string DangerousExtension = ImportPipeline.DangerousExtension;

    private readonly LibrarySession _s;
    private readonly ImportPipeline _pipeline;
    private readonly MaintenanceGate _turns = new();   // only its exclusive side: one step at a time, waits can be cancelled

    public LibraryCheck(LibrarySession session, ImportPipeline pipeline)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(pipeline);
        _s = session;
        _pipeline = pipeline;
    }

    /// <summary>
    /// Keeps imports from running while <see cref="VerifyAllAsync"/> looks again at a restored library's files (a copy an
    /// import is staging is not a file the backup did not know). Set by whoever runs imports beside the check.
    /// </summary>
    public Func<CancellationToken, Task<IAsyncDisposable>>? HoldImports { get; set; }

    /// <summary>Kind: "Check library" found tag counts that were wrong, and repaired them; the detail is "files,tags".</summary>
    public const string TagCountsWrong = "tag_counts";

    /// <summary>Awaited between the slices of the recount in "Check library": the App waits there while the user's own work runs.</summary>
    public Func<CancellationToken, Task> BetweenSlices { get; set; } = static _ => Task.CompletedTask;

    /// <summary>Told after the recount, which may have changed <c>files.tag_count</c>.</summary>
    public Action? CountsRepaired { get; set; }

    /// <summary>Test-only: runs in a shard slice after its rows were looked for and before what it found is written.</summary>
    /// <summary>Told when "Check library" is through with the files and begins to count the tags.</summary>
    public Action? CountingTags { get; set; }

    internal Action? BeforeSliceCommitForTests { get; set; }

    /// <summary>
    /// Start-up repair of <c>.staging</c> (ST-M1-1). Runs at start-up, before import jobs resume and before Import review
    /// actions are offered: every temp file goes (a copy is never resumed), recognised by its exact name
    /// (<see cref="LibraryLayout.IsStagingTempName"/>: a staged copy may have the extension <c>part</c>). A staged <c>&lt;sha256&gt;.&lt;ext&gt;</c>
    /// whose row exists is moved where the row says, or dropped when the row's file is already there with the same bytes;
    /// one that cannot be placed stays and its row is reported. Held files stay, and so does a copy of a row's bytes under
    /// another extension while that row's file is missing (reported on the row once the folder its file belongs in lists;
    /// until then that folder is reported). Any other staged copy is deleted, unless an
    /// import job is queued (also when its queue is paused) or running: import jobs do not record the bytes they staged, so
    /// any of them may come back for it.
    /// </summary>
    public async Task<StagingRepairResult> RepairStagingAsync()
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(CancellationToken.None).ConfigureAwait(false);
        if (!_s.FilesRootAvailable && !_s.Attaching) return new StagingRepairResult(0, 0, 0);
        var restored = _s.RestorePending ? await ReconcileRestoreAsync().ConfigureAwait(false) : null;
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

        var problems = new List<RowProblem>();
        var listing = List(layout, layout.StagingDir);
        var others = new FolderListings(dir => List(layout, dir));
        if (listing.Files is { Count: > 0 } && !_s.ProveFilesRoot()) return new StagingRepairResult(0, 0, 0, restored);
        // Deleted after the loop, once the folder is proven again. None at all while deletions are off (DeletionsOff).
        var doomed = new List<(string Path, bool Temp)>();
        var keepAll = _s.DeletionsOff();
        foreach (var st in (listing.Files ?? []).OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            var name = Path.GetFileName(st.Path);
            try
            {
                if (LibraryLayout.IsStagingTempName(name))
                {
                    doomed.Add((st.Path, true));
                }
                else if (held.Contains(name) || !LibraryLayout.TryParseStoreName(name, out var sha, out var ext))
                {
                    kept++;
                }
                else if (TrashPlacement.PlaceStaged(_s, st.Path, sha, ext, keepDuplicate: keepAll) is var placed
                         && placed != TrashPlacement.StagedPlacement.NoRow)
                {
                    if (placed == TrashPlacement.StagedPlacement.Moved) finished++;
                    else if (keepAll) kept++;
                    else deleted++;
                }
                else if (RowMissingItsFile(sha, ext) is { } missing)
                {
                    kept++;   // perhaps the last copy of that row's bytes
                    // Reported once the folder its file belongs in lists: a look into one that cannot finds nothing (reported instead).
                    if (others.Files(missing.Folder) is not null && problems.TrueForAll(p => p.FileId != missing.Id))
                        problems.Add(new RowProblem(missing.Id, CheckFailed, st.Path, StagedUnderAnotherExtension));
                }
                else if (jobsWaiting || IsNowReferenced(name, sha, ext))
                {
                    kept++;
                }
                else
                {
                    doomed.Add((st.Path, false));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                kept++;
                Trace.TraceWarning($"Start-up repair: '{st.Path}' is kept: {e.Message}");
                if (LibraryLayout.TryParseStoreName(name, out var sha, out var ext)
                    && await PlacementProblemAsync(st.Path, sha, ext, e.Message).ConfigureAwait(false) is { } p)
                {
                    problems.Add(p);
                }
            }
        }

        if (doomed.Count > 0 || problems.Count > 0)
        {
            if (!_s.ProveFilesRoot()) return new StagingRepairResult(finished, deleted, kept + doomed.Count, restored);
            if (_s.DeletionsOff())
            {
                kept += doomed.Count;
                doomed.Clear();
            }

            foreach (var (path, temp) in doomed)
            {
                try
                {
                    if (!temp && LibraryLayout.TryParseStoreName(Path.GetFileName(path), out var sha, out var ext)
                              && IsNowReferenced(Path.GetFileName(path), sha, ext))
                    {
                        kept++;
                        continue;
                    }

                    files.Delete(path);
                    deleted++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    kept++;
                    Trace.TraceWarning($"Start-up repair: '{path}' is kept: {e.Message}");
                }
            }
        }

        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            listing.Record(c, tx, now);
            others.Record(c, tx, now);
            foreach (var p in problems) FindingsRepository.SetFile(c, tx, p.FileId, p.Kind, p.Path, p.Detail, now);
            return 0;
        }).ConfigureAwait(false);

        return new StagingRepairResult(finished, deleted, kept, restored);
    }

    /// <summary>
    /// Checks one shard <c>files/xx/</c> against its rows (spec §8): a file left where the row's old status put it (a trash
    /// or restore interrupted after its commit) is moved where the row says; a row whose file is in neither place nor
    /// waiting in <c>.staging</c> for its rename is reported missing, once <c>.trash</c> and <c>.staging</c> both list (one
    /// that cannot is reported, and the row left as it is); a file whose size or last-write time differs from the
    /// row, or that has an open finding, is re-hashed (a mismatch is reported, a match updates <c>disk_mtime</c>); a stored
    /// file without a row is adopted through <see cref="ImportPipeline.AdoptStoredAsync"/>, while a second store name for bytes
    /// that have a row, or a store copy of held bytes whose held copy is there, is reported (<c>check_failed</c>) and left
    /// alone. An I/O error on one file becomes a <c>check_failed</c> finding and the slice goes on; a shard folder that cannot
    /// be listed is reported and its slice skipped. Cancellable between files.
    /// </summary>
    public Task CheckShardAsync(byte shard, CancellationToken ct) => CheckShardCoreAsync(shard, rehashAll: false, null, ct);

    /// <summary>
    /// Sweeps <c>.trash</c>: a file whose bytes have a row under its extension is put where the row says (a live file's
    /// verified duplicate goes), and one under another extension is reported (<c>check_failed</c>, <see cref="DuplicateOf"/>)
    /// and left alone; a file of held bytes whose held copy is gone becomes that copy again; a file without a row whose
    /// SHA-256 is <c>deleted</c> is the leftover of a purge that committed, and goes; any other file is reported
    /// <c>unknown_in_trash</c> and left alone.
    /// </summary>
    public async Task CheckTrashAsync(CancellationToken ct)
    {
        using var turn = await _turns.EnterExclusiveAsync(ct).ConfigureAwait(false);
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        if (!_s.FilesRootAvailable || _s.RestorePending) return;
        var layout = _s.Layout;
        var listing = List(layout, layout.TrashDir);
        if (listing.Files is not { } listed)
        {
            await RecordAsync(listing, ct).ConfigureAwait(false);
            return;
        }

        if (listed.Count > 0 && !_s.ProveFilesRoot()) return;
        var found = new List<PathFinding>();
        var keepAll = _s.DeletionsOff();
        foreach (var st in listed.OrderBy(s => s.Path, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            if (!LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out var ext)) continue;   // not ours
            try
            {
                var (fileId, kind, detail) = SweepTrashFile(st.Path, sha, ext, keepAll);
                if (fileId is long id)
                {
                    using var stopped = await _s.StopReadersAsync(id).ConfigureAwait(false);
                    TrashPlacement.PlaceFile(_s, id);
                }
                else if (kind is not null) found.Add(new PathFinding(kind, st.Path, detail));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found.Add(new PathFinding(CheckFailed, st.Path, e.Message));
            }
        }

        if (found.Count > 0 && !_s.ProveFilesRoot()) return;
        await ReplaceUnderAsync(layout.TrashDir, found, listing, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The start-up check, after <see cref="RepairStagingAsync"/>: every shard (one slice each, with the gate taken per
    /// slice), then <c>.trash</c>, then the Import review items whose staged file is gone (reported <c>missing</c>, so the
    /// panel can offer Skip), then findings about paths outside the current files root go (found before a files-root move),
    /// then <c>PRAGMA quick_check</c> (a failure is a <c>check_failed</c> finding without file or path).
    /// </summary>
    public Task RunStartupSlicesAsync(CancellationToken ct) => RunStartupSlicesAsync(static _ => Task.CompletedTask, ct);

    /// <summary>
    /// <see cref="RunStartupSlicesAsync(CancellationToken)"/>, awaiting <paramref name="betweenSlices"/> after each shard
    /// slice and after <c>.trash</c> (257 times), outside the maintenance gate: the App's maintenance waits there while
    /// imports run or a search streams. A cancellation it throws stops the check.
    /// </summary>
    public async Task RunStartupSlicesAsync(Func<CancellationToken, Task> betweenSlices, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(betweenSlices);
        if (!_s.FilesRootAvailable) return;   // nothing in it can be judged: no findings, no changes
        for (var shard = 0; shard < 256; shard++)
        {
            await CheckShardAsync((byte)shard, ct).ConfigureAwait(false);
            await Task.Yield();
            await betweenSlices(ct).ConfigureAwait(false);
        }

        await CheckTrashAsync(ct).ConfigureAwait(false);
        await betweenSlices(ct).ConfigureAwait(false);
        await CheckReviewAsync(ct).ConfigureAwait(false);
        await ForgetOtherFilesRootsAsync(ct).ConfigureAwait(false);
        await CheckDatabaseAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Check library, on demand (spec §8): every shard as in <see cref="CheckShardAsync"/>, but every file is re-hashed;
    /// then <c>.trash</c> and the Import review items. Reports progress from 0 to 1, per file. A restored library whose files
    /// have not all been looked at is looked at again first.
    /// </summary>
    /// <exception cref="RestorePendingException">That look is still incomplete: what stopped it is among the findings, and the
    /// check did not run.</exception>
    public async Task VerifyAllAsync(IProgress<double> progress, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(progress);
        _s.RequireFilesRoot();
        if (!_s.ProveFilesRoot()) throw new FilesRootUnavailableException();
        if (_s.RestorePending)
        {
            await using var hold = HoldImports is null ? null : await HoldImports(ct).ConfigureAwait(false);
            using var turn = await _turns.EnterExclusiveAsync(ct).ConfigureAwait(false);
            await RepairStagingAsync().ConfigureAwait(false);
        }

        if (_s.RestorePending) throw new RestorePendingException();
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
        progress.Report(1.0);   // every file is read; what is left is the recount, which shows no progress of its own
        await CheckTagCountsAsync(ct).ConfigureAwait(false);
        _s.RequireFilesRoot();   // lost on the way: the check did not finish
        if (_s.RestorePending) throw new RestorePendingException();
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

    private async Task CheckShardCoreAsync(byte shard, bool rehashAll, Action? fileDone, CancellationToken ct)
    {
        using var turn = await _turns.EnterExclusiveAsync(ct).ConfigureAwait(false);
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        if (!_s.FilesRootAvailable) return;
        // While a restored database and the files are not brought together it must not move files about or judge its rows:
        // only files it has no row for are taken in, which deletes nothing.
        var restorePending = _s.RestorePending;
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
        var listing = List(layout, shardDir);
        if (listing.Files is not { } stats)
        {
            // The folder (or the files root) is reported and this slice skipped (its rows keep their findings); the next slice goes on.
            foreach (var _ in rows) fileDone?.Invoke();
            await RecordAsync(listing, ct).ConfigureAwait(false);
            return;
        }

        if ((rows.Count > 0 || stats.Count > 0) && !_s.ProveFilesRoot()) return;
        var listed = new Dictionary<string, FileStat>(StringComparer.Ordinal);
        foreach (var st in stats) listed.TryAdd(Path.GetFileName(st.Path), st);

        var writes = new SliceWrites();
        var others = new FolderListings(dir => List(layout, dir));
        foreach (var row in rows)
        {
            ct.ThrowIfCancellationRequested();
            FileStat? inStore = listed.Remove($"{row.Sha256.ToHex()}.{row.Ext}", out var st) ? st : null;
            if (restorePending) continue;
            var isFlagged = flagged.Contains(row.Id);
            try
            {
                await CheckRowAsync(row, inStore, rehashAll || isFlagged, isFlagged, writes, others, layout, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                writes.Problem(row.Id, CheckFailed, Expected(layout, row), e.Message);
            }

            fileDone?.Invoke();
        }

        var rowIds = rows.ToDictionary(r => r.Sha256, r => r.Id);
        var found = new List<PathFinding>();
        bool? adopt = null;   // asked at the first file without a row: it may list the whole folder
        foreach (var (name, st) in listed.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            // Not a library name, or a name in the wrong shard: not the library's, left alone.
            if (!LibraryLayout.TryParseStoreName(name, out var sha, out _) || LibraryLayout.Shard(sha) != shardName) continue;
            // A second name for bytes that have a row (its own name was taken off the listing above): reported, left alone.
            if (rowIds.TryGetValue(sha, out var rowId))
            {
                found.Add(new PathFinding(CheckFailed, st.Path, $"{DuplicateOf}{rowId}"));
                continue;
            }

            if (!(adopt ??= _s.MayAdopt()))
            {
                found.Add(new PathFinding(CheckFailed, st.Path, FolderNotProven));
                continue;
            }

            try
            {
                // A copy of held bytes whose held copy is there is re-hashed by every check, like any rowless file: these are
                // rare (double faults), and the hash is what proves the name.
                var adopted = await _pipeline.AdoptStoredAsync(st.Path, ct).ConfigureAwait(false);
                if (adopted.Kind == ImportOutcomeKind.Failed)
                    found.Add(new PathFinding(adopted.Reason == ImportPipeline.ContentMismatch ? HashMismatch : CheckFailed, st.Path, adopted.Reason));
                else if (adopted is { Kind: ImportOutcomeKind.Skipped, Reason: ImportPipeline.AlreadyHeld })
                    found.Add(new PathFinding(CheckFailed, st.Path, ImportPipeline.AlreadyHeld));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                found.Add(new PathFinding(CheckFailed, st.Path, e.Message));
            }
        }

        BeforeSliceCommitForTests?.Invoke();
        if ((writes.HasProblems || found.Count > 0) && !_s.ProveFilesRoot()) return;
        var now = _s.Clock.NowMs;
        var prefix = shardDir + Path.DirectorySeparatorChar;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            writes.Apply(c, tx, now);
            FindingsRepository.ReplaceUnder(c, tx, prefix, found, now);
            listing.Record(c, tx, now);   // listed this time
            others.Record(c, tx, now);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    /// <param name="inStore">The row's store file as listed, or null when the listing did not have it.</param>
    /// <param name="rehash">Re-hash even when size and last-write time match (Check library, or an open finding).</param>
    /// <param name="others"><c>.trash</c> and <c>.staging</c>, listed only for a row whose file is not where its status says.</param>
    private async Task CheckRowAsync(FileRow row, FileStat? inStore, bool rehash, bool flagged, SliceWrites writes, FolderListings others,
        LibraryLayout layout, CancellationToken ct)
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
                using var stopped = await _s.StopReadersAsync(row.Id).ConfigureAwait(false);
                TrashPlacement.PlaceFile(_s, row.Id);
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
            // Committed, not yet renamed: an import or Import anyway in progress (a trash may have run meanwhile, so for any
            // status), or a commit start-up repair finishes, or could not finish and reported on the row (kept as it is).
            if (files.Exists(layout.StagedPath(row.Sha256, row.Ext))) return;
            stat = files.Stat(expected);   // renamed between the two looks
            if (stat is null)
            {
                // Looked for where its status says, in .trash (a live row's file that a restore left there) and in .staging.
                // A look into a folder that cannot be listed finds nothing (Stat and Exists say no), so unless both list, the
                // file may be there unseen: the row is left as it is, and the folder is reported with the slice.
                if (others.Files(layout.TrashDir) is null || others.Files(layout.StagingDir) is not { } staged) return;
                // Its bytes left in .staging under another extension are kept by start-up repair: reported as it does.
                if (UnderAnotherExtension(staged, row.Sha256, row.Ext) is { } copy) writes.Problem(row.Id, CheckFailed, copy, StagedUnderAnotherExtension);
                else writes.Problem(row.Id, Missing, expected, null);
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
    /// in one step. Returns the row's id when a row names these bytes under this extension (the caller places it), or else
    /// the finding to report on the file, if any: a second name for bytes that have a row is reported and left alone, as
    /// the shard sweep reports it (<c>check_failed</c>, <see cref="DuplicateOf"/>), and a file nothing accounts for is
    /// <c>unknown_in_trash</c>. Bytes held in Import review whose held copy is gone get this file back as that copy (once it
    /// is confirmed to hold them), rather than losing their last copy.
    /// </summary>
    private (long? FileId, string? Kind, string? Detail) SweepTrashFile(string path, Hash256 sha, string ext, bool keepAll)
    {
        lock (_s.TrashMoves)
        {
            using var c = _s.Db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);   // one snapshot
            if (FilesRepository.GetBySha(c, tx, sha) is { } row)
            {
                return string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase)
                    ? (row.Id, null, null)
                    : (null, CheckFailed, $"{DuplicateOf}{row.Id}");   // another name: reported, left alone
            }

            if (ImportReviewRepository.HeldStagedName(c, tx, sha.ToArray()) is { } heldName
                && Path.Combine(_s.Layout.StagingDir, heldName) is var held && !_s.Files.Exists(held)
                && Sha256Of(_s.Files, path) == sha)
            {
                _s.Files.MoveAtomic(path, held);
                return (null, null, null);
            }

            if (keepAll || KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha.ToArray()) is not { Status: KnownHashStatus.Deleted }) return (null, UnknownInTrash, null);
            _s.Files.Delete(path);   // the purge committed; its file step never ran
            return (null, null, null);
        }
    }

    private static Hash256 Sha256Of(IFileStore files, string path)
    {
        using var stream = files.OpenRead(path);
        return Hash256.FromBytes(SHA256.HashData(stream));
    }

    /// <summary>
    /// The row that names these bytes under another extension than <paramref name="ext"/> (its id, and the folder its status
    /// puts its file in), when that row's file is neither there nor waiting in <c>.staging</c> under its own name; else null.
    /// </summary>
    private (long Id, string Folder)? RowMissingItsFile(Hash256 sha, string ext)
    {
        FileRow? row;
        using (var c = _s.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
        if (row is null || string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase)) return null;
        var expected = Expected(_s.Layout, row);
        return _s.Files.Exists(expected) || _s.Files.Exists(_s.Layout.StagedPath(row.Sha256, row.Ext)) ? null : (row.Id, Path.GetDirectoryName(expected)!);
    }

    /// <summary>
    /// Import review items whose staged file is gone (spec §5): reported <c>missing</c> with the item's id, so the panel can
    /// offer Skip. While <c>.staging</c> (or the files root) cannot be listed, every held copy would look gone: the folder is
    /// reported, and the items and their findings are left as they are.
    /// </summary>
    private async Task CheckReviewAsync(CancellationToken ct)
    {
        using var turn = await _turns.EnterExclusiveAsync(ct).ConfigureAwait(false);
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        if (_s.RestorePending) return;   // a held copy may still be put back, and the findings say what stops that
        var layout = _s.Layout;
        var listing = List(layout, layout.StagingDir);
        if (listing.Files is null)
        {
            await RecordAsync(listing, ct).ConfigureAwait(false);   // every held file would look missing
            return;
        }

        var items = new List<(long Id, string Name)>();
        using (var c = _s.Db.OpenReader())
        using (var cmd = c.Cmd("SELECT id, staged_name FROM import_review ORDER BY id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) items.Add((r.GetInt64(0), r.GetString(1)));
        }

        if (items.Count > 0 && !_s.ProveFilesRoot()) return;
        var found = items.Select(i => (i.Id, Path: Path.Combine(layout.StagingDir, i.Name)))
            .Where(i => !_s.Files.Exists(i.Path))
            .Select(i => new PathFinding(Missing, i.Path, $"{HeldCopyOf}{i.Id}"))
            .ToList();
        if (found.Count > 0 && !_s.ProveFilesRoot()) return;
        await ReplaceUnderAsync(layout.StagingDir, found, listing, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Every finding without a file row is about a path under the files root (a shard, <c>.trash</c>, <c>.staging</c>, or
    /// one of those folders), and each part is re-checked as a whole under the current root. One under another root was
    /// found before a files-root move and nothing would ever clear it: it goes. (Findings on rows are re-checked with their row.)
    /// </summary>
    private async Task ForgetOtherFilesRootsAsync(CancellationToken ct)
    {
        using var gate = await _s.Maintenance.EnterSharedAsync(ct).ConfigureAwait(false);
        var root = _s.Layout.FilesRoot;   // fixed while the gate is held
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.ForgetPathsOutside(c, tx, prefix);
            return 0;
        }, ct).ConfigureAwait(false);
    }

    // Nothing in the database is repaired while quick_check fails.
    private async Task CheckTagCountsAsync(CancellationToken ct)
    {
        CountingTags?.Invoke();
        await BetweenSlices(ct).ConfigureAwait(false);
        if (!await CheckDatabaseAsync(ct).ConfigureAwait(false)) return;
        var (files, tags) = (0, 0);
        var finished = false;
        try
        {
            await TagCounts.CheckAsync(_s.Db, repair: true, BetweenSlices, (f, t) => (files, tags) = (f, t), ct).ConfigureAwait(false);
            finished = true;
        }
        finally
        {
            try
            {
                // Stopped part way, what was repaired is listed; with nothing repaired the last finding stays.
                if (finished || files + tags > 0) await RecordTagCountsAsync(files, tags).ConfigureAwait(false);
            }
            finally
            {
                CountsRepaired?.Invoke();
            }
        }
    }

    // Also after a stop, so never cancelled.
    private Task RecordTagCountsAsync(int files, int tags)
    {
        var detail = files + tags > 0 ? string.Create(CultureInfo.InvariantCulture, $"{files},{tags}") : null;
        var now = _s.Clock.NowMs;
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.SetLibrary(c, tx, TagCountsWrong, detail, now);
            return 0;
        }, CancellationToken.None);
    }

    /// <summary><c>PRAGMA quick_check</c> (spec §9.1): a failure is one <c>check_failed</c> finding without file or path, cleared once it passes.</summary>
    private async Task<bool> CheckDatabaseAsync(CancellationToken ct)
    {
        var lines = new List<string>();
        try
        {
            using var c = _s.Db.OpenReader();
            using var cmd = c.Cmd("PRAGMA quick_check(20)");
            using var r = cmd.ExecuteReader();
            while (r.Read()) lines.Add(r.GetString(0));
        }
        catch (SqliteException e) when (e.SqliteErrorCode is 10 or 11 or 26)   // SQLITE_IOERR, _CORRUPT, _NOTADB: some damage stops the check itself
        {
            lines.Add(e.Message);
        }

        var failure = lines is ["ok"] ? null : string.Join('\n', lines);
        var now = _s.Clock.NowMs;
        await _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.SetLibrary(c, tx, CheckFailed, failure, now);
            return 0;
        }, ct).ConfigureAwait(false);
        return failure is null;
    }

    /// <param name="listing">The folder's listing (it was listed, so the findings that it or the files root could not be go).</param>
    private Task ReplaceUnderAsync(string directory, List<PathFinding> found, Listing listing, CancellationToken ct)
    {
        var now = _s.Clock.NowMs;
        var prefix = directory + Path.DirectorySeparatorChar;
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.ReplaceUnder(c, tx, prefix, found, now);
            listing.Record(c, tx, now);
            return 0;
        }, ct);
    }

    /// <summary>A listing that failed is reported (<see cref="Listing.Record"/>); the findings inside the folder stay as they were.</summary>
    private Task RecordAsync(Listing listing, CancellationToken ct)
    {
        var now = _s.Clock.NowMs;
        return _s.Db.Writer.RunAsync((c, tx) =>
        {
            listing.Record(c, tx, now);
            return 0;
        }, ct);
    }

    /// <summary>
    /// The files in a folder under the files root, or why not (an unreadable folder must not stop the whole check, and a
    /// folder of a files root that cannot be reached must not pass for a missing one).
    /// </summary>
    private Listing List(LibraryLayout layout, string directory)
    {
        if (RootListing(layout) is { } unreachable) return unreachable;
        try
        {
            return new Listing(layout, directory, [.. _s.Files.Enumerate(directory)], null, null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Library check: '{directory}' could not be listed: {e.Message}");
            return new Listing(layout, directory, null, e.Message, null);
        }
    }

    /// <summary>A failed listing when the files root cannot be reached (<see cref="FilesRootUnreachable"/>) or listed; null when it can.</summary>
    private Listing? RootListing(LibraryLayout layout)
    {
        string? error;
        try
        {
            if (LibraryPaths.CanReachFilesRoot(_s.Files, layout.FilesRoot)) return null;
            error = FilesRootUnreachable;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"{FilesRootUnreachable}: {e.Message}";
        }

        Trace.TraceWarning($"Library check: the files root '{layout.FilesRoot}' cannot be reached; nothing in it is checked: {error}");
        return new Listing(layout, null, null, null, error);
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
    /// After a failed placement of a staged copy that a row names under its extension: the row's file where its status puts
    /// it is not there (the row is reported <c>check_failed</c> on the staged copy, with the error), holds other bytes
    /// (<c>hash_mismatch</c>) or cannot be read (<c>check_failed</c>). The staged copy, perhaps the only good one, stays.
    /// Null when no row names the copy, or the row's file is fine (only the staged duplicate could not be removed).
    /// </summary>
    private async Task<RowProblem?> PlacementProblemAsync(string staged, Hash256 sha, string ext, string error)
    {
        FileRow? row;
        using (var c = _s.Db.OpenReader()) row = FilesRepository.GetBySha(c, null, sha);
        if (row is null || !string.Equals(row.Ext, ext, StringComparison.OrdinalIgnoreCase)) return null;
        var target = Expected(_s.Layout, row);
        try
        {
            if (!_s.Files.Exists(target)) return new RowProblem(row.Id, CheckFailed, staged, error);
            var actual = await Sha256Async(_s.Files, target, CancellationToken.None).ConfigureAwait(false);
            return actual == row.Sha256 ? null : new RowProblem(row.Id, HashMismatch, target, actual.ToHex());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new RowProblem(row.Id, CheckFailed, target, e.Message);
        }
    }

    /// <summary>A finding on a file row, found by start-up repair.</summary>
    private sealed record RowProblem(long FileId, string Kind, string Path, string? Detail);

    /// <summary>
    /// How listing a folder under the files root went: its files, or the error on the folder, or the error on the files root
    /// (it cannot be reached or listed, so the folder is not even looked at).
    /// </summary>
    private sealed record Listing(LibraryLayout Layout, string? Folder, List<FileStat>? Files, string? FolderError, string? RootError)
    {
        /// <summary>
        /// The one <c>check_failed</c> this listing stands for: on the files root (its path with a trailing separator, so it
        /// stays inside the root's findings), else on the folder; one that was listed clears both. The findings inside the
        /// folder are the caller's.
        /// </summary>
        public void Record(SqliteConnection c, SqliteTransaction tx, long now)
        {
            FindingsRepository.SetPath(c, tx, CheckFailed, LibraryPaths.WithSeparator(Layout.FilesRoot), RootError, now);
            if (RootError is null && Folder is not null) FindingsRepository.SetPath(c, tx, CheckFailed, Folder, FolderError, now);
        }
    }

    /// <summary>The first staged copy (in ordinal order, as start-up repair reports it) of these bytes under another extension, or null.</summary>
    private static string? UnderAnotherExtension(List<FileStat> staged, Hash256 sha, string ext) =>
        staged.Select(st => st.Path)
            .Where(path => LibraryLayout.TryParseStoreName(Path.GetFileName(path), out var s, out var e) && s == sha
                           && !string.Equals(e, ext, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal)
            .FirstOrDefault();

    /// <summary>
    /// The folders a step looks into besides its own, each listed at most once per step and only when needed (before a row
    /// is reported missing, every folder its file was looked for in must list). <see cref="Record"/> writes them with the
    /// step, as <see cref="Listing.Record"/>: one that cannot be listed is reported on the folder.
    /// </summary>
    private sealed class FolderListings(Func<string, Listing> list)
    {
        private readonly Dictionary<string, Listing> _listed = new(StringComparer.Ordinal);

        /// <summary>The folder's files, or null when it (or the files root) cannot be listed.</summary>
        public List<FileStat>? Files(string folder)
        {
            if (!_listed.TryGetValue(folder, out var listing)) _listed[folder] = listing = list(folder);
            return listing.Files;
        }

        public void Record(SqliteConnection c, SqliteTransaction tx, long now)
        {
            foreach (var listing in _listed.Values) listing.Record(c, tx, now);
        }
    }

    /// <summary>A slice's DB changes, written in one transaction at its end.</summary>
    private sealed class SliceWrites
    {
        private readonly List<(long Id, string Kind, string Path, string? Detail)> _problems = [];
        private readonly List<long> _cleared = [];
        private readonly List<(long Id, long Mtime)> _mtimes = [];

        public bool HasProblems => _problems.Count > 0;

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
