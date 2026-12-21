using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// The start page: the two ways in, the folder picker, and the sentence for each way an open can fail.
/// </summary>
public class StartPageViewModelTests
{
    private static UiContext Ui(FakeDialogService? dialogs = null, RecordingToastService? toasts = null) =>
        new(new ImmediateUiDispatcher(), dialogs ?? new FakeDialogService(), toasts ?? new RecordingToastService(),
            new InMemorySettingsStore());

    private static StartPageViewModel Page(UiContext ui, Func<HostOpenRequest, Task>? opened = null) =>
        new(ui, new DelegateOpener(opened ?? (_ => Task.CompletedTask)));

    private static string Text(OpenFailure failure) => StartPageViewModel.FailureText(failure, "detail");

    [Fact]
    public async Task Create_picks_a_folder_and_opens_it()
    {
        var dialogs = new FakeDialogService().PickFolder("/tmp/my-library");
        var opened = new List<HostOpenRequest>();
        var page = Page(Ui(dialogs), async r =>
        {
            opened.Add(r);
            await Task.CompletedTask;
        });

        await page.CreateCommand.ExecuteAsync(null);

        var pick = Assert.Single(opened);
        Assert.Equal("/tmp/my-library", pick.Root);
        Assert.True(pick.Create);
        Assert.Equal([Strings.StartPickNewFolder], dialogs.FolderTitles);
    }

    [Fact]
    public async Task Open_picks_a_folder_and_opens_it()
    {
        var dialogs = new FakeDialogService().PickFolder("/tmp/old-library");
        var opened = new List<HostOpenRequest>();
        var page = Page(Ui(dialogs), async r =>
        {
            opened.Add(r);
            await Task.CompletedTask;
        });

        await page.OpenCommand.ExecuteAsync(null);

        var pick = Assert.Single(opened);
        Assert.Equal("/tmp/old-library", pick.Root);
        Assert.False(pick.Create);
        Assert.Equal([Strings.StartPickLibraryFolder], dialogs.FolderTitles);
    }

    [Fact]
    public async Task A_cancelled_picker_does_nothing()
    {
        var opened = new List<HostOpenRequest>();
        var page = Page(Ui(new FakeDialogService()), async r =>
        {
            opened.Add(r);
            await Task.CompletedTask;
        });

        await page.CreateCommand.ExecuteAsync(null);
        await page.OpenCommand.ExecuteAsync(null);

        Assert.Empty(opened);
        Assert.Null(page.ErrorText);
    }

    [Theory]
    [InlineData(OpenFailure.Locked)]
    [InlineData(OpenFailure.TooNew)]
    [InlineData(OpenFailure.NotALibrary)]
    [InlineData(OpenFailure.AlreadyExists)]
    [InlineData(OpenFailure.Unreadable)]
    public void Shows_text_for_each_open_failure(OpenFailure failure)
    {
        var text = Text(failure);

        Assert.False(string.IsNullOrWhiteSpace(text));
        Assert.DoesNotContain("OpenFailure", text, StringComparison.Ordinal);
        switch (failure)
        {
            case OpenFailure.Locked:
                Assert.Contains("another window", text, StringComparison.OrdinalIgnoreCase);
                break;
            case OpenFailure.TooNew:
                Assert.Contains("newer", text, StringComparison.OrdinalIgnoreCase);
                break;
            case OpenFailure.NotALibrary:
                Assert.Contains("library", text, StringComparison.OrdinalIgnoreCase);
                break;
            case OpenFailure.AlreadyExists:
                Assert.Contains("already", text, StringComparison.OrdinalIgnoreCase);
                break;
            case OpenFailure.Unreadable:
                Assert.Contains("detail", text, StringComparison.Ordinal);   // the detail is part of the sentence
                break;
        }
    }

    [Fact]
    public void The_five_sentences_are_different()
    {
        var texts = new[] { OpenFailure.Locked, OpenFailure.TooNew, OpenFailure.NotALibrary, OpenFailure.AlreadyExists, OpenFailure.Unreadable }
            .Select(Text).ToArray();

        Assert.Equal(5, texts.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(OpenFailure.NotALibrary, true)]
    [InlineData(OpenFailure.Locked, false)]
    [InlineData(OpenFailure.TooNew, false)]
    [InlineData(OpenFailure.AlreadyExists, false)]
    [InlineData(OpenFailure.Unreadable, false)]
    public async Task Clears_the_remembered_path_only_for_not_a_library(OpenFailure failure, bool cleared)
    {
        var settings = new InMemorySettingsStore();
        settings.Save(new AppSettings { LastLibraryPath = "/tmp/library" });
        var page = Page(Ui(), _ => throw new LibraryOpenException(failure, "detail"));
        page.RememberedPath = settings;

        await Assert.ThrowsAsync<LibraryOpenException>(() => page.OpenAsync(new HostOpenRequest("/tmp/library", Create: false)));

        Assert.Equal(cleared ? null : "/tmp/library", settings.Load().LastLibraryPath);
        Assert.Equal(Text(failure), page.ErrorText);
    }

    [Fact]
    public async Task A_successful_open_clears_the_error()
    {
        var page = Page(Ui());
        page.ShowError(OpenFailure.Locked, "detail");
        Assert.NotNull(page.ErrorText);

        await page.OpenAsync(new HostOpenRequest("/tmp/library", Create: false));

        Assert.Null(page.ErrorText);
    }

    private sealed class DelegateOpener(Func<HostOpenRequest, Task> open) : ILibraryOpener
    {
        public Task OpenAsync(HostOpenRequest request) => open(request);
    }
}