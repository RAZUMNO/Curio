using System.Globalization;
using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class StartPageViewModelTests
{
    private static (StartPageViewModel Page, FakeDialogService Dialogs, List<HostOpenRequest> Opens) Make()
    {
        var dialogs = new FakeDialogService();
        var opens = new List<HostOpenRequest>();
        var page = new StartPageViewModel(dialogs, request =>
        {
            opens.Add(request);
            return Task.CompletedTask;
        });
        return (page, dialogs, opens);
    }

    [AvaloniaFact]
    public async Task Create_picks_folder_and_opens()
    {
        var (page, dialogs, opens) = Make();
        var folder = Path.Combine(Path.GetTempPath(), "curio-create");
        dialogs.FolderAnswers.Enqueue(folder);

        await page.CreateCommand.ExecuteAsync(null);

        Assert.Equal([new HostOpenRequest(folder, true)], opens);
        Assert.Equal([Strings.StartCreateTitle], dialogs.FolderTitles);
        Assert.False(page.HasError);
    }

    [AvaloniaFact]
    public async Task Open_picks_folder_and_opens()
    {
        var (page, dialogs, opens) = Make();
        var folder = Path.Combine(Path.GetTempPath(), "curio-open");
        dialogs.FolderAnswers.Enqueue(folder);

        await page.OpenCommand.ExecuteAsync(null);

        Assert.Equal([new HostOpenRequest(folder, false)], opens);
        Assert.Equal([Strings.StartOpenTitle], dialogs.FolderTitles);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_folder_picker_that_fails_says_so(bool create)
    {
        var (page, dialogs, opens) = Make();
        dialogs.PickError = new InvalidOperationException("no portal");

        await (create ? page.CreateCommand : page.OpenCommand).ExecuteAsync(null);

        Assert.Empty(opens);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.StartErrorPick, "no portal"), page.ErrorText);
    }

    [AvaloniaFact]
    public void The_restore_confirmation_says_which_backup() =>
        Assert.StartsWith("The newest backup that can be read replaces the damaged database.", Strings.ConfirmRestoreMessage, StringComparison.Ordinal);

    [AvaloniaFact]
    public async Task Cancelled_picker_does_nothing()
    {
        var (page, dialogs, opens) = Make();
        dialogs.FolderAnswers.Enqueue(null);

        await page.CreateCommand.ExecuteAsync(null);
        await page.OpenCommand.ExecuteAsync(null);

        Assert.Empty(opens);
        Assert.Equal(2, dialogs.FolderTitles.Count);
    }

    [AvaloniaTheory]
    [InlineData(OpenFailure.Locked)]
    [InlineData(OpenFailure.TooNew)]
    [InlineData(OpenFailure.TooOld)]
    [InlineData(OpenFailure.NotALibrary)]
    [InlineData(OpenFailure.AlreadyExists)]
    [InlineData(OpenFailure.Unreadable)]
    public void Shows_text_for_each_open_failure(OpenFailure failure)
    {
        var (page, _, _) = Make();

        page.ShowFailure(failure, "the database is locked");

        Assert.True(page.HasError);
        Assert.False(string.IsNullOrWhiteSpace(page.ErrorText));
        if (failure == OpenFailure.Unreadable) Assert.Contains("the database is locked", page.ErrorText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task The_start_page_says_that_an_early_library_is_too_old()
    {
        using var tmp = new TempDir();
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("PRAGMA user_version = 6");
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options());

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));

        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal("This library was made by an early test version of Curio and can't be opened any more.", page.ErrorText);
        Assert.False(page.CanRestore);   // not damage: no backup is offered
    }

    [AvaloniaFact]
    public void Every_open_failure_has_its_own_sentence()
    {
        var sentences = Enum.GetValues<OpenFailure>().Select(f => StartPageViewModel.Text(f, "detail")).ToList();

        Assert.Equal(sentences.Count, sentences.Distinct(StringComparer.Ordinal).Count());
        Assert.All(sentences, s => Assert.False(string.IsNullOrWhiteSpace(s)));
    }

    [AvaloniaTheory]
    [InlineData(OpenFailure.Locked, false)]
    [InlineData(OpenFailure.TooNew, false)]
    [InlineData(OpenFailure.TooOld, false)]
    [InlineData(OpenFailure.NotALibrary, true)]
    [InlineData(OpenFailure.AlreadyExists, false)]
    [InlineData(OpenFailure.Unreadable, false)]
    public async Task Clears_remembered_path_only_for_not_a_library(OpenFailure failure, bool cleared)
    {
        using var tmp = new TempDir();
        using var f = new HostFixture();
        var store = new AppSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        store.Save(new AppSettings { LastLibraryPath = f.Root });
        var shell = UiTestHarness.Shell(store, f.Platform());
        shell.OpenForTests = (_, _, _) => Task.FromException<LibraryHost>(new LibraryOpenException(failure, "detail"));

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal(cleared ? null : f.Root, store.Load().LastLibraryPath);
    }
}
