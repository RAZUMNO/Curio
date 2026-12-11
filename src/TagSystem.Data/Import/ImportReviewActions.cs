using System.Diagnostics;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Library;
using TagSystem.Data.Library;
using TagSystem.Data.Repositories;

namespace TagSystem.Data.Import;

/// <summary>
/// The Import review actions (spec §5). <em>Import anyway</em> resumes the held import at its commit step with the staged
/// bytes; <em>Skip</em> deletes the staged copy and remembers the SHA-256 as <c>ignored</c>. These actions do not take the
/// pipeline's in-flight claims: each does its DB work in one writer transaction that reads the review row again, so a second
/// action on the same item (or one racing with the other) finds the row gone and changes nothing. DB first, then the files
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
    /// transaction), then the rename into the store. Bytes stored meanwhile resolve as AlreadyInLibrary.
    /// </summary>
    public async Task<ImportOutcome> ImportAnywayAsync(long reviewId)
    {
        var layout = _s.Layout;   // one snapshot: settings may change meanwhile
        var r = await _s.Db.Writer.RunAsync((c, tx) => CommitHeld(c, tx, reviewId, layout)).ConfigureAwait(false);
        switch (r.Step)
        {
            case AnywayStep.Gone:
                return new ImportOutcome(ImportOutcomeKind.Skipped, Reason: ReviewItemGone);
            case AnywayStep.StagedMissing:
                Trace.TraceWarning($"Import anyway of review item {reviewId}: '{r.Staged}' is missing; nothing was stored.");
                return new ImportOutcome(ImportOutcomeKind.Failed, Reason: StagedFileMissing);
            case AnywayStep.AlreadyStored when r.Existing is { } existing:
                MirrorIndex(r.Sha, r.Known);
                if (!IsPendingMoveSource(r.Staged, existing, layout)) TryDelete(r.Staged);
                return new ImportOutcome(ImportOutcomeKind.AlreadyInLibrary, existing.Id, existing.Status == "trashed" ? ImportPipeline.InTrash : null);
        }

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

    /// <summary>
    /// Ends the hold without storing the file: the SHA-256 becomes <c>ignored</c> (its <c>first_seen</c> kept) unless the
    /// library holds those bytes, and the review row goes, in one transaction; then the staged copy is deleted. A second
    /// call, or a call after Import anyway, does nothing.
    /// </summary>
    public async Task SkipAsync(long reviewId)
    {
        var layout = _s.Layout;
        var r = await _s.Db.Writer.RunAsync((c, tx) => SkipHeld(c, tx, reviewId, layout)).ConfigureAwait(false);
        if (r is null) return;
        MirrorIndex(r.Sha, r.Known);
        if (r.Existing is null || !IsPendingMoveSource(r.Staged, r.Existing, layout)) TryDelete(r.Staged);
    }

    // Writer thread. The review row is read here, inside the transaction, so a racing action sees it gone.
    private AnywayResult CommitHeld(SqliteConnection c, SqliteTransaction tx, long reviewId, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return AnywayResult.Gone;
        var f = item.File;
        var staged = Path.Combine(layout.StagingDir, item.StagedName);
        var stored = layout.StoredPath(f.Sha256, f.Ext);
        var now = _s.Clock.NowMs;

        // Stored meanwhile by another writer: a duplicate after all (spec §5 step 1). Checked under the single writer, so
        // the insert below cannot hit the files UNIQUE(sha256) index.
        if (FilesRepository.GetBySha(c, tx, f.Sha256) is { } existing)
        {
            FileNamesRepository.Add(c, tx, existing.Id, item.ArrivalName, "import", now);
            ImportReviewRepository.Delete(c, tx, reviewId);
            return new AnywayResult(AnywayStep.AlreadyStored, f.Sha256, staged, stored, 0, existing,
                KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, f.Sha256.ToArray()));
        }

        // Never a row pointing at nothing. A held item keeps no mtime; a rename keeps the staged file's.
        if (_s.Files.Stat(staged) is not { } stat) return new AnywayResult(AnywayStep.StagedMissing, f.Sha256, staged, stored, 0, null, null);
        var id = ImportPipeline.CommitNew(c, tx, f with { DiskMtime = stat.LastWriteMs }, item.ArrivalName, now);
        ImportReviewRepository.Delete(c, tx, reviewId);
        return new AnywayResult(AnywayStep.Committed, f.Sha256, staged, stored, id, null, null);
    }

    // Writer thread; null when the review row is gone.
    private SkipResult? SkipHeld(SqliteConnection c, SqliteTransaction tx, long reviewId, LibraryLayout layout)
    {
        if (ImportReviewRepository.Get(c, tx, reviewId) is not { } item) return null;
        var sha = item.File.Sha256.ToArray();
        // Bytes the library holds stay known as they are: "ignored" would make their next import a Skip.
        if (KnownHashesRepository.Get(c, tx, HashAlgo.Sha256, sha) is not { Status: KnownHashStatus.InLibrary or KnownHashStatus.SamePixels or KnownHashStatus.Replaced })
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

    private enum AnywayStep { Gone, StagedMissing, AlreadyStored, Committed }

    private sealed record AnywayResult(AnywayStep Step, Hash256 Sha, string Staged, string Stored, long FileId, FileRow? Existing, KnownHash? Known)
    {
        public static readonly AnywayResult Gone = new(AnywayStep.Gone, default, "", "", 0, null, null);
    }

    private sealed record SkipResult(Hash256 Sha, string Staged, FileRow? Existing, KnownHash? Known);
}
