using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Jobs;

namespace Curio.App.Tests;

public class InTrashPromptTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    [AvaloniaFact]
    public async Task One_item_shows_toast_with_three_actions()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var file = await f.InTrashAsync();
        var vm = await f.PanelAsync();

        await InTrashPrompt.ShowAsync(vm, [vm.Items[0].Id], f.Ui);

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(F(Strings.ReviewToastInTrash, "binned.png"), toast.Text);
        Assert.Equal([Strings.ReviewRestore, Strings.ReviewDiscardShort, Strings.ReviewLater], toast.Actions.Select(a => a.Label));
        await toast.Actions[0].Run();
        Assert.Empty(vm.Items);
        Assert.Equal([], f.Rows($"SELECT status FROM files WHERE id={file} AND status='trashed'"));
    }

    [AvaloniaFact]
    public async Task Several_items_open_filtered_tab()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.InTrashAsync("a.png", 31);
        await f.InTrashAsync("b.png", 32);
        var vm = await f.PanelAsync();
        var opened = 0;
        vm.OpenRequested += () => opened++;

        await InTrashPrompt.ShowAsync(vm, [.. vm.Items.Where(i => i.Kind == ImportReasons.InTrash).Select(i => i.Id)], f.Ui);

        Assert.Equal(1, opened);
        Assert.Equal(ImportReasons.InTrash, vm.KindFilter);
        Assert.Equal(["b.png", "a.png"], vm.Items.Select(i => i.Name));
        Assert.Equal(2, vm.Selection.Count);
        Assert.Empty(f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Later_keeps_item()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        await InTrashPrompt.ShowAsync(vm, [vm.Items[0].Id], f.Ui);

        await f.Toasts.Shown[0].Actions[2].Run();

        Assert.Single(vm.Items);
        Assert.Equal(1, f.StagedFiles);
    }

    [AvaloniaFact]
    public async Task The_offer_is_withdrawn_once_the_item_was_handled_elsewhere()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        await InTrashPrompt.ShowAsync(vm, [vm.Items[0].Id], f.Ui);
        vm.Selection.Select(0);

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.False(f.Toasts.IsPending(f.Toasts.Shown[0]));
    }

    [AvaloniaFact]
    public async Task A_finished_batch_with_one_trashed_match_prompts_and_shows_the_count_on_the_tab()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var path = f.Write("binned.png", 31);
        var first = await f.ImportAsync(path);
        await f.Host.Trash.TrashAsync(first.FileId!.Value);
        var page = new LibraryPageViewModel(f.Host, f.Ui);
        try
        {
            var batch = await f.Host.Jobs.NextBatchIdAsync();
            await f.Host.Scheduler.EnqueueManyAsync(Curio.Data.Import.ImportPipeline.JobType, [JobsFixture.Payload(path)], batchId: batch);

            await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 2, "the report and the prompt");

            Assert.Contains(f.Toasts.Shown, t => t.Text == F(Strings.ReviewToastInTrash, "binned.png"));
            Assert.Contains(f.Toasts.Shown, t => t.IsReport);
            await JobsFixture.WaitAsync(() => page.ReviewHeader == F(Strings.RightPaneReviewCount, 1), "the tab header");
        }
        finally
        {
            await ClosePageAsync(page);
        }
    }

    private static async Task ClosePageAsync(LibraryPageViewModel page)
    {
        await page.Jobs!.CloseAsync();
        await page.CloseSearchAsync();
        await page.Inspector!.CloseAsync();
        await page.Review!.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_finished_batch_with_several_trashed_matches_opens_the_tab_with_them_selected()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var paths = new[] { f.Write("a.png", 31), f.Write("b.png", 32) };
        foreach (var path in paths) await f.Host.Trash.TrashAsync((await f.ImportAsync(path)).FileId!.Value);
        var page = new LibraryPageViewModel(f.Host, f.Ui);
        try
        {
            var batch = await f.Host.Jobs.NextBatchIdAsync();
            await f.Host.Scheduler.EnqueueManyAsync(Curio.Data.Import.ImportPipeline.JobType,
                [.. paths.Select(JobsFixture.Payload)], batchId: batch);

            await JobsFixture.WaitAsync(() => page.RightPane.SelectedTab == RightPaneTab.Review && page.Review!.Selection.Count == 2,
                "the tab with both selected");

            Assert.Equal(ImportReasons.InTrash, page.Review!.KindFilter);
            await page.Review.RefreshAsync();
            Assert.Equal(2, page.Review.Selection.Count);   // a later reading keeps what the user sees selected
            Assert.DoesNotContain(f.Toasts.Shown, t => t.Text.Contains("a.png", StringComparison.Ordinal));
        }
        finally
        {
            await ClosePageAsync(page);
        }
    }

    [AvaloniaFact]
    public async Task Looking_at_the_tab_reads_the_list_again()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var page = new LibraryPageViewModel(f.Host, f.Ui);
        try
        {
            await page.Review!.RefreshAsync();
            await f.NearMatchAsync();   // held while no batch of the Jobs panel finished
            Assert.Equal(Strings.RightPaneReview, page.ReviewHeader);

            page.RightPane.SelectedTab = RightPaneTab.Review;

            await JobsFixture.WaitAsync(() => page.ReviewHeader == F(Strings.RightPaneReviewCount, 1), "the tab header");
        }
        finally
        {
            await ClosePageAsync(page);
        }
    }

    [AvaloniaFact]
    public async Task Closing_the_library_waits_for_the_review_action_in_hand()
    {
        await using var f = await ReviewFixture.CreateAsync();   // only to make the pictures
        using var library = new HostFixture();
        using var tmp = new Curio.Data.Tests.TempDir();
        var platform = library.Platform();
        using var shell = new ShellViewModel(Curio.App.Services.AvaloniaUiDispatcher.Instance, new FakeDialogService(),
            new Curio.App.Services.AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), platform);
        shell.OpenForTests = (r, p, ct) => Curio.App.Services.LibraryHost.OpenAsync(r, platform, p, ct, library.Options());
        await shell.OpenLibraryAsync(new Curio.App.Services.HostOpenRequest(library.Root, true));
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        var path = f.Write("binned.png", 31);
        var request = new ImportRequest(path, "binned.png", false);
        var first = await page.Host!.Pipeline.ImportAsync(request, TestContext.Current.CancellationToken);
        await page.Host.Trash.TrashAsync(first.FileId!.Value);
        await page.Host.Pipeline.ImportAsync(request, TestContext.Current.CancellationToken);
        var review = page.Review!;
        await review.RefreshAsync();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        review.Acting = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        review.Selection.Select(0);
        var action = review.DiscardCommand.ExecuteAsync(null);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        var closing = shell.CloseLibraryAsync();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted, "the library closed under a running review action");
        release.Set();
        await closing;
        await action;

        Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        Assert.Equal(["0"], library.Rows("SELECT count(*) FROM import_review"));
    }
}
