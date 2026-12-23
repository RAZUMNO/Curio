using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.Data.Import;

/// <summary>
/// The Import review actions (spec §5). <em>Import anyway</em> resumes the held import at its commit step with the staged
/// bytes; <em>Skip</em> deletes the staged copy and remembers the SHA-256 as <c>ignored</c>. An <c>in_trash</c> item (its
/// bytes or pixels match a file in the Trash) has its own: <em>Restore now</em> brings that file back and resolves the
/// newcomer against it, <em>Discard</em> drops the newcomer and records nothing, and <em>Later</em> is leaving the item as
/// it is. On an in_trash item Import anyway restores (as Restore now) and Skip discards. These actions do not take the
/// pipeline's in-flight claims: each does its DB work in one writer transaction that reads the review row again, so a second
/// action on the same item (or one racing with another) finds the row gone and changes nothing. DB first, then the files
/// (spec §9.2): after a crash in between, start-up repair finishes or removes the staged file. Every action holds the
/// <see cref="MaintenanceGate"/> shared, taken without waiting before it reads the files root and kept until its file step
/// is done, so a files-root move never runs in between; while a move holds or waits for the gate, every action throws
/// <see cref="LibraryBusyException"/> and changes nothing.
/// </summary>
public sealed class ImportReviewActions
{
    /// <summary>Reason of the Skipped outcome when the review item was already imported or skipped (or never existed).</summary>
    public const string ReviewItemGone = "review_item_gone";

    /// <summary>
    /// Reason of the Failed outcome when the held bytes are not in <c>.staging</c>. The review row stays: re-importing the
    /// source puts the bytes back under the held name, and Skip still clears it.
    /// </summary>
    public const string StagedFileMissing = "staged_file_missing";

    /// <summary>Reason of the Skipped outcome of Restore now on an item that is not an <c>in_trash</c> hold: nothing changes.</summary>
    public const string NotInTrash = "not_in_trash";

    /// <summary>
    /// Reason of an outcome of Restore now or Import anyway whose held copy became the library's file, which was missing or
    /// damaged.
    /// </summary>
    public const string LibraryCopyRepaired = "library_copy_repaired";

    private readonly LibrarySession _s;
    private readonly NearMatchIndex _near;

    /// <summary>
    /// Reason of an Imported outcome of Restore now or Import anyway on a look-alike of a file in the Trash whose own file is
    /// missing or damaged: the held copy, other bytes with the same pixels, is stored as a new file instead.
    /// </summary>
    public const string MatchFileMissing = "match_file_missing";

    /// <summary>As <see cref="ImportPipeline.OnImported"/>, for the files "Import anyway" stores.</summary>
    public Action<long, FileType>? OnImported { get; set; }

    /// <summary>As <see cref="ImportServices.FoldersCommitted"/>, for the folders an action puts a held file into.</summary>
    public Action<bool, IReadOnlyCollection<long>>? FoldersCommitted { get; set; }

    public ImportReviewActions(LibrarySession session, NearMatchIndex nearMatch)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(nearMatch);
        _s = session;
        _near = nearMatch;
    }

    /// <summary>
    /// Stores the held file as a new library file, as pipeline step 9 does: commit (the review row goes in the same
    /// transaction), then the rename into the store. Bytes stored meanwhile resolve as AlreadyInLibrary. An <c>in_trash</c>
    /// item, or bytes stored meanwhile that are in the Trash now, are never left there: the file is restored as
    /// <see cref="RestoreFromTrashAsync"/> restores it. Every Import anyway of an <c>in_trash</c> item takes that path, also
    /// when its match was purged and there is nothing to restore (the held copy is then stored as here).
    /// </summary>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="IOException">As <see cref="RestoreFromTrashAsync"/>, when the item is restored.</exception>
    public async Task<ImportOutcome> ImportAnywayAsync(long reviewId)
    {
        using var gate = EnterGate();
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var r = await _s.Db.Writer.RunAsync((c, tx) => CommitHeld(c, tx, reviewId, layout)).ConfigureAwait(false);
        Tell(r.Placed);
        return r.Step == AnywayStep.Restore ? await RestoreAsync(reviewId, anyKind: true, layout).ConfigureAwait(false) : FinishCommit(r, reviewId);
    }

    /// <summary>
    /// Restore now, for an <c>in_trash</c> item: the trashed file it matched is restored by the Trash's rules
    /// (<see cref="TrashPlacement"/>: DB first, then the file is put in place), and the newcomer resolves against it as the
    /// pipeline resolves one against a live file: its arrival name is added, and other bytes with that file's pixels get
    /// their SHA-256 and MD5 recorded as <c>same_pixels</c> (step 7), in the transaction that removes the review row; then
    /// the held copy is dropped (<see cref="DropHeldCopy"/>: unless it is the restored file's last copy) → AlreadyInLibrary
    /// or SamePixels. A match restored meanwhile is not restored again; a match purged meanwhile leaves nothing to restore,
    /// so the held copy is imported as Import anyway imports it.
    /// </summary>
    /// <returns>Skipped with <see cref="ReviewItemGone"/>, or with <see cref="NotInTrash"/> for another kind of item, when nothing changed.</returns>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="IOException">Putting the restored file in place failed (as in <c>TrashService.RestoreAsync</c>): the
    /// DB change stands, and the held copy stays for the library check.</exception>
    public async Task<ImportOutcome> RestoreFromTrashAsync(long reviewId)
    {
        using var gate = EnterGate();
        return await RestoreAsync(reviewId, anyKind: false, _s.Layout).ConfigureAwait(false);
    }

    /// <summary>
    /// Ends the hold without storing the file: the SHA-256 becomes <c>ignored</c> (its <c>first_seen</c> kept) unless the
    /// library holds those bytes, and the review row goes, in one transaction; then the staged copy is deleted
    /// (<see cref="DropHeldCopy"/>: unless it is the last copy of a library file with these bytes). A second
    /// call, or a call after Import anyway, does nothing. On an <c>in_trash</c> item it discards (<see cref="DiscardAsync"/>):
    /// those bytes or pixels are a trashed file's, which the user may still restore, so they are not ignored.
    /// </summary>
    /// <returns>True when the held copy became the library's file, which was missing or damaged.</returns>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="HeldCopyKeptException">The held copy is needed and could not be put in place; nothing changed.</exception>
    public Task<bool> SkipAsync(long reviewId) => EndHoldAsync(reviewId, ignore: true);

    /// <summary>
    /// Discard: ends the hold and records nothing (no name, no hash row); the review row goes, then the staged copy is
    /// deleted (as for Skip), so importing the same file again holds it again. Meant for <c>in_trash</c> items; it ends any
    /// other hold the same way. A second call, or a call after another action, does nothing.
    /// </summary>
    /// <returns>As <see cref="SkipAsync"/>.</returns>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="HeldCopyKeptException">The held copy is needed and could not be put in place; nothing changed.</exception>
    public Task<bool> DiscardAsync(long reviewId) => EndHoldAsync(reviewId, ignore: false);

    /// <summary>The shared lease every action holds from before it reads the files root until its file step is done.</summary>
    /// <exception cref="FilesRootUnavailableException">The files folder is not there; nothing changed. Skip and Discard also
    /// throw it for a held copy they cannot find in a folder that cannot be shown to be the library's.</exception>
    private IDisposable EnterGate()
    {
        _s.RequireFilesRoot();
        return _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
    }

    /// <summary>Restore now's steps; the caller holds the gate (never taken twice: a waiting move would refuse the second).</summary>
    /// <param name="anyKind">Restore for an item of any kind (Import anyway found its bytes in the Trash), not only an in_trash one.</param>
    private async Task<ImportOutcome> RestoreAsync(long reviewId, bool anyKind, LibraryLayout layout)
    {
        // As the Trash's own restore: a trashed file that is not there is not restored unless the folder is the library's.
        long? match = null;
        ReviewItem? held;
        FileRow? matched = null;
        using (var c = _s.Db.OpenReader())
        {
            held = ImportReviewRepository.Get(c, null, reviewId);
            if (held is not null)
            {
                match = FilesRepository.GetBySha(c, null, held.File.Sha256)?.Id ?? held.MatchFileId;
                if (match is long found) matched = FilesRepository.GetById(c, null, found);
            }
        }

        if (match is long id) TrashPlacement.RequireFileOrProof(_s, id, layout);
        // A match by pixels has other bytes: the held copy may go only when the match really has a good file of its own.
        var hollow = held is not null && matched is not null && matched.Sha256 != held.File.Sha256
                     && !await HasGoodFileAsync(matched, layout).ConfigureAwait(false);
        var r = await _s.Db.Writer.RunAsync((c, tx) => RestoreHeld(c, tx, reviewId, anyKind, hollow ? matched!.Id : null, layout)).ConfigureAwait(false);
        Tell(r.Placed);
        if (r.Step != AnywayStep.Restored)
        {
            var outcome = FinishCommit(r, reviewId);
            return hollow && outcome.Kind == ImportOutcomeKind.Imported ? outcome with { Reason = MatchFileMissing } : outcome;
        }

        var target = r.Existing!;
        _s.RaiseFileStatesChangedOf([target.Id]);
        MirrorIndex(r.Sha, r.Known);
        _s.Crash.Hit(CrashPoint.RestoreAfterDb);
        using (await _s.StopReadersAsync(target.Id).ConfigureAwait(false))
            TrashPlacement.PlaceFile(_s, target.Id, layout);
        var repaired = DropHeldCopy(r.Staged, r.Sha, target);
        return new ImportOutcome(target.Sha256 == r.Sha ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, target.Id,
            repaired ? LibraryCopyRepaired : null);
    }

    // The row's file where its status says, or in the other place (a move that never ran): size, then SHA-256.
    private async Task<bool> HasGoodFileAsync(FileRow row, LibraryLayout layout)
    {
        foreach (var path in new[] { layout.StoredPath(row.Sha256, row.Ext), layout.TrashPath(row.Sha256, row.Ext) })
        {
            try
            {
                if (_s.Files.Stat(path) is { } stat && stat.Size == row.Size
                    && await LibraryCheck.Sha256Async(_s.Files, path, CancellationToken.None).ConfigureAwait(false) == row.Sha256)
                {
                    return true;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Import review: '{path}' cannot be read, so it does not count as file {row.Id}'s copy: {e.Message}");
            }
        }

        return false;
    }

    /// <summary>
    /// Import anyway's file step for a commit of <see cref="CommitItem"/> (or the end of an action that found nothing to do).
    /// The caller holds the <see cref="MaintenanceGate"/> shared.
    /// </summary>
    private ImportOutcome FinishCommit(AnywayResult r, long reviewId)
    {
        switch (r.Step)
        {
            case AnywayStep.Gone:
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: ReviewItemGone);
            case AnywayStep.NotInTrash:
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: NotInTrash);
            case AnywayStep.StagedMissing:
                Trace.TraceWarning($"Import anyway of review item {reviewId}: '{r.Staged}' is missing; nothing was stored.");
                return new ImportOutcome(ImportOutcomeKind.Failed, Reason: StagedFileMissing);
            case AnywayStep.AlreadyStored:
                var existing = r.Existing ?? throw new UnreachableException("An AlreadyStored result names the stored row.");
                MirrorIndex(r.Sha, r.Known);
                var repaired = DropHeldCopy(r.Staged, r.Sha, existing);
                return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, existing.Id, repaired ? LibraryCopyRepaired : null);
            case AnywayStep.Committed:
                _near.IfLoaded(i => i.Promote(r.Sha, r.FileId));
                _s.Crash.Hit(CrashPoint.ReviewImportAfterCommit);
                try
                {
                    _s.Files.MoveAtomic(r.Staged, r.Stored);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    var why = DiskFull.Is(e) ? "the disk is full" : "the move failed";
                    Trace.TraceWarning($"Import anyway: file {r.FileId} is committed but {why}; the staged file stays and start-up repair moves it: {e.Message}");
                    return new ImportOutcome(ImportOutcomeKind.Failed, r.FileId, ImportOutcome.StoredMovePendingPrefix + e.Message);
                }

                Announce(r.FileId, r.Moving);
                return new ImportOutcome(ImportOutcomeKind.Imported, r.FileId);
            default:
                // Restore and Restored are the restore path's own steps; they never reach the file step of a commit.
                throw new UnreachableException($"Import review step {r.Step} has no file step here.");
        }
    }

    // After the commit. As for OnImported: a failure here never changes the outcome.
    private void Tell(Placed placed)
    {
        if (!placed.Tree && placed.Folders.Count == 0) return;
        try
        {
            FoldersCommitted?.Invoke(placed.Tree, placed.Folders);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Import review: the folder changes could not be told: {e.Message}");
        }
    }

    // As the pipeline: the follow-up's failure never changes the outcome.
    private void Announce(long fileId, FileType? moving)
    {
        if (moving is null) return;
        try
        {
            OnImported?.Invoke(fileId, moving);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Import anyway: the follow-up of file {fileId} could not be queued: {e.Message}");
        }
    }

    private async Task<bool> EndHoldAsync(long reviewId, bool ignore)
    {
        using var gate = EnterGate();
        var layout = _s.Layout;   // fixed while the gate is held
        RequireHeldCopyOrProof(reviewId, layout);
        // Before the hold ends: a library file that does not verify takes the held copy now, or the item stays.
        var repaired = RepairFromHeldCopy(reviewId, layout);
        var r = await _s.Db.Writer.RunAsync((c, tx) => EndHold(c, tx, reviewId, ignore, layout)).ConfigureAwait(false);
        if (r is null) return repaired;
        MirrorIndex(r.Sha, r.Known);
        return DropHeldCopy(r.Staged, r.Sha, r.Existing) || repaired;
    }

    private bool RepairFromHeldCopy(long reviewId, LibraryLayout layout)
    {
        ReviewItem? item;
        using (var c = _s.Db.OpenReader()) item = ImportReviewRepository.Get(c, null, reviewId);
        return item is not null
               && TrashPlacement.PlaceCopyIfNeeded(_s, Path.Combine(layout.StagingDir, item.StagedName), item.File.Sha256)
                   != TrashPlacement.HeldCopyUse.NotNeeded;
    }

    // A held copy that is not found is gone only when the folder is the library's: a drive pulled since the last look hides
    // every copy, and ending the hold then would drop the only record of one.
    private void RequireHeldCopyOrProof(long reviewId, LibraryLayout layout)
    {
        string staged;
        using (var c = _s.Db.OpenReader())
        {
            if (ImportReviewRepository.Get(c, null, reviewId) is not { } item) return;
            staged = Path.Combine(layout.StagingDir, item.StagedName);
        }

        if (!_s.Files.Exists(staged) && !_s.ProveFilesRoot()) throw new FilesRootUnavailableException();
    }

    // Writer thread. The review row is read here, inside the transaction, so a racing action sees it gone.
    private AnywayResult CommitHeld(SqliteConnection c, SqliteTransaction tx, long reviewId, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return AnywayResult.Gone;
        // Never resolved against a file in the Trash, which a purge would take away: restored instead.
        if (item.Kind == ImportPipeline.InTrash || FilesRepository.GetBySha(c, tx, item.File.Sha256) is { Status: "trashed" }) return AnywayResult.Restore;
        return CommitItem(c, tx, item, layout);
    }

    // Writer thread: Import anyway's commit of a review row read in this transaction.
    private AnywayResult CommitItem(SqliteConnection c, SqliteTransaction tx, ReviewItem item, LibraryLayout layout)
    {
        var f = item.File;
        var staged = Path.Combine(layout.StagingDir, item.StagedName);
        var stored = layout.StoredPath(f.Sha256, f.Ext);
        var now = _s.Clock.NowMs;

        // Stored meanwhile by another writer: a duplicate after all (spec §5 step 1). Checked under the single writer, so
        // the insert below cannot hit the files UNIQUE(sha256) index.
        if (FilesRepository.GetBySha(c, tx, f.Sha256) is { } existing)
        {
            FileNamesRepository.Add(c, tx, existing.Id, item.ArrivalName, "import", now);
            var there = FolderPlacement.PlaceIn(c, tx, item.FolderTargets, existing.Id, now);
            ImportReviewRepository.Delete(c, tx, item.Id);
            return new AnywayResult(AnywayStep.AlreadyStored, f.Sha256, staged, stored, 0, existing,
                KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, f.Sha256.ToArray())) { Placed = there };
        }

        // Never a row pointing at nothing. A held item keeps no mtime; a rename keeps the staged file's.
        if (_s.Files.Stat(staged) is not { } stat) return new AnywayResult(AnywayStep.StagedMissing, f.Sha256, staged, stored, 0, null, null);
        // Import review keeps no Busy bit (ImageAnalysis.Busy): an SVG held unrendered may have found no render slot, so it
        // is analysed again (plan Task 6b). At worst one needless pass for an SVG the pre-scan refused or that timed out.
        var due = f.DecodeState == DecodeState.Unsupported && FileType.FromStored(f.Mime, f.Ext).Kind == MediaKind.Vector;
        var id = ImportPipeline.CommitNew(c, tx, f with { DiskMtime = stat.LastWriteMs, ReanalysisDue = due }, item.ArrivalName, now);
        var placed = FolderPlacement.PlaceIn(c, tx, item.FolderTargets, id, now);
        ImportReviewRepository.Delete(c, tx, item.Id);
        return new AnywayResult(AnywayStep.Committed, f.Sha256, staged, stored, id, null, null, ImportPipeline.MovingType(f)) { Placed = placed };
    }

    // Writer thread: Restore now's DB step. The review row and its match are read again inside the transaction.
    /// <param name="hollow">The match by pixels that has no good file: not restored in the held copy's place.</param>
    private AnywayResult RestoreHeld(SqliteConnection c, SqliteTransaction tx, long reviewId, bool anyKind, long? hollow, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return AnywayResult.Gone;
        if (!anyKind && item.Kind != ImportPipeline.InTrash) return AnywayResult.NotInTrash;
        var f = item.File;
        // The file with these bytes (a trashed copy, or bytes stored meanwhile), else the trashed file with these pixels.
        var target = FilesRepository.GetBySha(c, tx, f.Sha256)
                     ?? (item.Kind == ImportPipeline.InTrash && item.MatchFileId is long match ? FilesRepository.GetById(c, tx, match) : null);
        if (target is null || (target.Id == hollow && target.Sha256 != f.Sha256)) return CommitItem(c, tx, item, layout);   // nothing to restore

        var now = _s.Clock.NowMs;
        TrashPlacement.RestoreRow(c, tx, target, now);   // no change when restored meanwhile
        ImportPipeline.RecordMatch(c, tx, target, f, item.ArrivalName, now);
        var placed = FolderPlacement.PlaceIn(c, tx, item.FolderTargets, target.Id, now);
        ImportReviewRepository.Delete(c, tx, reviewId);
        return new AnywayResult(AnywayStep.Restored, f.Sha256, Path.Combine(layout.StagingDir, item.StagedName), "", target.Id,
            FilesRepository.GetById(c, tx, target.Id), KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, f.Sha256.ToArray())) { Placed = placed };
    }

    // Writer thread; null when the review row is gone.
    private SkipResult? EndHold(SqliteConnection c, SqliteTransaction tx, long reviewId, bool ignore, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return null;
        var sha = item.File.Sha256.ToArray();
        // Bytes the library holds stay known as they are: "ignored" would make their next import a Skip. Nor are a trashed
        // file's bytes or pixels (in_trash): their next import is held again.
        if (ignore && item.Kind != ImportPipeline.InTrash
            && KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha) is not { Status: KnownHashStatus.InLibrary or KnownHashStatus.SamePixels or KnownHashStatus.Replaced })
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha, KnownHashStatus.Ignored, null, null, item.File.PHash, false), _s.Clock.NowMs);
        }

        ImportReviewRepository.Delete(c, tx, reviewId);
        return new SkipResult(item.File.Sha256, Path.Combine(layout.StagingDir, item.StagedName), FilesRepository.GetBySha(c, tx, item.File.Sha256),
            KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha));
    }

    /// <summary>
    /// Makes the near-match index hold for these bytes what a reload from the DB would, now that their review row is gone
    /// (<see cref="KnownHashesRepository.LoadPHashes"/>): a stored file's entry, a hash-only entry under the remembered pHash
    /// of a deleted or skipped (<c>ignored</c>) file, or nothing.
    /// </summary>
    private void MirrorIndex(Hash256 sha, KnownHash? k)
    {
        if (k is { Status: KnownHashStatus.InLibrary, FileId: long id, PHash: not null }) _near.IfLoaded(i => i.Promote(sha, id));
        else if (k is { Status: KnownHashStatus.Deleted or KnownHashStatus.Ignored, PHash: ulong ph })
        {
            // The held newcomer's entry may carry another pHash than the row (a remembered deletion keeps its own).
            _near.IfLoaded(i =>
            {
                i.Remove(sha);
                i.Add(ph, new PHashRef(null, sha));
            });
        }
        else _near.IfLoaded(i => i.Remove(sha));
    }

    /// <summary>
    /// Drops the held copy <paramref name="staged"/> of <paramref name="sha"/> once its review row is gone, unless it is
    /// needed: when <paramref name="row"/> (the file the action resolved against, read in its transaction) has these very
    /// bytes, under whatever extension, and its file does not verify where its status says, the held copy becomes that file
    /// (<see cref="TrashPlacement.PlaceCopyIfNeeded"/>, under the row's extension; true then); the caller holds the
    /// <see cref="MaintenanceGate"/> shared. When that fails, the copy stays in <c>.staging</c>: start-up repair puts one
    /// under the row's extension in place or deletes it once the row's file verifies, and the library check reports one under
    /// another extension on the row while the row's file is missing (spec §8).
    /// </summary>
    private bool DropHeldCopy(string staged, Hash256 sha, FileRow? row)
    {
        if (row is not null && row.Sha256 == sha)
        {
            try
            {
                if (TrashPlacement.PlaceCopyIfNeeded(_s, staged, sha) != TrashPlacement.HeldCopyUse.NotNeeded) return true;
            }
            catch (HeldCopyKeptException e)
            {
                Trace.TraceWarning($"Import review: the held copy of file {row.Id} is kept for start-up repair: {e.Message}");
                return false;
            }
        }

        TryDelete(staged);
        return false;
    }

    // Best effort: the DB no longer references the file, and the library check removes a leftover (spec §8).
    private void TryDelete(string path)
    {
        try
        {
            if (_s.Files.Exists(path)) _s.Files.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Import review: could not delete '{path}', the library check removes it later: {e.Message}");
        }
    }

    /// <summary>
    /// Gone and NotInTrash: nothing changed. Restore: Import anyway must restore instead (nothing changed yet). Restored:
    /// Restore now's commit, <see cref="AnywayResult.Existing"/> the restored row as committed.
    /// </summary>
    private enum AnywayStep { Gone, NotInTrash, StagedMissing, AlreadyStored, Committed, Restore, Restored }

    private sealed record AnywayResult(AnywayStep Step, Hash256 Sha, string Staged, string Stored, long FileId, FileRow? Existing, KnownHash? Known, FileType? Moving = null)
    {
        public Placed Placed { get; init; } = Placed.Nowhere;

        public static readonly AnywayResult Gone = new(AnywayStep.Gone, default, "", "", 0, null, null);
        public static readonly AnywayResult NotInTrash = new(AnywayStep.NotInTrash, default, "", "", 0, null, null);
        public static readonly AnywayResult Restore = new(AnywayStep.Restore, default, "", "", 0, null, null);
    }

    private sealed record SkipResult(Hash256 Sha, string Staged, FileRow? Existing, KnownHash? Known);
}
