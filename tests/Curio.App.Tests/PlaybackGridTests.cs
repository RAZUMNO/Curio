using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Queries;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Import;

namespace Curio.App.Tests;

/// <summary>The preview player behind the real grid: what is in the viewport plays.</summary>
public class PlaybackGridTests
{
    private sealed class Grid : IAsyncDisposable
    {
        private HostFixture _fixture = null!;

        public LibraryHost Host { get; private set; } = null!;
        public GridViewModel Vm { get; private set; } = null!;
        public ResultsGrid View { get; private set; } = null!;
        public Window Window { get; private set; } = null!;
        public UiContext Ui { get; private set; } = null!;
        public FakeTileSource Tiles { get; } = new() { Info = id => Gif(id) };
        public FakeLoopSource Loops { get; } = new();
        public ManualPlaybackClock Clock { get; } = new();

        private static TileInfo Gif(long id) => new(id, "image/gif", "gif", 64, 48, null, 2, DecodeState.Ok, "inbox");

        public static async Task<Grid> ShowAsync(int count = 500, Action<Grid>? before = null)
        {
            var grid = new Grid { _fixture = new HostFixture() };
            var frames = global::Curio.App.Tests.Loops.Webp(64, 48, 100, 100);
            grid.Loops.Loop = _ => frames;
            before?.Invoke(grid);
            grid.Host = await grid._fixture.OpenAsync(create: true);
            grid.Ui = SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, grid._fixture.Tmp.Path) with { Playback = grid.Clock };
            grid.Vm = new GridViewModel(grid.Host, grid.Ui, new FakeSearchEngine(), grid.Tiles, grid.Loops).WithAnimations();
            grid.View = new ResultsGrid { DataContext = grid.Vm };
            grid.Window = new Window { Width = 800, Height = 600, Content = grid.View };
            grid.Window.Show();
            grid.Vm.Items.Append([.. Enumerable.Range(1, count).Select(i => (long)i)]);
            Dispatcher.UIThread.RunJobs();
            return grid;
        }

        public IReadOnlyList<TileView> Realized => [.. View.GetVisualDescendants().OfType<TileView>().Where(t => t.IsEffectivelyVisible)];

        public IReadOnlyList<FileTile> InView
        {
            get
            {
                var scroll = View.GetVisualDescendants().OfType<ScrollViewer>().First();
                var area = new Rect(scroll.Bounds.Size);
                return [.. Realized.Where(t => area.Intersects(new Rect(t.TranslatePoint(default, scroll)!.Value, t.Bounds.Size)))
                    .Select(t => (FileTile)t.DataContext!)];
            }
        }

        public IReadOnlyList<long> Playing =>
            [.. Realized.Select(t => (FileTile)t.DataContext!).Where(t => t.PreviewFrame is not null).Select(t => t.Id).Order()];

        /// <summary>Ticks, letting the worker threads and the UI thread finish in between, until the condition holds.</summary>
        public async Task TickUntilAsync(Func<bool> condition, string what)
        {
            var start = Environment.TickCount64;
            while (!condition())
            {
                Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
                Clock.Tick();
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5, TestContext.Current.CancellationToken);
            }
        }

        public async Task PlayViewportAsync() =>
            await TickUntilAsync(() => Playing.Count > 0 && Playing.SequenceEqual(InView.Select(t => t.Id).Order()), "the viewport to play");

        public void ScrollTo(double y)
        {
            View.GetVisualDescendants().OfType<ScrollViewer>().First().Offset = new Vector(0, y);
            Dispatcher.UIThread.RunJobs();
        }

        public async ValueTask DisposeAsync()
        {
            await Vm.CloseAsync();
            Window.Close();
            await Host.DisposeAsync();
            _fixture.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Only_tiles_inside_the_viewport_play()
    {
        await using var g = await Grid.ShowAsync();

        await g.PlayViewportAsync();

        Assert.True(g.InView.Count < g.Realized.Count, "the grid realizes a buffer around the viewport");
        Assert.Equal(g.InView.Select(t => t.Id).Order(), g.Loops.Calls.Select(c => c.Id).Order());
    }

    [AvaloniaFact]
    public async Task Scrolling_keeps_playing_and_then_plays_what_came_into_view()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();
        var first = g.Vm.Items[0];

        var playing = g.Playing;
        g.ScrollTo(10);   // every tile stays in view
        Assert.Equal(playing, g.Playing);
        await g.PlayViewportAsync();

        g.ScrollTo(5_000);
        Assert.Null(first.PreviewFrame);
        await g.PlayViewportAsync();
        Assert.DoesNotContain(first.Id, g.Playing);
        Assert.Equal(g.InView.Count * 64 * 48 * 4 * 2, g.Vm.Player.DecodedBytes);
    }

    // An import reads the grid again every few seconds: what plays goes on playing.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Only_stills_of_tiles_in_view_hold_the_loops_back(bool inViewStillWaits)
    {
        // 800x600 shows the first 12 files and realizes rows beyond them.
        await using var g = await Grid.ShowAsync(before: grid =>
        {
            grid.Tiles.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            // Three at most, so that one of the loader's four slots stays free for the others.
            grid.Tiles.Gated = inViewStillWaits ? id => id == 1 : id => id is > 12 and <= 15;
        });
        try
        {
            Assert.Equal(12, g.InView.Max(t => t.Id));
            Assert.True(g.Realized.Count > g.InView.Count);
            await g.TickUntilAsync(() => g.InView.All(t => (inViewStillWaits && t.Id == 1) || t.Thumbnail is not null), "the stills in view");

            if (!inViewStillWaits)
            {
                await g.PlayViewportAsync();
                return;
            }

            for (var i = 0; i < 20; i++)
            {
                g.Clock.Tick();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Empty(g.Loops.Calls);
        }
        finally
        {
            g.Tiles.Gate!.SetResult();
        }
    }

    [AvaloniaFact]
    public async Task A_reading_in_place_does_not_restart_playback()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();
        var (playing, asked) = (g.Playing, g.Loops.Calls.Count);

        g.Vm.Items.Replace([.. Enumerable.Range(1, 500).Select(i => (long)i)]);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(playing, g.Playing);
        Assert.Equal(asked, g.Loops.Calls.Count);
    }

    [AvaloniaFact]
    public async Task A_playing_tile_draws_its_frame()
    {
        await using var g = await Grid.ShowAsync(count: 1);
        await g.PlayViewportAsync();
        var view = g.Realized.Single();
        var centre = view.TranslatePoint(new Point(view.Bounds.Width / 2, view.Bounds.Height / 2), g.Window)!.Value;

        var frame = Snapshots.Capture(g.Window, "grid-playing");
        using var locked = frame.Lock();
        var pixel = Marshal.ReadInt32(locked.Address + ((int)centre.Y * locked.RowBytes) + ((int)centre.X * 4));

        // The frame is grey; the still thumbnail of the fake source is black.
        Assert.InRange((pixel >> 8) & 0xFF, global::Curio.App.Tests.Loops.Level(0) - 6, global::Curio.App.Tests.Loops.Level(0) + 6);
    }

    [AvaloniaFact]
    public async Task A_minimized_window_stops_the_timer()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();

        g.Window.WindowState = WindowState.Minimized;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, g.Clock.Running);

        g.Window.WindowState = WindowState.Normal;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, g.Clock.Running);
    }

    [AvaloniaFact]
    public async Task A_change_of_the_setting_applies_at_once()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();

        g.Ui.AppSettings.Save(g.Ui.AppSettings.Load() with { PlayInGrid = PlayInGrid.Off });
        g.Host.RaiseSettingsChanged();
        Dispatcher.UIThread.RunJobs();

        Assert.Empty(g.Playing);
        Assert.Equal(0, g.Vm.Player.DecodedBytes);
        Assert.Equal(0, g.Clock.Running);

        g.Ui.AppSettings.Save(g.Ui.AppSettings.Load() with { PlayInGrid = PlayInGrid.GifsAndVideos });
        g.Host.RaiseSettingsChanged();
        await g.PlayViewportAsync();
    }

    [AvaloniaFact]
    public async Task Play_while_scrolling_is_applied_at_start_and_when_saved()
    {
        await using var g = await Grid.ShowAsync();
        Assert.True(g.Vm.Player.PlayWhileScrolling);

        g.Ui.AppSettings.Save(g.Ui.AppSettings.Load() with { PlayWhileScrolling = false });
        g.Host.RaiseSettingsChanged();
        Dispatcher.UIThread.RunJobs();
        Assert.False(g.Vm.Player.PlayWhileScrolling);

        var again = new GridViewModel(g.Host, g.Ui);
        Assert.False(again.Player.PlayWhileScrolling);
        await again.CloseAsync();
    }

    [AvaloniaFact]
    public async Task What_Windows_says_is_asked_again_when_the_window_is_activated()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();
        var other = new Window { Width = 100, Height = 100 };
        other.Show();
        other.Activate();
        Dispatcher.UIThread.RunJobs();
        g.Vm.SystemAnimations = () => false;

        g.Window.Activate();
        Dispatcher.UIThread.RunJobs();
        other.Close();

        Assert.Empty(g.Playing);
    }

    // The settings file is not read on the UI thread at every activation: a change is told by SettingsChanged.
    [AvaloniaFact]
    public async Task The_settings_file_is_not_read_again_when_the_window_is_activated()
    {
        await using var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();
        g.Ui.AppSettings.Save(g.Ui.AppSettings.Load() with { PlayInGrid = PlayInGrid.Off });

        g.Vm.ApplyPlayMode();
        Dispatcher.UIThread.RunJobs();

        Assert.NotEmpty(g.Playing);
    }

    [AvaloniaFact]
    public async Task No_loop_is_read_while_the_still_thumbnails_load()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var g = await Grid.ShowAsync(before: x => x.Tiles.Gate = gate);
        await g.TickUntilAsync(() => g.Tiles.ThumbCalls.Count > 0 && g.Realized.All(t => ((FileTile)t.DataContext!).Info is not null), "the infos");
        for (var i = 0; i < 10; i++)
        {
            g.Clock.Tick();
            Dispatcher.UIThread.RunJobs();
        }

        Assert.Empty(g.Loops.Calls);
        gate.SetResult();
        await g.PlayViewportAsync();
    }

    [AvaloniaFact]
    public async Task Closing_the_grid_frees_everything()
    {
        var g = await Grid.ShowAsync();
        await g.PlayViewportAsync();

        await g.DisposeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(0, g.Vm.Player.DecodedBytes);
        Assert.Equal(0, g.Clock.Running);
    }

    // The whole path without fakes: import, the stored loop of the library, the decoder, the tile.
    [AvaloniaFact]
    public async Task An_imported_gif_plays_from_the_library()
    {
        using var f = new HostFixture();
        var source = Path.Combine(f.Tmp.Path, "moving.gif");
        using (var dark = NetVips.Image.Black(40, 30, bands: 3))
        using (var light = dark + 200.0)
        using (var stack = dark.Join(light, NetVips.Enums.Direction.Vertical))
        using (var bytes = stack.Cast(NetVips.Enums.BandFormat.Uchar))
        using (var animation = bytes.Mutate(m =>
               {
                   m.Set(NetVips.GValue.GIntType, "page-height", 30);
                   m.Set(NetVips.GValue.ArrayIntType, "delay", new[] { 100, 100 });
               }))
        {
            animation.Gifsave(source);
        }

        await using var host = await f.OpenAsync(create: true);
        await host.Scheduler.EnqueueAsync(ImportPipeline.JobType,
            JsonSerializer.Serialize(new ImportJobPayload(source, Path.GetFileName(source), false), JobJson.Default.ImportJobPayload));
        var start = Environment.TickCount64;
        IReadOnlyList<TileInfo> infos = [];
        while (infos.Count == 0)
        {
            Assert.True(Environment.TickCount64 - start < 30_000, "the import never finished");
            await Task.Delay(20, TestContext.Current.CancellationToken);
            infos = await FileQueries.GetTilesAsync(host.Session.Db, [1], TestContext.Current.CancellationToken);
        }

        var clock = new ManualPlaybackClock();
        var player = new PreviewPlayer(new LibraryLoopSource(host), AvaloniaUiDispatcher.Instance, clock);
        var tile = new FileTile(1) { Info = infos[0] };
        player.Visible(tile);
        while (tile.PreviewFrame is null)
        {
            Assert.True(Environment.TickCount64 - start < 60_000, "nothing played");
            clock.Tick();
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        await player.CloseAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, player.DecodedBytes);
    }
}
