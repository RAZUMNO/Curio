using Avalonia.Headless.XUnit;
using Curio.App.Services;
using Curio.Core.Thumbs;

namespace Curio.App.Tests;

public class CoverLoaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EncodedThumb Thumb(int width, int height) => new(FakeTileSource.Webp(width, height), width, height);

    [AvaloniaFact]
    public async Task At_most_200_covers_are_kept()
    {
        var reads = new List<long>();
        var loader = new CoverLoader((id, _) =>
        {
            reads.Add(id);
            return Task.FromResult<EncodedThumb?>(Thumb(64, 48));
        });
        var first = await loader.GetAsync(1, Ct);
        for (var id = 2; id <= 250; id++) Assert.NotNull(await loader.GetAsync(id, Ct));
        Assert.Equal(200, loader.KeptCount);

        var last = await loader.GetAsync(250, Ct);
        Assert.Equal(250, reads.Count);             // kept: not read again
        Assert.Same(last, await loader.GetAsync(250, Ct));
        Assert.NotSame(first, await loader.GetAsync(1, Ct));
        Assert.Equal(251, reads.Count);
        Assert.Equal(200, loader.KeptCount);
        // What fell out of the cache is not disposed: a row may still draw it.
        Assert.Equal(48, first!.PixelSize.Height);
        await loader.CloseAsync();
    }

    [AvaloniaTheory]
    [InlineData(256, 192, 64, 48)]
    [InlineData(192, 256, 48, 64)]
    [InlineData(20, 12, 20, 12)]
    public async Task A_cover_is_decoded_at_twice_its_drawn_size(int width, int height, int decodedWidth, int decodedHeight)
    {
        var loader = new CoverLoader((_, _) => Task.FromResult<EncodedThumb?>(Thumb(width, height)));
        var cover = await loader.GetAsync(1, Ct);
        Assert.Equal((decodedWidth, decodedHeight), (cover!.PixelSize.Width, cover.PixelSize.Height));
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task No_thumbnail_a_failed_reading_and_bad_bytes_give_no_cover()
    {
        var loader = new CoverLoader((id, _) => id switch
        {
            1 => Task.FromResult<EncodedThumb?>(null),
            2 => throw new IOException("gone"),
            _ => Task.FromResult<EncodedThumb?>(new EncodedThumb([1, 2, 3], 10, 10)),
        });
        Assert.Null(await loader.GetAsync(1, Ct));
        Assert.Null(await loader.GetAsync(2, Ct));
        Assert.Null(await loader.GetAsync(3, Ct));
        Assert.Equal(0, loader.KeptCount);
        await loader.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Closing_waits_for_the_running_reading_and_reads_nothing_more()
    {
        var gate = new TaskCompletionSource<EncodedThumb?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var loader = new CoverLoader((_, _) =>
        {
            Interlocked.Increment(ref reads);
            return gate.Task;
        });
        var loading = loader.GetAsync(1, Ct);
        await Task.Run(() => SpinWait.SpinUntil(() => Volatile.Read(ref reads) == 1, 5000), Ct);
        var closing = loader.CloseAsync();
        Assert.False(closing.IsCompleted);
        gate.SetResult(Thumb(64, 48));
        await closing;
        Assert.Null(await loading);
        Assert.Null(await loader.GetAsync(2, Ct));
        Assert.Equal(1, reads);
        Assert.Equal(0, loader.KeptCount);
    }

    [AvaloniaFact]
    public async Task A_reading_that_was_running_when_the_file_was_forgotten_keeps_nothing()
    {
        var gate = new TaskCompletionSource<EncodedThumb?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = 0;
        var loader = new CoverLoader((_, _) => Interlocked.Increment(ref reads) == 1
            ? gate.Task
            : Task.FromResult<EncodedThumb?>(Thumb(48, 64)));
        var loading = loader.GetAsync(1, Ct);
        await Task.Run(() => SpinWait.SpinUntil(() => Volatile.Read(ref reads) == 1, 5000), Ct);

        loader.Forget(1);
        gate.SetResult(Thumb(64, 48));   // the old picture arrives late
        await loading;
        Assert.Equal(0, loader.KeptCount);

        var fresh = await loader.GetAsync(1, Ct);
        Assert.Equal(2, reads);
        Assert.Equal(64, fresh!.PixelSize.Height);
        Assert.Same(fresh, await loader.GetAsync(1, Ct));
        await loader.CloseAsync();
    }
}
