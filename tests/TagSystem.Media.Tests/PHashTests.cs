using System.Numerics;
using NetVips;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class PHashTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-ph-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static int D(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

    static PHashTests() => VipsSetup.EnsureInitialized();

    private static Image Photoish(int w, int h, int seed)
    {
        using var noise = Image.Gaussnoise(w, h, sigma: 40, mean: 128, seed: seed);
        using var blurred = noise.Gaussblur(6);
        using var grad = Image.Xyz(w, h).ExtractBand(0).Linear([200.0 / w], [20.0]);
        using var mix = blurred.Add(grad).Linear([0.5], [0.0]);
        return mix.Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
    }

    [Fact]
    public void Resized_recompressed_copy_stays_close_and_other_image_is_far()
    {
        using var a = Photoish(400, 300, 1);
        var pa = TestImages.Save(a, _dir, "a.png");
        using var half = a.Resize(0.5);
        var pb = Path.Combine(_dir, "b.jpg");
        half.Jpegsave(pb, q: 75);
        using var other = Photoish(400, 300, 99);
        var pc = TestImages.Save(other, _dir, "c.png");

        var ha = PHashReader.Compute(pa).Hash;
        Assert.InRange(D(ha, PHashReader.Compute(pb).Hash), 0, 8);
        Assert.True(D(ha, PHashReader.Compute(pc).Hash) > 16);
    }

    [Fact]
    public void Flat_images_are_low_detail()
    {
        using var flat = Image.Black(64, 64).Linear([1.0], [200.0]).Cast(Enums.BandFormat.Uchar);
        using var photo = Photoish(64, 64, 3);
        Assert.True(PHashReader.Compute(TestImages.Save(flat, _dir, "f.png")).Detail < 0.02);
        Assert.True(PHashReader.Compute(TestImages.Save(photo, _dir, "p.png")).Detail >= 0.02);
    }

    [Fact]
    public void Gradient_and_noise_are_above_the_default_floor()
    {
        using var grad = Image.Xyz(64, 64).ExtractBand(0).Linear([255.0 / 64], [0.0]).Cast(Enums.BandFormat.Uchar);
        using var noise = Image.Gaussnoise(64, 64, sigma: 60, mean: 128, seed: 5).Cast(Enums.BandFormat.Uchar);
        var g = PHashReader.Compute(TestImages.Save(grad, _dir, "g.png")).Detail;
        var n = PHashReader.Compute(TestImages.Save(noise, _dir, "n.png")).Detail;
        TestContext.Current.SendDiagnosticMessage($"Detail gradient={g:F4} noise={n:F4}");
        Assert.True(g >= 0.02, $"gradient {g}");
        Assert.True(n >= 0.02, $"noise {n}");
    }

    [Fact]
    public void Alpha_is_flattened_onto_white()
    {
        using var rgb = Image.Black(32, 32, bands: 3).Linear([1.0, 1.0, 1.0], [255.0, 255.0, 255.0]).Cast(Enums.BandFormat.Uchar);
        using var transparent = rgb.Bandjoin(Image.Black(32, 32).Cast(Enums.BandFormat.Uchar)); // alpha 0
        var p = TestImages.Save(transparent, _dir, "t.png");
        using var white = Image.Black(32, 32).Linear([1.0], [255.0]).Cast(Enums.BandFormat.Uchar);
        var w = TestImages.Save(white, _dir, "w.png");
        Assert.Equal(PHashReader.Compute(w), PHashReader.Compute(p));
    }

    [Fact]
    public void Bit_layout_known_answer()
    {
        // Persistent data (files.phash): bit i (row-major over the 8x8 DCT block, DC = bit 0) = coefficient > median.
        var grey = new byte[1024];
        for (var y = 0; y < 32; y++)
            for (var x = 0; x < 32; x++)
                grey[y * 32 + x] = (byte)((x * 7 + y * 13 + (x * y) % 31 * 5) % 256);
        var r = PHash.Compute(grey);
        Assert.Equal(0xFD708CF959025C63UL, r.Hash);   // cross-checked against an independent numpy DCT
    }

    [Fact]
    public void Wrong_buffer_size_is_rejected() =>
        Assert.Throws<ArgumentException>(() => PHash.Compute(new byte[10]));
}
