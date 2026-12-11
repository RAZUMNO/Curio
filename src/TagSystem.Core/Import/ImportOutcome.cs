namespace TagSystem.Core.Import;

public enum ImportOutcomeKind { Imported, AlreadyInLibrary, SamePixels, OriginalExists, HeldForReview, Skipped, Failed }

/// <summary>What happened to the user's original when the import asked to delete it (spec §5 step 8, ST-M1-3).</summary>
public enum OriginalAction { None, Recycled, KeptNoRecycleBin }

/// <summary>
/// Result of one import (spec §5). <see cref="FileId"/> is the library file for Imported, AlreadyInLibrary and SamePixels,
/// the replacing file for OriginalExists, and the matched stored file (if any) for a near-match hold.
/// </summary>
public sealed record ImportOutcome(ImportOutcomeKind Kind, long? FileId = null, string? Reason = null, OriginalAction Original = OriginalAction.None);

public sealed record ImportRequest(string SourcePath, string ArrivalName, bool DeleteOriginal);
