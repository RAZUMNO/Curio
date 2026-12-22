using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Xunit;

namespace Curio.App.Tests;

public class ReasonTextTests
{
    private const string Unknown = "some_new_code";

    [Fact]
    public void Every_reason_code_has_text()
    {
        var texts = ImportReasons.All.Select(code => ReasonText.For("Failed", code)).ToList();

        Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        Assert.Equal(texts.Count, texts.Distinct().Count());
        for (var i = 0; i < texts.Count; i++)
        {
            var code = ImportReasons.All[i];
            Assert.NotEqual(string.Format(Strings.ReasonUnknown, code), texts[i]);
            Assert.DoesNotContain(code, texts[i], StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Unknown_code_uses_generic_text()
    {
        var text = ReasonText.For("Failed", Unknown);

        Assert.Equal(string.Format(Strings.ReasonUnknown, Unknown), text);
        Assert.Contains(Unknown, text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_detail_follows_the_sentence()
    {
        var text = ReasonText.For("Failed", ImportReasons.WithDetail(ImportReasons.IoError, "the drive went away"));

        Assert.StartsWith(ReasonText.For("Failed", ImportReasons.IoError), text, StringComparison.Ordinal);
        Assert.Contains("the drive went away", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Failed")]
    [InlineData("Skipped")]
    [InlineData("HeldForReview")]
    [InlineData("Imported")]
    public void A_missing_reason_still_reads_as_a_sentence(string kind) =>
        Assert.False(string.IsNullOrWhiteSpace(ReasonText.For(kind, null)));

    [Fact]
    public void The_task_16_toasts_are_sentences_and_their_counts_are_grouped()
    {
        string[] toasts =
        [
            Curio.App.Resources.Strings.ToastTrashedOne, Curio.App.Resources.Strings.ToastTrashedMany, Curio.App.Resources.Strings.ToastLibraryBusy,
            Curio.App.Resources.Strings.ToastTrashFailedOne, Curio.App.Resources.Strings.ToastTrashFailedMany,
            Curio.App.Resources.Strings.ToastNotRestoredOne, Curio.App.Resources.Strings.ToastNotRestoredMany,
        ];
        Assert.All(toasts, t => Assert.EndsWith(".", t, StringComparison.Ordinal));
        Assert.All(new[]
        {
            Curio.App.Resources.Strings.ToastTrashedMany, Curio.App.Resources.Strings.ToastTrashFailedMany,
            Curio.App.Resources.Strings.ToastNotRestoredMany, Curio.App.Resources.Strings.ToastFilesSkipped,
        }, t => Assert.Contains("{0:N0}", t, StringComparison.Ordinal));
    }

    [Fact]
    public void A_previously_deleted_file_is_said_to_wait_in_review() =>
        Assert.Equal("You deleted this file before. It waits for your decision in Review.", Curio.App.Resources.Strings.ReasonPreviouslyDeleted);

    [Fact]
    public void A_detail_that_names_a_file_is_sanitized()
    {
        var text = ReasonText.For("Failed", ImportReasons.WithDetail(ImportReasons.IoError, "cannot read cat\u202Egnp.exe\r\n"));

        Assert.Contains("cannot read catgnp.exe", text);
        Assert.DoesNotContain('\u202E', text);
        Assert.DoesNotContain('\n', text);
    }
}
