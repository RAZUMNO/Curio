namespace Curio.Core.Import;

/// <summary>
/// The stable reason codes of import outcomes (<see cref="ImportOutcome.Reason"/>, <c>ImportJobResult.Reason</c>), in one
/// place. A reason is a code, optionally followed by <see cref="DetailSeparator"/> and a detail (an exception's message);
/// the App maps the code to its text in <c>Strings.resx</c> and may show the detail beside it.
/// </summary>
public static class ImportReasons
{
    /// <summary>Joins a code and its detail: <c>io_error: The process cannot access the file…</c>.</summary>
    public const string DetailSeparator = ": ";

    /// <summary>HeldForReview: the pixels are close to a library file (or a file held or remembered as deleted).</summary>
    public const string NearMatch = "near_match";

    /// <summary>HeldForReview: the bytes were deleted from the library with "do not re-import".</summary>
    public const string PreviouslyDeleted = "previously_deleted";

    /// <summary>HeldForReview: the bytes or pixels match a library file in the Trash.</summary>
    public const string InTrash = "in_trash";

    /// <summary>HeldForReview or Skipped: these bytes already wait in Import review.</summary>
    public const string AlreadyHeld = "already_held";

    /// <summary>Skipped: these bytes waited in Import review, and that wait ended (Skip or Discard) while they arrived.</summary>
    public const string HoldGone = "hold_gone";

    /// <summary>Skipped: the user chose to skip these bytes before.</summary>
    public const string Ignored = "ignored";

    /// <summary>Skipped: a resumed job whose original is gone (most likely it finished and recycled it before the app stopped).</summary>
    public const string OriginalRemoved = "original_removed";

    /// <summary>Skipped: the job was cancelled.</summary>
    public const string Cancelled = "cancelled";

    /// <summary>Failed: the file to import was not found.</summary>
    public const string SourceMissing = "source_missing";

    /// <summary>Failed: the file changed while it was being copied.</summary>
    public const string SourceChanged = "source_changed";

    /// <summary>Failed: access was denied (detail: the message).</summary>
    public const string AccessDenied = "access_denied";

    /// <summary>Failed: another I/O error (detail: the message).</summary>
    public const string IoError = "io_error";

    /// <summary>Failed: the commit hit a unique index that no stored row explains (detail: the message).</summary>
    public const string CommitConflict = "commit_conflict";

    /// <summary>Failed: the row is committed but its move into the store failed; start-up repair finishes it (detail: the message).</summary>
    public const string StoredMovePending = "stored_move_pending";

    /// <summary>Failed: any other error (detail: the message).</summary>
    public const string Error = "error";

    /// <summary>Failed: the job recorded no outcome that can be read.</summary>
    public const string NoOutcome = "no_outcome";

    /// <summary>Every reason code above (not <see cref="DetailSeparator"/>).</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        NearMatch, PreviouslyDeleted, InTrash, AlreadyHeld, HoldGone, Ignored, OriginalRemoved, Cancelled, SourceMissing, SourceChanged,
        AccessDenied, IoError, CommitConflict, StoredMovePending, Error, NoOutcome,
    ];

    /// <summary>The code, followed by the separator and the detail when there is one.</summary>
    public static string WithDetail(string code, string? detail) =>
        string.IsNullOrEmpty(detail) ? code : code + DetailSeparator + detail;

    /// <summary>The code of a reason: the text before the first separator, or all of it.</summary>
    public static string? Code(string? reason)
    {
        if (reason is null) return null;
        var at = reason.IndexOf(DetailSeparator, StringComparison.Ordinal);
        return at < 0 ? reason : reason[..at];
    }

    /// <summary>The detail of a reason: the text after the first separator; null when there is none.</summary>
    public static string? Detail(string? reason)
    {
        if (reason is null) return null;
        var at = reason.IndexOf(DetailSeparator, StringComparison.Ordinal);
        return at < 0 ? null : reason[(at + DetailSeparator.Length)..];
    }

    /// <summary>
    /// The reason of an import that failed with <paramref name="e"/>. A missing file is <see cref="SourceMissing"/> when it
    /// is the source (or the exception names no file); a missing file the exception names otherwise (a staged copy, say) is
    /// an <see cref="IoError"/>. A missing folder names no path: it is <see cref="SourceMissing"/> only when
    /// <paramref name="sourceGone"/> says the source file (or its folder) no longer exists, else an <see cref="IoError"/>
    /// (most likely a library folder, as the import checks the source is there before it starts).
    /// </summary>
    /// <param name="sourceGone">Asked only for a <see cref="DirectoryNotFoundException"/>; none means the source is there.</param>
    public static string ForFailure(Exception e, string sourcePath, Func<bool>? sourceGone = null)
    {
        ArgumentNullException.ThrowIfNull(e);
        return e switch
        {
            FileNotFoundException f when f.FileName is null || SamePath(f.FileName, sourcePath) => SourceMissing,
            DirectoryNotFoundException when sourceGone?.Invoke() == true => SourceMissing,
            SourceChangedException => SourceChanged,
            UnauthorizedAccessException => WithDetail(AccessDenied, e.Message),
            IOException => WithDetail(IoError, e.Message),
            _ => WithDetail(Error, e.Message),
        };
    }

    // Windows path rules on every OS (frame ST-2): case-insensitive.
    private static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
