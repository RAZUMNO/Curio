using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Import;

namespace Curio.App.ViewModels;

/// <summary>An <see cref="ImportReport"/> in words.</summary>
public static class ImportReportText
{
    private static readonly ImportOutcomeKind[] HeadlineOrder =
    [
        ImportOutcomeKind.Imported, ImportOutcomeKind.AlreadyInLibrary, ImportOutcomeKind.SamePixels, ImportOutcomeKind.OriginalExists,
        ImportOutcomeKind.HeldForReview, ImportOutcomeKind.Skipped, ImportOutcomeKind.Failed,
    ];

    /// <summary>How many ended each way, one line per outcome that occurred.</summary>
    public static IReadOnlyList<string> Headline(ImportReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return [.. HeadlineOrder.Where(k => r.ByKind.GetValueOrDefault(k) > 0).Select(k => Format(KindFormat(k), r.ByKind[k]))];
    }

    /// <summary>
    /// What happened to the originals, one line per action that occurred. A permanently deleted original has its own warning
    /// line: it is never counted as kept or recycled.
    /// </summary>
    public static IReadOnlyList<string> Originals(ImportReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        return [.. Enum.GetValues<OriginalAction>()
            .Where(a => a != OriginalAction.None && r.Originals.GetValueOrDefault(a) > 0)
            .Select(a => OriginalLine(a, r.Originals[a]))];
    }

    /// <summary>The line of <see cref="Originals"/> about permanently deleted originals, or null: it is shown as a warning.</summary>
    public static string? DeletedWarning(ImportReport r)
    {
        ArgumentNullException.ThrowIfNull(r);
        var count = r.Originals.GetValueOrDefault(OriginalAction.DeletedPermanently);
        return count > 0 ? OriginalLine(OriginalAction.DeletedPermanently, count) : null;
    }

    /// <summary>A problem file's name as the report shows it.</summary>
    internal static string ProblemName(string sourcePath) => NameText.Of(Path.GetFileName(sourcePath));

    /// <summary>The batch's headline on one line.</summary>
    public static string Toast(ImportReport r) => string.Join(Strings.ReportSeparator, Headline(r));

    /// <summary>Why one file's original is still there (or gone for good); null when it was recycled or not asked for.</summary>
    internal static string? RowOriginal(string original) => original switch
    {
        nameof(OriginalAction.KeptNoRecycleBin) => Strings.RowKeptNoRecycleBin,
        nameof(OriginalAction.KeptRecycleBinOff) => Strings.RowKeptRecycleBinOff,
        nameof(OriginalAction.KeptTooBigForRecycleBin) => Strings.RowKeptTooBig,
        nameof(OriginalAction.KeptRecycleSizeUnknown) => Strings.RowKeptSizeUnknown,
        nameof(OriginalAction.KeptRecycleFailed) => Strings.RowKeptRecycleFailed,
        nameof(OriginalAction.KeptInsideLibrary) => Strings.RowKeptInsideLibrary,
        nameof(OriginalAction.KeptLibraryCopyInTrash) => Strings.RowKeptCopyInTrash,
        nameof(OriginalAction.KeptLibraryCopyMissing) => Strings.RowKeptCopyMissing,
        nameof(OriginalAction.KeptSourceChanged) => Strings.RowKeptSourceChanged,
        nameof(OriginalAction.DeletedPermanently) => Strings.RowDeletedPermanently,
        nameof(OriginalAction.None) or nameof(OriginalAction.Recycled) => null,
        _ => Strings.RowOriginalUnknown,
    };

    private static string KindFormat(ImportOutcomeKind kind) => kind switch
    {
        ImportOutcomeKind.Imported => Strings.ReportImported,
        ImportOutcomeKind.AlreadyInLibrary => Strings.ReportAlreadyInLibrary,
        ImportOutcomeKind.SamePixels => Strings.ReportSamePixels,
        ImportOutcomeKind.OriginalExists => Strings.ReportOriginalExists,
        ImportOutcomeKind.HeldForReview => Strings.ReportHeld,
        ImportOutcomeKind.Skipped => Strings.ReportSkipped,
        _ => Strings.ReportFailed,
    };

    private static string OriginalLine(OriginalAction action, int count) => action switch
    {
        OriginalAction.Recycled => count == 1 ? Strings.ReportRecycledOne : Format(Strings.ReportRecycled, count),
        OriginalAction.DeletedPermanently => count == 1 ? Strings.ReportDeletedPermanentlyOne : Format(Strings.ReportDeletedPermanently, count),
        OriginalAction.KeptNoRecycleBin => Format(Strings.ReportKeptNoRecycleBin, count),
        OriginalAction.KeptRecycleBinOff => Format(Strings.ReportKeptRecycleBinOff, count),
        OriginalAction.KeptTooBigForRecycleBin => Format(Strings.ReportKeptTooBig, count),
        OriginalAction.KeptRecycleSizeUnknown => Format(Strings.ReportKeptSizeUnknown, count),
        OriginalAction.KeptRecycleFailed => Format(Strings.ReportKeptRecycleFailed, count),
        OriginalAction.KeptInsideLibrary => Format(Strings.ReportKeptInsideLibrary, count),
        OriginalAction.KeptLibraryCopyInTrash => Format(Strings.ReportKeptCopyInTrash, count),
        OriginalAction.KeptLibraryCopyMissing => Format(Strings.ReportKeptCopyMissing, count),
        OriginalAction.KeptSourceChanged => Format(Strings.ReportKeptSourceChanged, count),
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
    };

    private static string Format(string format, int count) => string.Format(CultureInfo.CurrentCulture, format, count);
}
