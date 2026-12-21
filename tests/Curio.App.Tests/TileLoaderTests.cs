using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Thumbs;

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
        lock (made) Assert.Equal(made, disposed);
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
}
