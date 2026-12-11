namespace TagSystem.Core.Import;

public enum ImportOutcomeKind { Imported, AlreadyInLibrary, SamePixels, OriginalExists, HeldForReview, Skipped, Failed }

/// <summary>What happened to the user's original when the import asked to delete it (spec §5 step 8, ST-M1-3).</summary>
public enum OriginalAction
{
    /// <summary>Not asked, or the outcome keeps no copy of the original (OriginalExists, Skipped, Failed).</summary>
    None,

    Recycled,

    /// <summary>The volume has no Recycle Bin, or recycling failed: the original stays where it is.</summary>
    KeptNoRecycleBin,

    /// <summary>The "original" is inside the library folder or the files root (a stored, staged or trashed file): never recycled.</summary>
    KeptInsideLibrary,

    /// <summary>
    /// The library's copy is in the Trash and would be purged after the trash period: the import is held in Import review
    /// (reason <c>in_trash</c>, or <c>already_held</c> for a repeat) until the user restores that copy or discards the
    /// newcomer, so the original is kept.
    /// </summary>
    KeptLibraryCopyInTrash,

    /// <summary>
    /// The Recycle Bin deleted the original permanently instead of recycling it (<c>RecycleResult.DeletedPermanently</c>):
    /// it is gone. ST-M1-3 forbids this and it should never happen; it is traced as an error.
    /// </summary>
    DeletedPermanently,
}

/// <summary>
/// Result of one import (spec §5). <see cref="FileId"/> is the library file for Imported, AlreadyInLibrary and SamePixels,
/// the replacing file for OriginalExists, the matched stored file (if any) for a near-match hold, the trashed file for an
/// <c>in_trash</c> hold (null when that file was purged before the hold committed: the review item then names its
/// SHA-256), and the committed file for a Failed outcome whose <see cref="Reason"/> starts with
/// <see cref="StoredMovePendingPrefix"/>. An import whose trashed match was restored before the hold committed is no
/// hold: it resolves as AlreadyInLibrary or SamePixels against that file.
/// </summary>
public sealed record ImportOutcome(ImportOutcomeKind Kind, long? FileId = null, string? Reason = null, OriginalAction Original = OriginalAction.None)
{
    /// <summary>
    /// Starts the reason of a Failed outcome whose file row is committed but whose move from <c>.staging</c> into the store
    /// failed (the error message follows). The staged file is kept and start-up repair finishes the move (spec §8); a
    /// re-import meanwhile resolves as AlreadyInLibrary.
    /// </summary>
    public const string StoredMovePendingPrefix = "stored_move_pending: ";
}

public sealed record ImportRequest(string SourcePath, string ArrivalName, bool DeleteOriginal);
