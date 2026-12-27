using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

/// <summary>What Jobs, Review and Check share: the heading, the way back, the empty state; and what each one offers.</summary>
public class PanelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static Window Show(Control panel)
    {
        var window = new Window { Width = 316, Height = 640, Content = panel };
        window.Show();
        Settle(window);
        return window;
    }

    internal static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    internal static async Task PumpAsync(Window window, Func<bool> condition, string what = "condition")
    {
        for (var i = 0; i < 1500; i++)
        {
            Settle(window);
            if (condition()) return;
            await Task.Delay(10, Ct);
        }

        Assert.Fail("timed out waiting for " + what);
    }

    internal static List<Button> Buttons(Visual within) =>
        [.. within.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)];

    internal static List<string> Texts(Visual within) => [.. within.GetVisualDescendants().OfType<TextBlock>()
        .Where(t => t.IsEffectivelyVisible && !string.IsNullOrEmpty(t.Text)).Select(t => t.Text!)];

    private static Button Named(Visual within, string name) =>
        within.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

    private static void AssertHeading(Window window, string title)
    {
        var back = Named(window, "PART_Back");
        Assert.True(back.IsEffectivelyVisible);
        Assert.Equal(Strings.InfoBack, AutomationProperties.GetName(back));
        Assert.Equal(Strings.InfoBack, ToolTip.GetTip(back));
        var heading = window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "PART_Title");
        Assert.Equal(title, heading.Text);
        var header = window.GetVisualDescendants().OfType<PanelHeader>().Single();
        Assert.Equal(46, header.Bounds.Height);
        Assert.Equal(16, back.GetVisualDescendants().OfType<ThemeIcon>().Single().TranslatePoint(default, window)!.Value.X);
    }

    private static void AssertEmpty(Window window, string icon, string text)
    {
        var note = window.GetVisualDescendants().OfType<EmptyNote>().Single();
        Assert.True(note.IsEffectivelyVisible);
        Assert.Equal(icon, note.IconKey);
        Assert.Contains(text, Texts(note));
    }

    [AvaloniaFact]
    public async Task Jobs_has_a_heading_and_an_empty_state()
    {
        await using var f = await JobsFixture.CreateAsync();
        var window = Show(new JobsPanel { DataContext = f.Panel(AvaloniaUiDispatcher.Instance) });

        AssertHeading(window, Strings.RightPaneJobs);
        AssertEmpty(window, "JobsGeometry", Strings.JobsEmpty);
        Assert.False(Named(window, "ClearFinishedButton").IsEffectivelyVisible);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Every_command_of_the_Jobs_panel_is_on_screen()
    {
        await using var f = await JobsFixture.CreateAsync();
        var vm = f.Panel(AvaloniaUiDispatcher.Instance);
        var finished = await f.EnqueueAsync("a.png", "bad.png", "near.png");
        var running = await f.EnqueueAsync("c.png", "hold.png");
        var window = Show(new JobsPanel { DataContext = vm });
        await PumpAsync(window, () => vm.Batches.Count == 2 && vm.HasFinished && vm.Batches.Any(b => b.Done == 1 && !b.Finished), "the batches");
        var done = vm.Batches.Single(b => b.BatchId == finished);
        done.IsExpanded = true;
        await PumpAsync(window, () => Texts(window).Contains("near.png"), "the report");

        var buttons = Buttons(window);
        var commands = buttons.Select(b => b.Command).ToList();
        Assert.Contains(vm.ClearFinishedCommand, commands);
        Assert.Contains(vm.Batches.Single(b => b.BatchId == running).CancelCommand, commands);
        Assert.Contains(done.DismissCommand, commands);
        Assert.Contains(done.Problems.Single(p => p.CanReview).Review, commands);
        Assert.Contains("50%", Texts(window).Select(t => t.Replace(" ", "").Replace("\u00a0", "")));
        Assert.All(buttons.Where(b => b.Command == done.DismissCommand), b => Assert.Contains("quiet", b.Classes));
        window.Close();
    }

    [AvaloniaFact]
    public async Task Running_work_stands_above_what_finished_later()
    {
        await using var f = await JobsFixture.CreateAsync();
        var vm = f.Panel(AvaloniaUiDispatcher.Instance);
        var running = await f.EnqueueAsync("hold.png");
        var finished = await f.EnqueueAsync("a.png");
        var window = Show(new JobsPanel { DataContext = vm });
        await PumpAsync(window, () => vm.Batches.Count == 2 && vm.HasFinished, "the batches");

        Assert.Equal([running, finished], vm.Batches.Select(b => b.BatchId));
        window.Close();
    }

    [AvaloniaFact]
    public async Task A_long_report_scrolls_with_the_panel_and_stays_virtualized()
    {
        await using var f = await JobsFixture.CreateAsync();
        var vm = f.Panel(AvaloniaUiDispatcher.Instance);
        var window = Show(new JobsPanel { DataContext = vm });
        var batch = new BatchViewModel(1, _ => Task.CompletedTask, _ => Task.CompletedTask)
        {
            Problems = [.. Enumerable.Range(0, 2000).Select(i => new ReportProblemRow($"file{i}.png", "Skipped", false))],
            Finished = true,
            IsExpanded = true,
        };
        vm.Batches.Add(batch);
        Settle(window);
        Settle(window);

        var rows = window.GetVisualDescendants().OfType<ListBoxItem>().Count();
        Assert.InRange(rows, 1, 100);
        var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First();
        Assert.True(scroll.Extent.Height > 2000 * 30, $"one scroll for all of it: {scroll.Extent.Height}");
        scroll.Offset = new Vector(0, scroll.Extent.Height);
        Settle(window);
        Settle(window);
        Assert.Contains("file1999.png", Texts(window));
        Assert.InRange(window.GetVisualDescendants().OfType<ListBoxItem>().Count(), 1, 100);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Review_has_a_heading_and_an_empty_state()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var window = Show(new ImportReviewPanel { DataContext = await f.PanelAsync() });

        AssertHeading(window, Strings.RightPaneReview);
        AssertEmpty(window, "ReviewGeometry", Strings.ReviewEmpty);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Every_command_of_the_Review_panel_is_on_screen()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        var window = Show(new ImportReviewPanel { DataContext = vm });
        Assert.Contains(window.GetVisualDescendants().OfType<ComboBox>(), c => c.Name == "KindFilter" && c.IsEffectivelyVisible);

        vm.Selection.Select(0);
        vm.Selection.Select(1);
        Settle(window);

        var commands = Buttons(window).Select(b => b.Command).ToList();
        foreach (var command in new System.Windows.Input.ICommand[]
                 { vm.PeekCommand, vm.ImportAnywayCommand, vm.SkipCommand, vm.RestoreCommand, vm.DiscardCommand, vm.LaterCommand })
            Assert.Contains(command, commands);
        // What deletes says so and looks it; nothing that deletes is the loud first choice.
        foreach (var name in (string[])["Skip", "Discard"])
        {
            Assert.Contains("danger", Named(window, name).Classes);
            Assert.False(Named(window, name).IsDefault);
        }

        Assert.Contains("main", Named(window, "Restore").Classes);
        Assert.DoesNotContain("main", Named(window, "ImportAnyway").Classes);
        window.Close();
    }

    [AvaloniaFact]
    public async Task One_selected_item_shows_both_pictures_with_their_facts()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        var window = Show(new ImportReviewPanel { DataContext = vm });
        vm.Selection.Select(0);
        List<Image> Pictures() => [.. window.GetVisualDescendants().OfType<Image>().Where(i => i.IsEffectivelyVisible && i.Source is not null)];
        await PumpAsync(window, () => Pictures().Count == 2, "both pictures");

        var texts = Texts(window);
        Assert.Contains(Strings.ReviewPeekNew, texts);
        Assert.Contains(Strings.ReviewPeekMatch, texts);
        Assert.Contains("orig11.png", texts);
        TextBlock Line(string text) => window.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == text);
        var mine = Line("200 × 150");
        var theirs = Line("400 × 300");
        Assert.Equal(mine.TranslatePoint(default, window)!.Value.Y, theirs.TranslatePoint(default, window)!.Value.Y);
        Assert.Equal(Avalonia.Media.FontWeight.SemiBold, mine.FontWeight);

        vm.Selection.Clear();
        Settle(window);
        Assert.Empty(Pictures());
        window.Close();
    }

    [AvaloniaFact]
    public async Task The_comparison_of_an_item_at_the_bottom_is_brought_into_view()
    {
        await using var f = await ReviewFixture.CreateAsync();
        for (var i = 0; i < 8; i++) await f.PreviouslyDeletedAsync($"gone{i}.png", 21 + i);
        var vm = await f.PanelAsync();
        var window = Show(new ImportReviewPanel { DataContext = vm });
        var list = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "ReviewList");
        var last = list.GetVisualDescendants().OfType<ListBoxItem>().Count() - 2;

        vm.Selection.Select(last);
        await PumpAsync(window, () => list.ContainerFromIndex(last)?.Bounds.Height > 200, "the comparison");
        Settle(window);

        var row = list.ContainerFromIndex(last)!;
        var top = row.TranslatePoint(default, list)!.Value.Y;
        Assert.InRange(top, 0, list.Bounds.Height - row.Bounds.Height);
        window.Close();
    }

    [AvaloniaFact]
    public async Task An_action_on_the_compared_item_waits_for_its_picture_to_let_go()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        var gate = new TaskCompletionSource<Curio.Core.Thumbs.EncodedThumb?>();
        var reading = false;
        vm.RenderStaged = (_, _, _, _) =>
        {
            Volatile.Write(ref reading, true);
            return gate.Task;
        };
        var acted = false;
        vm.Acting = _ => acted = true;
        var window = Show(new ImportReviewPanel { DataContext = vm });
        vm.Selection.Select(0);
        // A reading that has not begun is cancelled, and then the action has nothing to wait for.
        await PumpAsync(window, () => Volatile.Read(ref reading), "the picture being read");

        var skip = vm.SkipCommand.ExecuteAsync(null);
        await Task.Delay(300, Ct);
        Assert.False(acted);
        gate.SetResult(null);
        await PumpAsync(window, () => skip.IsCompleted, "the skip");

        Assert.True(acted);
        Assert.Empty(vm.Items);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Check_has_a_heading_and_an_empty_state()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync(f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance });
        var window = Show(new LibraryCheckPanel { DataContext = vm });

        AssertHeading(window, Strings.RightPaneCheck);
        AssertEmpty(window, "CheckGeometry", Strings.CheckNothingFound);
        window.Close();
    }

    [AvaloniaFact]
    public async Task Every_command_of_the_Check_panel_is_on_screen()
    {
        await using var f = await CheckFixture.CreateAsync();
        File.Delete(await f.ImportAsync("holiday-beach.png", 11));
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), Ct);
        var vm = await f.PanelAsync(f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance });
        var running = new TaskCompletionSource();
        vm.Verify = (_, _) => running.Task;
        var window = Show(new LibraryCheckPanel { DataContext = vm });
        await PumpAsync(window, () => vm.Count == 1, "the finding");

        Assert.Same(vm.CheckCommand, Named(window, "CheckLibrary").Command);
        Assert.Contains(Buttons(window), b => b.Command == vm.ShowInFolderCommand);
        var forget = Named(window, "ForgetOldFolderButton");
        Assert.Same(vm.ForgetOldFolderCommand, forget.Command);
        Assert.Equal(vm.CanForgetOldFolder, forget.IsVisible);
        var confirm = Named(window, "ConfirmFolderButton");
        Assert.Same(vm.ConfirmFolderCommand, confirm.Command);
        Assert.Equal(vm.CanConfirmFolder, confirm.IsVisible);

        var check = vm.CheckCommand.ExecuteAsync(null);
        await PumpAsync(window, () => vm.IsChecking, "the check");
        Assert.Contains(Buttons(window), b => b.Command == vm.CancelCommand);
        running.SetResult();
        await PumpAsync(window, () => check.IsCompleted, "its end");
        window.Close();
    }

    [AvaloniaTheory]
    [InlineData(1200, RightPaneTab.Jobs)]
    [InlineData(900, RightPaneTab.Check)]
    public async Task The_back_button_goes_to_the_file_information(int width, RightPaneTab tab)
    {
        await using var f = await FolderFixture.OpenAsync(2, width: width, height: 640);
        f.Page.RightPane.Open(tab);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        var back = Named(f.Named<ContentControl>($"{tab}Slot"), "PART_Back");
        var at = back.TranslatePoint(new Point(back.Bounds.Width / 2, back.Bounds.Height / 2), f.Window)!.Value;

        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();

        Assert.True(f.Page.RightPane.IsInfo);
        // A narrow window keeps the right side open: the button said where it goes.
        Assert.True(f.Named<Control>("InfoArea").IsEffectivelyVisible);
    }
}
