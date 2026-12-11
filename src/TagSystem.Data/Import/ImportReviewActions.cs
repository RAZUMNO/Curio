using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Library;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Import;

/// <summary>
/// The Import review actions (spec §5). <em>Import anyway</em> resumes the held import at its commit step with the staged
/// bytes; <em>Skip</em> deletes the staged copy and remembers the SHA-256 as <c>ignored</c>. An <c>in_trash</c> item (its
/// bytes or pixels match a file in the Trash) has its own: <em>Restore now</em> brings that file back and resolves the
/// newcomer against it, <em>Discard</em> drops the newcomer and records nothing, and <em>Later</em> is leaving the item as
/// it is. On an in_trash item Import anyway restores (as Restore now) and Skip discards. These actions do not take the
/// pipeline's in-flight claims: each does its DB work in one writer transaction that reads the review row again, so a second
/// action on the same item (or one racing with another) finds the row gone and changes nothing. DB first, then the files
/// (spec §9.2): after a crash in between, start-up repair finishes or removes the staged file.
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

    private readonly LibrarySession _s;
    private readonly NearMatchIndex _near;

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
    /// <see cref="RestoreFromTrashAsync"/> restores it, and that path throws <see cref="LibraryBusyException"/> as it does.
    /// </summary>
    public async Task<ImportOutcome> ImportAnywayAsync(long reviewId)
    {
        var layout = _s.Layout;   // one snapshot: settings may change meanwhile
        var r = await _s.Db.Writer.RunAsync((c, tx) => CommitHeld(c, tx, reviewId, layout)).ConfigureAwait(false);
        return r.Step == AnywayStep.Restore ? await RestoreAsync(reviewId, anyKind: true).ConfigureAwait(false) : FinishCommit(r, reviewId, layout);
    }

    /// <summary>
    /// Restore now, for an <c>in_trash</c> item: the trashed file it matched is restored by <see cref="TrashService"/>'s rules
    /// (DB first, then the file is put in place), and the newcomer resolves against it as the pipeline resolves one against a
    /// live file: its arrival name is added, and other bytes with that file's pixels get their SHA-256 and MD5 recorded as
    /// <c>same_pixels</c> (step 7), in the transaction that removes the review row; then the held copy is dropped →
    /// AlreadyInLibrary or SamePixels. A match restored meanwhile is not restored again; a match purged meanwhile leaves
    /// nothing to restore, so the held copy is imported as Import anyway imports it. Holds the <see cref="MaintenanceGate"/> shared.
    /// </summary>
    /// <returns>Skipped with <see cref="ReviewItemGone"/>, or with <see cref="NotInTrash"/> for another kind of item, when nothing changed.</returns>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing changed.</exception>
    /// <exception cref="IOException">Putting the restored file in place failed (as in <see cref="TrashService.RestoreAsync"/>): the
    /// DB change stands, and the held copy stays for the library check.</exception>
    public Task<ImportOutcome> RestoreFromTrashAsync(long reviewId) => RestoreAsync(reviewId, anyKind: false);

    /// <summary>
    /// Ends the hold without storing the file: the SHA-256 becomes <c>ignored</c> (its <c>first_seen</c> kept) unless the
    /// library holds those bytes, and the review row goes, in one transaction; then the staged copy is deleted. A second
    /// call, or a call after Import anyway, does nothing. On an <c>in_trash</c> item it discards (<see cref="DiscardAsync"/>):
    /// those bytes or pixels are a trashed file's, which the user may still restore, so they are not ignored.
    /// </summary>
    public Task SkipAsync(long reviewId) => EndHoldAsync(reviewId, ignore: true);

    /// <summary>
    /// Discard: ends the hold and records nothing (no name, no hash row); the review row goes, then the staged copy is
    /// deleted, so importing the same file again holds it again. Meant for <c>in_trash</c> items; it ends any other hold the
    /// same way. A second call, or a call after another action, does nothing.
    /// </summary>
    public Task DiscardAsync(long reviewId) => EndHoldAsync(reviewId, ignore: false);

    /// <param name="anyKind">Restore for an item of any kind (Import anyway found its bytes in the Trash), not only an in_trash one.</param>
    private async Task<ImportOutcome> RestoreAsync(long reviewId, bool anyKind)
    {
        using var gate = _s.Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        var layout = _s.Layout;   // fixed while the gate is held: a files-root move needs it exclusively
        var r = await _s.Db.Writer.RunAsync((c, tx) => RestoreHeld(c, tx, reviewId, anyKind, layout)).ConfigureAwait(false);
        if (r.Step != AnywayStep.Restored) return FinishCommit(r, reviewId, layout);

        var target = r.Existing!;
        MirrorIndex(r.Sha, r.Known);
        _s.Crash.Hit(CrashPoint.RestoreAfterDb);
        TrashService.PlaceFile(_s, target.Id);
        // The held copy of a restored file's own bytes is the one its row waits for when the file was found nowhere.
        if (!IsPendingMoveSource(r.Staged, target, layout)) TryDelete(r.Staged);
        return new ImportOutcome(target.Sha256 == r.Sha ? ImportOutcomeKind.AlreadyInLibrary : ImportOutcomeKind.SamePixels, target.Id);
    }

    /// <summary>Import anyway's file step for a commit of <see cref="CommitItem"/> (or the end of an action that found nothing to do).</summary>
    private ImportOutcome FinishCommit(AnywayResult r, long reviewId, LibraryLayout layout)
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
            case AnywayStep.AlreadyStored when r.Existing is { } existing:
                MirrorIndex(r.Sha, r.Known);
                if (!IsPendingMoveSource(r.Staged, existing, layout)) TryDelete(r.Staged);
                return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, existing.Id);
        }

        Debug.Assert(r.Step == AnywayStep.Committed);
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

        return new ImportOutcome(ImportOutcomeKind.Imported, r.FileId);
    }

    private async Task EndHoldAsync(long reviewId, bool ignore)
    {
        var layout = _s.Layout;
        var r = await _s.Db.Writer.RunAsync((c, tx) => EndHold(c, tx, reviewId, ignore, layout)).ConfigureAwait(false);
        if (r is null) return;
        MirrorIndex(r.Sha, r.Known);
        if (r.Existing is null || !IsPendingMoveSource(r.Staged, r.Existing, layout)) TryDelete(r.Staged);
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
            ImportReviewRepository.Delete(c, tx, item.Id);
            return new AnywayResult(AnywayStep.AlreadyStored, f.Sha256, staged, stored, 0, existing,
                KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, f.Sha256.ToArray()));
        }

        // Never a row pointing at nothing. A held item keeps no mtime; a rename keeps the staged file's.
        if (_s.Files.Stat(staged) is not { } stat) return new AnywayResult(AnywayStep.StagedMissing, f.Sha256, staged, stored, 0, null, null);
        var id = ImportPipeline.CommitNew(c, tx, f with { DiskMtime = stat.LastWriteMs }, item.ArrivalName, now);
        ImportReviewRepository.Delete(c, tx, item.Id);
        return new AnywayResult(AnywayStep.Committed, f.Sha256, staged, stored, id, null, null);
    }

    // Writer thread: Restore now's DB step. The review row and its match are read again inside the transaction.
    private AnywayResult RestoreHeld(SqliteConnection c, SqliteTransaction tx, long reviewId, bool anyKind, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return AnywayResult.Gone;
        if (!anyKind && item.Kind != ImportPipeline.InTrash) return AnywayResult.NotInTrash;
        var f = item.File;
        // The file with these bytes (a trashed copy, or bytes stored meanwhile), else the trashed file with these pixels.
        var target = FilesRepository.GetBySha(c, tx, f.Sha256)
                     ?? (item.Kind == ImportPipeline.InTrash && item.MatchFileId is long match ? FilesRepository.GetById(c, tx, match) : null);
        if (target is null) return CommitItem(c, tx, item, layout);   // purged meanwhile: nothing to restore

        var now = _s.Clock.NowMs;
        TrashService.RestoreRow(c, tx, target, now);   // no change when restored meanwhile
        FileNamesRepository.Add(c, tx, target.Id, item.ArrivalName, "import", now);
        if (target.Sha256 != f.Sha256)
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.SamePixels, target.Id, null, f.PHash, false), now);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, f.Md5.ToArray(), KnownHashStatus.SamePixels, target.Id, null, null, false), now);
        }

        ImportReviewRepository.Delete(c, tx, reviewId);
        return new AnywayResult(AnywayStep.Restored, f.Sha256, Path.Combine(layout.StagingDir, item.StagedName), "", target.Id,
            FilesRepository.GetById(c, tx, target.Id), KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, f.Sha256.ToArray()));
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
    /// (<see cref="KnownHashesRepository.LoadPHashes"/>): a stored file's entry, a remembered deletion's hash-only entry, or nothing.
    /// </summary>
    private void MirrorIndex(Hash256 sha, KnownHash? k)
    {
        if (k is { Status: KnownHashStatus.InLibrary, FileId: long id, PHash: not null }) _near.IfLoaded(i => i.Promote(sha, id));
        else if (k is not { Status: KnownHashStatus.Deleted, PHash: not null }) _near.IfLoaded(i => i.Remove(sha));
    }

    /// <summary>
    /// True when <paramref name="staged"/> is the staged copy a committed row still waits for: these bytes under its
    /// extension, while its file is not yet where its status says (start-up repair moves it there, spec §8).
    /// </summary>
    private bool IsPendingMoveSource(string staged, FileRow existing, LibraryLayout layout)
    {
        var target = existing.Status == "trashed" ? layout.TrashPath(existing.Sha256, existing.Ext) : layout.StoredPath(existing.Sha256, existing.Ext);
        return string.Equals(Path.GetFileName(staged), Path.GetFileName(layout.StagedPath(existing.Sha256, existing.Ext)), StringComparison.OrdinalIgnoreCase)
               && !_s.Files.Exists(target);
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

    private sealed record AnywayResult(AnywayStep Step, Hash256 Sha, string Staged, string Stored, long FileId, FileRow? Existing, KnownHash? Known)
    {
        public static readonly AnywayResult Gone = new(AnywayStep.Gone, default, "", "", 0, null, null);
        public static readonly AnywayResult NotInTrash = new(AnywayStep.NotInTrash, default, "", "", 0, null, null);
        public static readonly AnywayResult Restore = new(AnywayStep.Restore, default, "", "", 0, null, null);
    }

    private sealed record SkipResult(Hash256 Sha, string Staged, FileRow? Existing, KnownHash? Known);
}
