using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class PixelHashReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-px-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static Image Gradient(int w, int h) =>
        Image.Xyz(w, h).ExtractBand(0).Linear([255.0 / w], [0]).Cast(Enums.BandFormat.Uchar);

    private static Image Rgb(Image grey) =>
        grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);

    private static string? Hash(string path, long limit = 268_000_000, long cap = 2_000_000_000)
    {
        var header = ImageProbe.Read(path);
        return PixelHashReader.Compute(path, header, limit, cap)?.ToHex();
    }

    [Fact]
    public void Rgb_and_opaque_rgba_match()
    {
        using var grey = Gradient(16, 8);
        using var rgb = Rgb(grey);
        using var rgba = rgb.Bandjoin(255);
        Assert.Equal(Hash(TestImages.Save(rgb, _dir, "a.png")), Hash(TestImages.Save(rgba, _dir, "b.png")));
    }

    [Fact]
    public void Grey_and_expanded_rgb_match()
    {
        using var grey = Gradient(16, 8).Copy(interpretation: Enums.Interpretation.Bw);
        using var rgb = Rgb(grey);
        Assert.Equal(Hash(TestImages.Save(grey, _dir, "g.png")), Hash(TestImages.Save(rgb, _dir, "c.png")));
    }

    [Fact]
    public void Orientation_is_applied()
    {
        using var img = Gradient(16, 8);
        using var rgb = Rgb(img);
        using var tagged = rgb.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        using var rotated = rgb.Rot(Enums.Angle.D90);
        var a = TestImages.Save(tagged, _dir, "o6.png");
        var b = TestImages.Save(rotated, _dir, "r.png");
        Assert.Equal(6, ImageProbe.Read(a).Orientation);
        Assert.Equal(Hash(a), Hash(b));
    }

    [Fact]
    public void Limits_return_null()
    {
        using var img = Gradient(100, 100);
        var p = TestImages.Save(img, _dir, "l.png");
        Assert.Null(Hash(p, limit: 9_999));
        Assert.NotNull(Hash(p, limit: 10_000));
    }

    private string Gif(string name, int delay2, int frames = 2, int size = 8)
    {
        using var f = Gradient(size, size);
        using var a = Rgb(f);
        using var b = a.Invert();
        var list = new List<Image>();
        for (var i = 0; i < frames; i++) list.Add(i % 2 == 0 ? a : b);
        using var stacked = Image.Arrayjoin(list.ToArray(), across: 1);
        var delays = new int[frames];
        Array.Fill(delays, 100);
        delays[^1] = delay2;
        using var anim = stacked.Mutate(m => { m.Set(GValue.GIntType, "page-height", size); m.Set(GValue.ArrayIntType, "delay", delays); });
        return TestImages.Save(anim, _dir, name);
    }

    [Fact]
    public void Frame_delay_changes_animation_hash() =>
        Assert.NotEqual(Hash(Gif("a.gif", 100)), Hash(Gif("b.gif", 200)));

    [Fact]
    public void Probe_reads_animation_header()
    {
        var h = ImageProbe.Read(Gif("p.gif", 200));
        Assert.Equal((8, 8, 2, true), (h.Width, h.Height, h.Frames, h.IsAnimated));
        Assert.Equal(2, h.DelaysMs.Length);
        Assert.StartsWith("gifload", h.Loader);
    }

    [Fact]
    public void Animation_work_cap_returns_null()
    {
        var p = Gif("c.gif", 100);
        Assert.Null(Hash(p, cap: 127));
        Assert.NotNull(Hash(p, cap: 128));
    }

    [Fact]
    public void Single_frame_gif_hashes_like_png()
    {
        using var grey = Gradient(8, 8);
        using var rgb = Rgb(grey);
        Assert.Equal(Hash(TestImages.Save(rgb, _dir, "s.png")), Hash(TestImages.Save(rgb, _dir, "s.gif")));
    }

    [Fact]
    public void Truncated_file_throws_instead_of_crashing()
    {
        using var img = Gradient(256, 256);
        using var rgb = Rgb(img);
        var p = TestImages.Save(rgb, _dir, "t.png");
        var bytes = File.ReadAllBytes(p);
        File.WriteAllBytes(p, bytes[..(bytes.Length / 2)]);
        Assert.ThrowsAny<Exception>(() =>
        {
            var header = ImageProbe.Read(p);
            PixelHashReader.Compute(p, header, 268_000_000, 2_000_000_000);
        });
    }

    [Fact]
    public void Multi_strip_image_matches_across_orientation_paths()
    {
        // 200 rows is not a multiple of 64; orientation 3 (random access) must equal a physically rotated file (sequential).
        using var img = Gradient(50, 200);
        using var rgb = Rgb(img);
        using var tagged = rgb.Mutate(m => m.Set(GValue.GIntType, "orientation", 3));
        using var rotated = rgb.Rot(Enums.Angle.D180);
        Assert.Equal(Hash(TestImages.Save(tagged, _dir, "m3.png")), Hash(TestImages.Save(rotated, _dir, "m180.png")));
    }

    [Fact]
    public void Cmyk_tiff_hashes_without_conversion()
    {
        using var img = Gradient(8, 8);
        using var cmyk = img.Bandjoin(img, img, img).Copy(interpretation: Enums.Interpretation.Cmyk);
        Assert.NotNull(Hash(TestImages.Save(cmyk, _dir, "k.tif")));
    }

    [Fact]
    public void Sixteen_bit_png_hashes_differently_from_eight_bit()
    {
        using var img = Gradient(8, 8);
        using var rgb = Rgb(img);
        using var wide = rgb.Cast(Enums.BandFormat.Ushort).Copy(interpretation: Enums.Interpretation.Rgb16);
        Assert.Equal(16, ImageProbe.Read(TestImages.Save(wide, _dir, "w.png")).BitDepth);
        Assert.NotEqual(Hash(Path.Combine(_dir, "w.png")), Hash(TestImages.Save(rgb, _dir, "n.png")));
    }

    [Fact]
    public void Decoder_id_and_lossy_loaders()
    {
        Assert.Equal($"libvips/{VipsSetup.LibvipsVersion}/jpegload", PixelHashReader.DecoderId("jpegload"));
        Assert.True(PixelHashReader.IsLossyLoader("jpegload_source"));
        Assert.True(PixelHashReader.IsLossyLoader("webpload"));
        Assert.False(PixelHashReader.IsLossyLoader("pngload"));
        Assert.False(PixelHashReader.IsLossyLoader("gifload"));
    }

    [Fact]
    public void Long_animation_stays_within_coarse_memory_guard()
    {
        var p = Gif("big.gif", 100, frames: 64, size: 512);
        GC.Collect();
        var before = GC.GetGCMemoryInfo().HeapSizeBytes;
        Assert.NotNull(Hash(p));
        Assert.True(GC.GetGCMemoryInfo().HeapSizeBytes < 256L * 1024 * 1024, $"heap {before} -> {GC.GetGCMemoryInfo().HeapSizeBytes}");
    }
}

public sealed class DecodeMemoryGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Over_budget_request_waits_for_empty_gate_then_runs_alone()
    {
        var gate = new DecodeMemoryGate(100);
        var small = await gate.EnterAsync(10, Ct);
        var big = gate.EnterAsync(500, Ct);
        Assert.False(big.IsCompleted);
        small.Dispose();
        using var lease = await big.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        var next = gate.EnterAsync(1, Ct);
        Assert.False(next.IsCompleted);
        lease.Dispose();
        (await next.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Weighted_requests_share_the_budget()
    {
        var gate = new DecodeMemoryGate(100);
        using var a = await gate.EnterAsync(60, Ct);
        using var b = await gate.EnterAsync(40, Ct);
        var c = gate.EnterAsync(1, Ct);
        Assert.False(c.IsCompleted);
        a.Dispose();
        (await c.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Cancelled_waiter_releases_nothing_and_does_not_block_others()
    {
        var gate = new DecodeMemoryGate(100);
        var holder = await gate.EnterAsync(100, Ct);
        using var cts = new CancellationTokenSource();
        var cancelled = gate.EnterAsync(50, cts.Token);
        var behind = gate.EnterAsync(10, Ct);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        holder.Dispose();
        var lease = await behind.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        lease.Dispose();
        // Gate is empty again: a full-budget request enters immediately.
        (await gate.EnterAsync(100, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Cancelled_head_waiter_unblocks_queue_without_a_release()
    {
        var gate = new DecodeMemoryGate(100);
        using var holder = await gate.EnterAsync(60, Ct);
        using var cts = new CancellationTokenSource();
        var head = gate.EnterAsync(80, cts.Token);       // does not fit, becomes head
        var behind = gate.EnterAsync(10, Ct);       // would fit but is queued behind the head
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => head);
        (await behind.WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Pre_cancelled_token_throws_and_takes_nothing()
    {
        var gate = new DecodeMemoryGate(100);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterAsync(10, cts.Token));
        (await gate.EnterAsync(100, Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct)).Dispose();
    }

    [Fact]
    public async Task Double_dispose_releases_once()
    {
        var gate = new DecodeMemoryGate(100);
        var a = await gate.EnterAsync(60, Ct);
        a.Dispose();
        a.Dispose();
        using var b = await gate.EnterAsync(60, Ct);
        var c = gate.EnterAsync(60, Ct);
        Assert.False(c.IsCompleted);
    }
}
