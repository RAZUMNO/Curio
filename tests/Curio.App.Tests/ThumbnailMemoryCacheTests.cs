using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Curio.App.Services;
using Curio.Core.Thumbs;

namespace Curio.App.Tests;

public class ThumbnailMemoryCacheTests
{
    private const long Each = 10 * 10 * 4;

    private static Bitmap Make() => new WriteableBitmap(new PixelSize(10, 10), new Vector(96, 96));

    private static ThumbCacheKey Key(long id) => new(id, ThumbKind.T256);

    private static (ThumbnailMemoryCache Cache, List<Bitmap> Disposed) Cache(long cap)
    {
        var disposed = new List<Bitmap>();
        return (new ThumbnailMemoryCache(cap) { Release = disposed.Add }, disposed);
    }

    [AvaloniaFact]
    public void Evicts_lru_over_cap()
    {
        var (cache, disposed) = Cache(3 * Each);
        var bitmaps = Enumerable.Range(0, 4).Select(_ => Make()).ToArray();
        for (var i = 0; i < 3; i++) cache.Add(Key(i), bitmaps[i]);
        Assert.Same(bitmaps[0], cache.TryGet(Key(0)));   // now 1 is the oldest

        cache.Add(Key(3), bitmaps[3]);

        Assert.Null(cache.TryGet(Key(1)));
        Assert.NotNull(cache.TryGet(Key(0)));
        Assert.NotNull(cache.TryGet(Key(2)));
        Assert.NotNull(cache.TryGet(Key(3)));
        Assert.Equal(3 * Each, cache.Bytes);
    }

    [AvaloniaFact]
    public void Pinned_bitmap_not_disposed()
    {
        var (cache, disposed) = Cache(Each);
        var shown = Make();
        cache.Add(Key(1), shown);
        cache.Pin(Key(1));

        cache.Add(Key(2), Make());
        cache.Pin(Key(2));

        Assert.Empty(disposed);
        Assert.Same(shown, cache.TryGet(Key(1)));
        cache.Unpin(Key(1));
        Assert.Equal([shown], disposed);
        Assert.Null(cache.TryGet(Key(1)));
    }

    [AvaloniaFact]
    public void Pins_are_counted()
    {
        var (cache, disposed) = Cache(0);
        var shown = Make();
        cache.Add(Key(1), shown);
        cache.Pin(Key(1));
        cache.Pin(Key(1));

        cache.Unpin(Key(1));
        Assert.Empty(disposed);
        cache.Unpin(Key(1));

        Assert.Equal([shown], disposed);
    }

    [AvaloniaFact]
    public void Evicted_unpinned_disposed_and_clear_empties()
    {
        var (cache, disposed) = Cache(Each);
        var first = Make();
        var second = Make();
        cache.Add(Key(1), first);
        cache.Add(Key(2), second);
        Assert.Equal([first], disposed);

        cache.Pin(Key(2));
        cache.Clear();

        Assert.Equal([first, second], disposed);
        Assert.Equal(0, cache.Bytes);
        Assert.Null(cache.TryGet(Key(2)));
    }

    [AvaloniaFact]
    public void Default_cap_is_128_MB() => Assert.Equal(128L << 20, ThumbnailMemoryCache.DefaultCapBytes);
}
