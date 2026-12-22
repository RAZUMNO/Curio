using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Views;

namespace Curio.App.Tests;

public class ReviewSnapshotTests
{
    [AvaloniaFact]
    public async Task Review_near_match()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        var window = new Window { Width = 300, Height = 640, Content = new ImportReviewPanel { DataContext = vm } };
        window.Show();
        try
        {
            vm.Selection.Select(1);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? "").ToList();
            Assert.Contains("small.jpg", texts);
            var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToDictionary(b => b.Name ?? "", b => b);
            Assert.Equal(Strings.ReviewSkip, buttons["Skip"].Content);
            Assert.Equal(Strings.ReviewSkipTip, ToolTip.GetTip(buttons["Skip"]));
            Assert.False(buttons.ContainsKey("Discard"));
            Assert.All(buttons.Values, b => Assert.True(b.Bounds.Right <= 300, $"{b.Name} stays inside the pane"));

            var frame = Snapshots.Capture(window, "review-near-match");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Peek_window_closes_on_Esc_and_shows_both_pictures()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        Curio.App.ViewModels.ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        vm.Selection.Select(0);
        vm.PeekCommand.Execute(null);
        await peek!.Loaded;
        var window = new ReviewPeekWindow { DataContext = peek };
        var closed = false;
        window.Closed += (_, _) => closed = true;
        window.Show();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Assert.Equal(2, window.GetVisualDescendants().OfType<Image>().Count(i => i.Source is not null));
        Snapshots.Capture(window, "review-peek");
        Avalonia.Headless.HeadlessWindowExtensions.KeyPress(window, Avalonia.Input.Key.Escape, Avalonia.Input.RawInputModifiers.None,
            Avalonia.Input.PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(closed);
    }
}
