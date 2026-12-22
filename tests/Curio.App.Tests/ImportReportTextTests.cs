using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Xunit;

namespace Curio.App.Tests;

public class ImportReportTextTests
{
    internal static ImportReport Report(params (ImportOutcomeKind Kind, OriginalAction Original, int Count)[] items) =>
        ImportReport.Build(items.SelectMany(i => Enumerable.Range(0, i.Count).Select(n =>
            ($"/in/{i.Kind}-{i.Original}-{n}.png", new ImportJobResult(i.Kind.ToString(), null, null, i.Original.ToString())))));

    [Fact]
    public void Headline_counts_per_kind()
    {
        var report = Report((ImportOutcomeKind.Failed, OriginalAction.None, 1), (ImportOutcomeKind.Imported, OriginalAction.None, 120),
            (ImportOutcomeKind.HeldForReview, OriginalAction.None, 2), (ImportOutcomeKind.AlreadyInLibrary, OriginalAction.None, 3),
            (ImportOutcomeKind.SamePixels, OriginalAction.None, 4), (ImportOutcomeKind.OriginalExists, OriginalAction.None, 5),
            (ImportOutcomeKind.Skipped, OriginalAction.None, 6));

        Assert.Equal(
            [
                string.Format(Strings.ReportImported, 120), string.Format(Strings.ReportAlreadyInLibrary, 3),
                string.Format(Strings.ReportSamePixels, 4), string.Format(Strings.ReportOriginalExists, 5),
                string.Format(Strings.ReportHeld, 2), string.Format(Strings.ReportSkipped, 6), string.Format(Strings.ReportFailed, 1),
            ],
            ImportReportText.Headline(report));
    }

    public static TheoryData<OriginalAction> Actions => [.. Enum.GetValues<OriginalAction>()];

    [Theory]
    [MemberData(nameof(Actions))]
    public void Kept_originals_one_line_per_reason(OriginalAction action)
    {
        var lines = ImportReportText.Originals(Report((ImportOutcomeKind.Imported, action, 3)));

        if (action == OriginalAction.None)
        {
            Assert.Empty(lines);
            return;
        }

        var line = Assert.Single(lines);
        Assert.Contains("3", line, StringComparison.Ordinal);
        // No two actions share a sentence.
        var others = Enum.GetValues<OriginalAction>().Where(a => a != action && a != OriginalAction.None)
            .SelectMany(a => ImportReportText.Originals(Report((ImportOutcomeKind.Imported, a, 3))));
        Assert.DoesNotContain(line, others);
    }

    [Fact]
    public void Recycled_and_single_originals_read_right()
    {
        Assert.Equal([string.Format(Strings.ReportRecycled, 2)],
            ImportReportText.Originals(Report((ImportOutcomeKind.Imported, OriginalAction.Recycled, 2))));
        Assert.Equal([Strings.ReportRecycledOne], ImportReportText.Originals(Report((ImportOutcomeKind.Imported, OriginalAction.Recycled, 1))));
        Assert.Equal([Strings.ReportDeletedPermanentlyOne],
            ImportReportText.Originals(Report((ImportOutcomeKind.Imported, OriginalAction.DeletedPermanently, 1))));
    }

    [Fact]
    public void Deleted_permanently_is_never_kept()
    {
        var lines = ImportReportText.Originals(Report((ImportOutcomeKind.Imported, OriginalAction.DeletedPermanently, 2),
            (ImportOutcomeKind.Imported, OriginalAction.KeptRecycleFailed, 1)));

        Assert.Equal(2, lines.Count);
        Assert.Contains(string.Format(Strings.ReportDeletedPermanently, 2), lines);
        Assert.Contains(string.Format(Strings.ReportKeptRecycleFailed, 1), lines);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public void Every_action_but_none_and_recycled_has_a_row_text(OriginalAction action)
    {
        var text = ImportReportText.RowOriginal(action.ToString());

        if (action is OriginalAction.None or OriginalAction.Recycled) Assert.Null(text);
        else Assert.False(string.IsNullOrWhiteSpace(text) || text == Strings.RowOriginalUnknown);
    }

    [Fact]
    public void An_unknown_row_action_says_so() =>
        Assert.Equal(Strings.RowOriginalUnknown, ImportReportText.RowOriginal("SomethingNew"));

    [Fact]
    public void Toast_text()
    {
        var report = Report((ImportOutcomeKind.Imported, OriginalAction.None, 120), (ImportOutcomeKind.AlreadyInLibrary, OriginalAction.None, 3),
            (ImportOutcomeKind.HeldForReview, OriginalAction.None, 2));

        Assert.Equal("Imported 120 · 3 already in the library · 2 held for review", ImportReportText.Toast(report));
    }

    [Theory]
    [InlineData("/in/cat\u202Egnp.exe", "catgnp.exe")]
    [InlineData("/in/a\u0007\u2066b.png", "ab.png")]
    [InlineData("/in/\u202E\u200F", null)]
    public void Problem_names_are_sanitized(string path, string? name) =>
        Assert.Equal(name ?? Strings.CommonNoName, ImportReportText.ProblemName(path));
}
