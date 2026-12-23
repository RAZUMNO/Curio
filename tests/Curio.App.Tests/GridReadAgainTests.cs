using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>A reading in place behind the real grid: the new files come in with their pictures.</summary>
public class GridReadAgainTests
{
    private sealed class Grid : IAsyncDisposable
    {
        private readonly HostFixture _fixture = new();
        private LibraryHost _host = null!;

        public QueuedUiDispatcher Ui { get; } = new();   // the test says when the view-model's posts run
        public FakeSearchEngine Search { get; } = new();
        public FakeTileSource Tiles { get; } = new();
        public GridViewModel Vm { get; private set; } = null!;
        public ResultsGrid View { get; private set; } = null!;
        public Window Window { get; private set; } = null!;

        public static long[] Old { get; } = [.. Enumerable.Range(1, 200).Select(i => (long)i)];

        public static long[] With(int added) => [.. Enumerable.Range(1001, added).Select(i => (long)i), .. Old];

        public static async Task<Grid> ShowAsync()
        {
            var grid = new Grid();
            grid._host = await grid._fixture.OpenAsync(create: true);
            var ui = SearchTestSupport.Ui(grid.Ui, grid._fixture.Tmp.Path) with { Playback = new ManualPlaybackClock() };
            grid.Vm = new GridViewModel(grid._host, ui, grid.Search, grid.Tiles, new FakeLoopSource());
            grid.View = new ResultsGrid { DataContext = grid.Vm };
            grid.Window = new Window { Width = 800, Height = 600, Content = grid.View };
            grid.Window.Show();
            var run = grid.Vm.RunAsync(Everything);
            await grid.AnswerAsync(Old);
            await grid.PumpAsync(() => run.IsCompleted && grid.InView.Count > 0 && grid.InView.All(t => t.Thumbnail is not null), "the first result");
            return grid;
        }

        public IReadOnlyList<FileTile> InView
        {
            get
            {
                var scroll = View.GetVisualDescendants().OfType<ScrollViewer>().First();
                var area = new Rect(scroll.Bounds.Size);
                return [.. View.GetVisualDescendants().OfType<TileView>()
                    .Where(t => t.IsEffectivelyVisible && area.Intersects(new Rect(t.TranslatePoint(default, scroll)!.Value, t.Bounds.Size)))
                    .Select(t => (FileTile)t.DataContext!)];
            }
        }

        public async Task AnswerAsync(long[] ids)
        {
            var stream = await Search.NextAsync();
            stream.Send(ids);
            stream.Finish();
        }

        /// <summary>A reading in place whose thumbnails do not arrive, and whose limit the test ends.</summary>
        public async Task<(Task Run, ManualDelay Delay)> RefreshWithHeldPicturesAsync()
        {
            Tiles.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var delay = new ManualDelay();
            Vm.Delay = delay.Delay;
            var run = Vm.RefreshAsync();
            await AnswerAsync(With(300));
            await PumpAsync(() => Tiles.ThumbCalls.Any(c => c.Id > 1000), "the preparation");
            return (run, delay);
        }

        public async Task SettleAsync()
        {
            for (var i = 0; i < 40; i++)
            {
                Ui.RunAll();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        public async Task PumpAsync(Func<bool> condition, string what)
        {
            var start = Environment.TickCount64;
            while (true)
            {
                Ui.RunAll();
                Dispatcher.UIThread.RunJobs();
                if (condition()) return;
                Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        public async ValueTask DisposeAsync()
        {
            Tiles.Gate?.TrySetResult();
            await Vm.CloseAsync();
            Ui.RunAll();
            Window.Close();
            await _host.DisposeAsync();
            _fixture.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(3)]     // new and old tiles in view
    [InlineData(300)]   // only new ones
    public async Task Every_tile_in_view_has_its_picture_in_the_first_layout(int added)
    {
        var ids = Grid.With(added);
        await using var g = await Grid.ShowAsync();

        var run = g.Vm.RefreshAsync();
        await g.AnswerAsync(ids);
        // One post at a time, and none after the list was replaced: nothing has loaded for it yet.
        var start = Environment.TickCount64;
        while (g.Vm.Items.Count != ids.Length)
        {
            Assert.True(Environment.TickCount64 - start < 30_000, "the list was not replaced");
            g.Ui.RunOne();
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        g.Window.UpdateLayout();

        Assert.Contains(g.InView, t => t.Id == 1001);
        Assert.All(g.InView, t => Assert.NotNull(t.Thumbnail));
        await run;
    }

    [AvaloniaFact]
    public async Task A_picture_that_does_not_come_delays_the_new_list_only_to_the_limit()
    {
        await using var g = await Grid.ShowAsync();
        var (run, delay) = await g.RefreshWithHeldPicturesAsync();

        await g.SettleAsync();
        Assert.Equal(Grid.Old.Length, g.Vm.Items.Count);
        var call = Assert.Single(delay.Calls);   // the first result waited for nothing
        Assert.Equal(TimeSpan.FromMilliseconds(500), call.Span);

        delay.Fire();
        await g.PumpAsync(() => run.IsCompleted && g.Vm.Items.Count == Grid.Old.Length + 300, "the new list");

        g.Tiles.Gate!.SetResult();
        await g.PumpAsync(() => g.InView.All(t => t.Thumbnail is not null), "the pictures that were late");
    }

    [AvaloniaFact]
    public async Task A_new_search_during_the_preparation_takes_over_at_once()
    {
        await using var g = await Grid.ShowAsync();
        var (run, _) = await g.RefreshWithHeldPicturesAsync();

        var search = g.Vm.RunAsync(Everything);
        await g.AnswerAsync([7, 8]);
        await g.PumpAsync(() => run.IsCompleted && search.IsCompleted && g.Vm.Items.Count == 2, "the new search");   // the limit never fires

        Assert.Equal([7L, 8L], [g.Vm.Items.IdAt(0), g.Vm.Items.IdAt(1)]);
        Assert.Equal(2, g.Vm.Items.Count);
    }

    [AvaloniaFact]
    public async Task Closing_during_the_preparation_waits_for_what_reads_the_library()
    {
        await using var g = await Grid.ShowAsync();
        var (run, _) = await g.RefreshWithHeldPicturesAsync();

        var closing = g.Vm.CloseAsync();
        await g.PumpAsync(() => run.IsCompleted, "the reading to end");
        Assert.False(closing.IsCompleted, "a thumbnail is still being read");
        g.Tiles.Gate!.SetResult();
        await g.PumpAsync(() => closing.IsCompleted, "the close");
        var reads = g.Tiles.ThumbCalls.Count;
        await g.SettleAsync();

        await closing;
        Assert.Equal(reads, g.Tiles.ThumbCalls.Count);
        Assert.Equal(Grid.Old.Length, g.Vm.Items.Count);
    }

    [AvaloniaFact]
    public async Task A_grid_the_user_touched_during_the_preparation_is_left_alone()
    {
        await using var g = await Grid.ShowAsync();
        g.Tiles.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var delay = new ManualDelay();
        g.Vm.Delay = delay.Delay;
        g.Vm.RefreshIfUndisturbed();
        await g.AnswerAsync(Grid.With(300));
        await g.PumpAsync(() => g.Tiles.ThumbCalls.Any(c => c.Id > 1000), "the preparation");

        g.Vm.Selection.Select(0);
        delay.Fire();
        await g.SettleAsync();

        Assert.Equal(Grid.Old.Length, g.Vm.Items.Count);
        Assert.Equal(1, g.Vm.Selection.Count);

        g.Tiles.Gate.SetResult();
        g.Vm.Selection.Clear();
        await g.PumpAsync(() => g.Search.Opened == 3, "the skipped reading to start");
        await g.AnswerAsync(Grid.With(300));
        await g.PumpAsync(() => g.Vm.Items.Count == Grid.Old.Length + 300, "the skipped reading");
    }

    // A reading in place that was skipped, and the list as it was.
    private static async Task<Grid> SkippedAsync()
    {
        var g = await Grid.ShowAsync();
        g.Vm.Selection.Select(0);
        g.Vm.RefreshIfUndisturbed();
        return g;
    }

    [AvaloniaFact]
    public async Task A_skipped_reading_runs_once_when_nothing_is_selected()
    {
        await using var g = await SkippedAsync();
        await g.SettleAsync();
        Assert.Equal(1, g.Search.Opened);

        g.Vm.Selection.Clear();
        Assert.Equal(1, g.Search.Opened);   // not inside the selection's event
        await g.PumpAsync(() => g.Search.Opened == 2, "the skipped reading to start");
        await g.AnswerAsync(Grid.With(3));
        await g.PumpAsync(() => g.Vm.Items.Count == Grid.Old.Length + 3, "the reading");

        g.Vm.Selection.Select(0);
        g.Vm.Selection.Clear();
        await g.SettleAsync();
        Assert.Equal(2, g.Search.Opened);
    }

    [AvaloniaFact]
    public async Task A_selection_cleared_and_set_again_in_one_step_reads_nothing()
    {
        await using var g = await SkippedAsync();

        g.Vm.Selection.Clear();
        g.Vm.Selection.Select(1);
        await g.SettleAsync();

        Assert.Equal(1, g.Search.Opened);
    }

    [AvaloniaFact]
    public async Task Another_search_forgets_a_skipped_reading()
    {
        await using var g = await SkippedAsync();

        var search = g.Vm.RunAsync(Everything);
        await g.AnswerAsync([7, 8]);
        await g.PumpAsync(() => search.IsCompleted && g.Vm.Items.Count == 2, "the new search");
        await g.SettleAsync();

        Assert.Equal(2, g.Search.Opened);
    }

    [AvaloniaFact]
    public async Task Closing_forgets_a_skipped_reading()
    {
        await using var g = await SkippedAsync();

        g.Vm.Selection.Clear();
        await g.Vm.CloseAsync();
        await g.SettleAsync();

        Assert.Equal(1, g.Search.Opened);
    }
}
