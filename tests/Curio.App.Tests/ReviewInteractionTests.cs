using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Thumbs;
using Curio.Data.Import;

namespace Curio.App.Tests;

/// <summary>The Review tab under the keyboard, tab switches, actions in hand and closing (T18-9).</summary>
public class ReviewInteractionTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaFact]
    public async Task Enter_on_an_item_of_the_list_compares_it_and_the_selection_survives_a_tab_switch()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        vm.RenderStaged = (_, _, _, _) => Task.FromResult<EncodedThumb?>(null);
        vm.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(null);
        var panel = new ImportReviewPanel { DataContext = vm };
        var tabs = new TabControl
        {
            ItemsSource = new[] { new TabItem { Header = "Review", Content = panel }, new TabItem { Header = "Other", Content = new TextBlock() } },
        };
        var window = new Window { Width = 320, Height = 640, Content = tabs };
        window.Show();
        var peeks = new List<ReviewPeekViewModel>();
        vm.PeekRequested += peeks.Add;
        try
        {
            Dispatcher.UIThread.RunJobs();
            vm.Selection.Select(1);
            Dispatcher.UIThread.RunJobs();
            tabs.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            tabs.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.Equal([1], vm.Selection.SelectedIndexes);

            var list = panel.FindControl<ListBox>("ReviewList")!;
            Assert.True(list.ContainerFromIndex(1)!.Focus());
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            var peek = Assert.Single(peeks);
            Assert.Equal(vm.Items[1].Name, peek.Name);
            peek.Close();
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task A_new_reading_and_a_filter_change_during_an_action_leave_the_list_right()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        vm.Acting = _ =>
        {
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        vm.Selection.Select(0);   // gone.png
        var action = vm.SkipCommand.ExecuteAsync(null);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), Ct));

        await vm.RefreshAsync();
        vm.KindFilter = ImportReasons.NearMatch;
        release.Set();
        await action;

        Assert.Equal("small.jpg", Assert.Single(vm.Items).Name);
        vm.KindFilter = null;
        Assert.Equal("small.jpg", Assert.Single(vm.Items).Name);
        Assert.Equal(1, vm.Count);
    }

    [AvaloniaFact]
    public async Task A_library_that_gets_busy_mid_run_keeps_the_rest()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        IDisposable? move = null;
        var acted = 0;
        vm.Acting = _ =>
        {
            if (++acted == 2) move = f.Host.Session.Maintenance.EnterExclusiveAsync(Ct).GetAwaiter().GetResult();
        };
        vm.Selection.Select(0);
        vm.Selection.Select(1);

        await vm.SkipCommand.ExecuteAsync(null);
        move!.Dispose();

        Assert.Single(vm.Items);
        Assert.Equal(1, f.StagedFiles);
        Assert.Equal(Strings.ToastLibraryBusy, Assert.Single(f.Toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task The_batchs_in_Trash_holds_leave_out_an_older_one()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var older = await f.InTrashAsync("older.png", 61);
        var id = await f.InTrashAsync("new.png", 31);
        var vm = await f.PanelAsync();
        var report = ImportReport.Build(
        [
            (f.Src("new.png"), new ImportJobResult("HeldForReview", ImportReasons.InTrash, id, "None")),
        ]);

        var held = vm.HeldInTrash(report);

        Assert.NotEqual(older, id);
        Assert.Equal([vm.Items.Single(i => i.Name == "new.png").Id], held);
    }

    [AvaloniaFact]
    public async Task Closing_cancels_a_peek_that_is_still_rendering()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        vm.RenderStaged = async (_, _, _, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        vm.MatchThumb = async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        };
        ReviewPeekViewModel? peek = null;
        var closed = 0;
        vm.PeekRequested += p =>
        {
            peek = p;
            p.Closed += () => closed++;
        };
        vm.Selection.Select(0);
        vm.PeekCommand.Execute(null);

        await vm.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(peek!.Loaded.IsCompleted);
        Assert.Equal(1, closed);
    }

    [AvaloniaFact]
    public async Task The_prompt_takes_the_screen_from_the_report_and_gives_it_back()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var path = f.Write("binned.png", 31);
        await f.Host.Trash.TrashAsync((await f.ImportAsync(path)).FileId!.Value);
        using var toasts = new ToastService(AvaloniaUiDispatcher.Instance, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        var page = new LibraryPageViewModel(f.Host, f.Ui with { Toasts = toasts });
        try
        {
            var batch = await f.Host.Jobs.NextBatchIdAsync();
            await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload(path)], batchId: batch);
            var prompt = F(Strings.ReviewToastInTrash, "binned.png");

            await JobsFixture.WaitAsync(() => toasts.Current?.Text == prompt, "the prompt on screen");
            var offer = toasts.Current!;
            await toasts.RunAsync(offer, offer.Actions.Single(a => a.Label == Strings.ReviewDiscardShort));

            await JobsFixture.WaitAsync(() => toasts.Current is { IsReport: true }, "the report");
            await JobsFixture.WaitAsync(() => page.Review!.Count == 0, "the discarded item to leave");
        }
        finally
        {
            await page.Jobs!.CloseAsync();
            await page.CloseSearchAsync();
            await page.Inspector!.CloseAsync();
            await page.Review!.CloseAsync();
        }
    }
}
