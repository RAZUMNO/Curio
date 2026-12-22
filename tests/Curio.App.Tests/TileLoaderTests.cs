using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Views;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Queries;

namespace Curio.App.Tests;

public class TileLoaderTests
{
    private static async Task PumpAsync(Func<bool> condition, string what = "condition")
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out waiting for " + what);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static (TileLoader Loader, ThumbnailMemoryCache Cache, List<Bitmap> Disposed) Loader(FakeTileSource source,
        IUiDispatcher? ui = null, Func<EncodedThumb, int, Bitmap>? decode = null)
    {
        var disposed = new List<Bitmap>();
        var cache = new ThumbnailMemoryCache(ThumbnailMemoryCache.DefaultCapBytes) { Release = disposed.Add };
        var loader = new TileLoader(source, cache, ui ?? AvaloniaUiDispatcher.Instance);
        if (decode is not null) loader.Decode = decode;
        return (loader, cache, disposed);
    }

    [AvaloniaFact]
    public async Task Batches_info_requests()
    {
        var source = new FakeTileSource { HasThumb = _ => false };
        var ui = new QueuedUiDispatcher();
        var (loader, _, _) = Loader(source, ui);
        FileTile[] tiles = [.. Enumerable.Range(1, 450).Select(i => new FileTile(i))];

        foreach (var tile in tiles) loader.Realized(tile);
        Assert.Empty(source.InfoCalls);   // collected until the frame is over

        await PumpAsync(() => { ui.RunAll(); return tiles.All(t => t.Info is not null); }, "every info");
        // The batches are read side by side, so they arrive in any order.
        Assert.Equal([200, 200, 50], source.InfoCalls.Select(c => c.Length).OrderDescending());
        Assert.Equal(tiles.Select(t => t.Id), source.InfoCalls.SelectMany(c => c).Order());
        await loader.CloseAsync();
    }

    [AvaloniaTheory]
    [InlineData(168, ThumbKind.T256)]
    [InlineData(256, ThumbKind.T256)]
    [InlineData(257, ThumbKind.T768)]
    [InlineData(600, ThumbKind.T768)]
    public async Task Chooses_kind_by_tile_size(int pixels, ThumbKind kind)
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        loader.TilePixelSize = pixels;
        var tile = new FileTile(1);

        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null, "the thumbnail");

        Assert.Equal(kind, Assert.Single(source.ThumbCalls).Kind);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_tile_size_that_crosses_256_reloads_the_shown_tiles()
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);

        loader.TilePixelSize = 200;   // still T256: nothing happens
        loader.TilePixelSize = 400;
        await PumpAsync(() => source.ThumbCalls.Count == 2 && tile.Thumbnail is not null, "the larger thumbnail");

        Assert.Equal([ThumbKind.T256, ThumbKind.T768], source.ThumbCalls.Select(c => c.Kind));
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Refresh_loads_the_new_picture_and_drops_the_stale_one()
    {
        var source = new FakeTileSource();
        var (loader, cache, _) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null, "the first picture");
        var first = tile.Thumbnail;

        // A load of the old picture is still running when the file gets a new one.
        source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        loader.Refresh(1);
        await PumpAsync(() => source.ThumbCalls.Count == 2, "the reload");
        Assert.Same(first, tile.Thumbnail);   // never blank
        var stale = source.Gate;
        source.Gate = null;
        loader.Refresh(1);
        await PumpAsync(() => !ReferenceEquals(tile.Thumbnail, first), "the newest picture");
        var newest = tile.Thumbnail;
        stale.SetResult();
        await loader.IdleAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Same(newest, tile.Thumbnail);
        Assert.Equal(3, source.ThumbCalls.Count);

        // The cache holds the new picture for the tile that shows the file next.
        loader.Cleared(tile);
        var again = new FileTile(1);
        loader.Realized(again);
        await PumpAsync(() => again.Thumbnail is not null, "the cached picture");
        Assert.Same(newest, again.Thumbnail);
        await loader.CloseAsync();
        Assert.Equal(0, cache.Bytes);
    }

    [AvaloniaFact]
    public async Task A_replaced_thumbnail_is_not_shown_from_the_memory_cache()
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        loader.TilePixelSize = 600;
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null, "the thumbnail");
        var before = tile.Thumbnail;
        loader.Cleared(tile);

        loader.Refresh(1);   // "Make a thumbnail" while the tile is off screen
        var again = new FileTile(1);
        loader.Realized(again);
        await PumpAsync(() => again.Thumbnail is not null, "the new thumbnail");

        Assert.NotSame(before, again.Thumbnail);
        Assert.Equal([ThumbKind.T768, ThumbKind.T768], source.ThumbCalls.Select(c => c.Kind));
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Cleared_tile_cancels_and_ignores_late_result()
    {
        var source = new FakeTileSource { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var made = new List<Bitmap>();
        var (loader, cache, disposed) = Loader(source);
        var decode = loader.Decode;
        loader.Decode = (t, px) =>
        {
            var bitmap = decode(t, px);
            lock (made) made.Add(bitmap);
            return bitmap;
        };
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => source.ThumbCalls.Count == 1, "the request");

        loader.Cleared(tile);
        Assert.True(source.ThumbCalls.Single().Token.IsCancellationRequested);
        source.Gate.SetResult();   // the result comes all the same
        await loader.IdleAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Null(tile.Thumbnail);
        Assert.Equal(0, cache.Bytes);
        lock (made) Assert.Empty(made);   // cancelled before the decode
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_bitmap_decoded_for_a_cleared_tile_is_disposed()
    {
        var source = new FakeTileSource();
        var (loader, cache, _) = Loader(source);
        var decode = loader.Decode;
        using var cleared = new ManualResetEventSlim();
        Bitmap? late = null;
        loader.Decode = (t, px) =>
        {
            var bitmap = decode(t, px);
            late = bitmap;
            cleared.Wait(TimeSpan.FromSeconds(30));
            return bitmap;
        };
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => late is not null, "the decode");

        loader.Cleared(tile);
        cleared.Set();
        await loader.IdleAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Null(tile.Thumbnail);
        Assert.Equal(0, cache.Bytes);
        Assert.ThrowsAny<Exception>(() => late!.Save(new MemoryStream(), PngBitmapEncoderOptions.Default));   // disposed
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Decodes_off_ui_thread()
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        var decode = loader.Decode;
        var thread = 0;
        loader.Decode = (t, px) =>
        {
            thread = Environment.CurrentManagedThreadId;
            return decode(t, px);
        };
        var tile = new FileTile(1);

        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);

        var ui = Environment.CurrentManagedThreadId;
        Assert.NotEqual(0, thread);
        Assert.NotEqual(ui, thread);
        Assert.NotEqual(ui, source.ThumbCalls.Single().Thread);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_cached_thumbnail_is_shown_at_once_and_a_cleared_tile_lets_go_of_it()
    {
        var source = new FakeTileSource();
        var (loader, _, disposed) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);
        var bitmap = tile.Thumbnail!;

        loader.Cleared(tile);
        Assert.Null(tile.Thumbnail);
        Assert.Empty(disposed);   // under the cap it stays cached
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);

        Assert.Same(bitmap, tile.Thumbnail);
        Assert.Single(source.ThumbCalls);
        await loader.CloseAsync();
        Assert.Null(tile.Thumbnail);
        Assert.Equal([bitmap], disposed);
    }

    [AvaloniaFact]
    public async Task A_tile_in_two_containers_keeps_its_thumbnail_until_both_let_go()
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);

        loader.Cleared(tile);
        Assert.NotNull(tile.Thumbnail);
        loader.Cleared(tile);
        Assert.Null(tile.Thumbnail);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Close_awaits_the_loads_and_disposes_what_arrives_late()
    {
        var source = new FakeTileSource { Gate = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        var (loader, cache, _) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => source.ThumbCalls.Count == 1);

        var closing = loader.CloseAsync();
        Assert.False(closing.IsCompleted);
        source.Gate.SetResult();
        await closing;
        Dispatcher.UIThread.RunJobs();

        Assert.Null(tile.Thumbnail);
        Assert.Equal(0, cache.Bytes);
        loader.Realized(new FileTile(2));
        Dispatcher.UIThread.RunJobs();
        Assert.Single(source.InfoCalls);
    }

    [AvaloniaFact]
    public async Task Files_that_are_not_ok_ask_for_no_thumbnail()
    {
        var source = new FakeTileSource
        {
            Info = id => new(id, "image/heic", "heic", null, null, null, null, Curio.Core.Import.DecodeState.Unsupported, "inbox"),
        };
        var (loader, _, _) = Loader(source);
        var tile = new FileTile(1);

        loader.Realized(tile);
        await PumpAsync(() => tile.Info is not null);
        await loader.IdleAsync();

        Assert.Equal("HEIC", tile.Badge);
        Assert.Equal(TilePlaceholder.Unsupported, tile.Placeholder);
        Assert.Empty(source.ThumbCalls);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_size_change_keeps_the_old_picture_until_the_new_one_arrives_and_keeps_the_cache()
    {
        var source = new FakeTileSource();
        var (loader, _, disposed) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null);
        var small = tile.Thumbnail!;
        source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        loader.TilePixelSize = 400;
        await PumpAsync(() => source.ThumbCalls.Count == 2, "the larger request");
        Assert.Same(small, tile.Thumbnail);
        source.Gate.SetResult();
        await PumpAsync(() => !ReferenceEquals(tile.Thumbnail, small), "the larger thumbnail");
        var large = tile.Thumbnail!;
        loader.TilePixelSize = 200;
        Assert.Same(small, tile.Thumbnail);      // from the cache, at once
        loader.TilePixelSize = 400;
        Assert.Same(large, tile.Thumbnail);

        Assert.Equal(2, source.ThumbCalls.Count);
        Assert.Empty(disposed);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_thumbnail_started_twice_for_one_tile_is_pinned_once()
    {
        var source = new FakeTileSource();
        var disposed = new List<Bitmap>();
        var cache = new ThumbnailMemoryCache(1) { Release = disposed.Add };   // anything unpinned goes at once
        var ui = new QueuedUiDispatcher();
        var loader = new TileLoader(source, cache, ui);
        var tile = new FileTile(1) { Info = source.Info(1) };
        loader.Realized(tile);                // the information is still to be read
        loader.TilePixelSize = 400;           // starts the thumbnail all the same
        await PumpAsync(() => { ui.RunAll(); return source.InfoCalls.Count == 1; }, "the information");
        await loader.IdleAsync();
        ui.RunAll();                          // ... which starts it a second time
        await loader.IdleAsync();
        ui.RunAll();
        Assert.NotNull(tile.Thumbnail);

        loader.Cleared(tile);

        Assert.Equal(0, cache.Bytes);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_change_of_the_screen_scaling_alone_reloads_larger_thumbnails()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource();
        var vm = new GridViewModel(host, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine(), source);
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 600, Height = 400, Content = view };
        window.Show();
        try
        {
            vm.Items.Append([1, 2, 3]);
            await PumpAsync(() => vm.Items[0].Thumbnail is not null, "the thumbnails");
            Assert.All(source.ThumbCalls, c => Assert.Equal(ThumbKind.T256, c.Kind));

            window.SetRenderScaling(2);

            await PumpAsync(() => source.ThumbCalls.Any(c => c.Kind == ThumbKind.T768), "the larger thumbnails");
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task A_theme_change_redraws_a_tile_with_the_new_brushes()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var source = new FakeTileSource { HasThumb = _ => false };
        var vm = new GridViewModel(host, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine(), source);
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 600, Height = 400, Content = view, RequestedThemeVariant = ThemeVariant.Light };
        window.Show();
        try
        {
            vm.Items.Append([1]);
            await PumpAsync(() => vm.Items[0].Info is not null, "the information");
            var tile = view.GetVisualDescendants().OfType<TileView>().Single();
            var light = (tile.Background, tile.IconBrush);
            uint Corner()
            {
                var frame = window.CaptureRenderedFrame()!;
                var at = tile.TranslatePoint(new Avalonia.Point(tile.Bounds.Width / 2, 10), window)!.Value;
                return Snapshots.PixelAt(frame, (int)at.X, (int)at.Y);
            }

            var before = Corner();
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Dispatcher.UIThread.RunJobs();

            Assert.NotEqual(light.Background?.ToString(), tile.Background?.ToString());
            Assert.NotEqual(light.IconBrush?.ToString(), tile.IconBrush?.ToString());
            Assert.NotEqual(before, Corner());
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }
    // A reading in place recycles every container and fills it again with the same tiles.
    [AvaloniaFact]
    public async Task A_tile_realized_again_shows_its_picture_at_once()
    {
        var source = new FakeTileSource();
        var (loader, _, _) = Loader(source);
        var tile = new FileTile(1);
        loader.Realized(tile);
        await PumpAsync(() => tile.Thumbnail is not null, "the thumbnail");
        var picture = tile.Thumbnail;

        loader.Cleared(tile);
        Assert.Null(tile.Thumbnail);
        loader.Realized(tile);

        Assert.Same(picture, tile.Thumbnail);   // before anything is posted: no placeholder in between
        await loader.IdleAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Same(picture, tile.Thumbnail);
        Assert.Single(source.ThumbCalls);

        // What the library says now wins over what the tile remembered.
        loader.Cleared(tile);
        source.Info = id => new TileInfo(id, "image/png", "png", 64, 48, null, 1, DecodeState.Quarantined, "inbox");
        loader.Realized(tile);
        await PumpAsync(() => tile.State == DecodeState.Quarantined && tile.Thumbnail is null, "the picture to go");
        await loader.CloseAsync();
    }

}
