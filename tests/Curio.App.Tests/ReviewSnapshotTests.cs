using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Themes;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Import;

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

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-review-full-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-review-full-light")]
    [InlineData(ThemeMode.Light, 900, 560, "mda-review-full-900-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-review-full-900-dark")]
    public Task Full_panel(ThemeMode mode, int width, int height, string name) =>
        PanelSnapshots.TakeAsync(RightPaneTab.Review, mode, width, height, name, FillAsync);

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-review-empty-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-review-empty-light")]
    public Task Empty_panel(ThemeMode mode, int width, int height, string name) =>
        PanelSnapshots.TakeAsync(RightPaneTab.Review, mode, width, height, name, _ => Task.CompletedTask);

    internal static async Task FillAsync(FolderFixture f)
    {
        var ct = TestContext.Current.CancellationToken;
        async Task<ImportOutcome> ImportAsync(string path) =>
            await f.Host.Pipeline.ImportAsync(new ImportRequest(path, Path.GetFileName(path), false), ct);
        var binned = PanelSnapshots.Picture(f, "lighthouse.png", 31);
        var first = await ImportAsync(binned);
        await f.Host.Trash.TrashAsync(first.FileId!.Value);
        await ImportAsync(binned);
        await ImportAsync(PanelSnapshots.Picture(f, "mountains_original.png", 11));
        await ImportAsync(PanelSnapshots.Picture(f, PanelSnapshots.LongName(".jpg"), 11, 0.5));
        var review = f.Page.Review!;
        await review.RefreshAsync();
        await f.UntilAsync(() => review.Items.Count >= 2, "the held files");
        review.Selection.Select(0);
        await f.UntilAsync(() => review.Items[0].Comparison?.Peek is { NewBitmap: not null, MatchBitmap: not null }, "the pictures");
    }
}
