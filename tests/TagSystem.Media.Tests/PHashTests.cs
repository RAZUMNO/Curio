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

    private static double Detail(string path) => PHashReader.Compute(path)!.Value.Detail;
    private static ulong Hash(string path) => PHashReader.Compute(path)!.Value.Hash;

    [Theory]
    [InlineData(1)]
    [InlineData(17)]
    [InlineData(53)]
    [InlineData(101)]
    public void Resized_recompressed_copy_stays_close(int seed)
    {
        using var a = PHashImages.Photo(400, 300, seed);
        var pa = TestImages.Save(a, _dir, "a.png");
        using var half = a.Resize(0.5);
        var pb = Path.Combine(_dir, "b.jpg");
        half.Jpegsave(pb, q: 75);
        Assert.InRange(D(Hash(pa), Hash(pb)), 0, 8);
    }

    [Fact]
    public void Unrelated_images_are_far_apart()
    {
        int[] seeds = [1, 17, 53, 101];
        var hashes = seeds.Select(s =>
        {
            using var img = PHashImages.Photo(400, 300, s);
            return Hash(TestImages.Save(img, _dir, $"u{s}.png"));
        }).ToArray();
        for (var i = 0; i < hashes.Length; i++)
            for (var j = i + 1; j < hashes.Length; j++)
                Assert.True(D(hashes[i], hashes[j]) > 16, $"seeds {seeds[i]} and {seeds[j]}: {D(hashes[i], hashes[j])}");
    }

    [Fact]
    public void Flat_images_have_zero_detail_and_a_fixed_hash()
    {
        using var flat = PHashImages.Flat(64, 64, 200);
        var r = PHashReader.Compute(TestImages.Save(flat, _dir, "f.png"))!.Value;
        Assert.Equal(0.0, r.Detail);
        Assert.Equal(1UL, r.Hash);   // DC above the all-zero AC median, every AC snapped to 0: the same on every OS
        using var black = PHashImages.Flat(64, 64, 0);
        Assert.Equal(new PHashResult(0, 0), PHashReader.Compute(TestImages.Save(black, _dir, "k.png")));
    }

    [Fact]
    public void Flat_blocks_hash_without_rounding_noise()
    {
        foreach (var level in new byte[] { 1, 37, 128, 200, 255 })
        {
            var grey = new byte[1024];
            Array.Fill(grey, level);
            Assert.Equal(new PHashResult(1, 0), PHash.Compute(grey));
        }
    }

    [Fact]
    public void Detail_separates_flat_from_content()
    {
        using var photo = PHashImages.Photo(64, 64, 3);
        using var lineArt = PHashImages.LineArt(256);
        using var nearFlatNoise = PHashImages.Noisy(256, 256, 128, 3, 0, 1);
        var nearFlat = Path.Combine(_dir, "nf.jpg");
        nearFlatNoise.Jpegsave(nearFlat, q: 75);
        Assert.True(Detail(TestImages.Save(photo, _dir, "p.png")) >= 0.02);
        Assert.True(Detail(TestImages.Save(lineArt, _dir, "l.png")) > 0.02);
        Assert.True(Detail(nearFlat) < 0.02);
    }

    [Fact]
    public void Gradient_and_noise_are_above_the_default_floor()
    {
        using var grad = Image.Xyz(64, 64).ExtractBand(0).Linear([255.0 / 64], [0.0]).Cast(Enums.BandFormat.Uchar);
        using var noise = Image.Gaussnoise(64, 64, sigma: 60, mean: 128, seed: 5).Cast(Enums.BandFormat.Uchar);
        Assert.True(Detail(TestImages.Save(grad, _dir, "g.png")) >= 0.02);
        Assert.True(Detail(TestImages.Save(noise, _dir, "n.png")) >= 0.02);
    }

    private static Image Rgb3(Image grey) => grey.Bandjoin([grey, grey]).Copy(interpretation: Enums.Interpretation.Srgb);

    [Fact]
    public void Transparent_areas_are_flattened_onto_white_whatever_the_hidden_colour()
    {
        using var grey = PHashImages.Photo(64, 64, 7);
        using var rgb = Rgb3(grey);
        using var left = Image.Xyz(64, 64).ExtractBand(0).RelationalConst(Enums.OperationRelational.Less, [32.0]);   // 255 where x < 32
        using var blackUnder = left.Ifthenelse(new double[] { 0, 0, 0 }, rgb);
        using var whiteUnder = left.Ifthenelse(new double[] { 255, 255, 255 }, rgb);
        using var alpha = left.Invert();                                                                           // transparent on the left
        using var transparent = blackUnder.Bandjoin(alpha);

        var t = Hash(TestImages.Save(transparent, _dir, "t.png"));
        var w = Hash(TestImages.Save(whiteUnder, _dir, "w.png"));
        var k = Hash(TestImages.Save(blackUnder, _dir, "k.png"));
        Assert.Equal(w, t);
        Assert.NotEqual(k, t);
    }

    [Fact]
    public void Exif_orientation_is_applied()
    {
        using var grey = PHashImages.Photo(96, 64, 11);
        using var rgb = Rgb3(grey);
        using var tagged = rgb.Mutate(m => m.Set(GValue.GIntType, "orientation", 6));
        using var rotated = rgb.Rot(Enums.Angle.D90);
        var a = TestImages.Save(tagged, _dir, "o6.png");
        var b = TestImages.Save(rotated, _dir, "r90.png");
        var c = TestImages.Save(rgb, _dir, "o1.png");
        Assert.Equal(Hash(b), Hash(a));
        Assert.True(D(Hash(c), Hash(a)) > 8);
    }

    [Fact]
    public void Animated_gif_uses_the_first_frame()
    {
        using var f1 = Rgb3(PHashImages.Photo(32, 32, 21));
        using var f2 = Rgb3(PHashImages.Photo(32, 32, 22));
        using var stacked = Image.Arrayjoin([f1, f2], across: 1);
        using var anim = stacked.Mutate(m => { m.Set(GValue.GIntType, "page-height", 32); m.Set(GValue.ArrayIntType, "delay", new[] { 100, 100 }); });
        var gif = TestImages.Save(anim, _dir, "anim.gif");
        var first = TestImages.Save(f1, _dir, "first.gif");
        var second = TestImages.Save(f2, _dir, "second.gif");
        Assert.Equal(Hash(first), Hash(gif));
        Assert.NotEqual(Hash(second), Hash(gif));
    }

    [Fact]
    public void Cmyk_jpeg_hashes_like_the_equivalent_grey_image()
    {
        using var grey = PHashImages.Photo(128, 128, 31);
        using var k = grey.Invert();
        using var zero = Image.Black(128, 128).Cast(Enums.BandFormat.Uchar);
        using var cmyk = zero.Bandjoin([zero, zero, k]).Copy(interpretation: Enums.Interpretation.Cmyk);
        var path = Path.Combine(_dir, "cmyk.jpg");
        cmyk.Jpegsave(path, q: 95);
        var png = TestImages.Save(grey, _dir, "grey.png");
        var r = PHashReader.Compute(path);
        Assert.NotNull(r);
        Assert.True(r.Value.Detail >= 0.02);
        Assert.InRange(D(r.Value.Hash, Hash(png)), 0, 8);
    }

    [Fact]
    public void Sixteen_bit_png_matches_its_eight_bit_twin()
    {
        using var grey = PHashImages.Photo(128, 128, 41);
        using var wide = grey.Linear([257.0], [0.0]).Cast(Enums.BandFormat.Ushort).Copy(interpretation: Enums.Interpretation.Grey16);
        var p16 = TestImages.Save(wide, _dir, "g16.png");
        var p8 = TestImages.Save(grey, _dir, "g8.png");
        var r = PHashReader.Compute(p16);
        Assert.NotNull(r);
        Assert.True(r.Value.Detail >= 0.02);
        Assert.InRange(D(r.Value.Hash, Hash(p8)), 0, 2);
    }

    [Fact]
    public void Sixteen_bit_rgb_png_matches_its_eight_bit_twin()
    {
        using var grey = PHashImages.Photo(128, 128, 42);
        using var rgb8 = Rgb3(grey);
        using var rgb16 = rgb8.Linear([257.0], [0.0]).Cast(Enums.BandFormat.Ushort).Copy(interpretation: Enums.Interpretation.Rgb16);
        var r = PHashReader.Compute(TestImages.Save(rgb16, _dir, "c16.png"));
        Assert.NotNull(r);
        Assert.InRange(D(r.Value.Hash, Hash(TestImages.Save(rgb8, _dir, "c8.png"))), 0, 2);
    }

    [Fact]
    public void Float_images_have_no_phash()
    {
        using var grey = PHashImages.Photo(64, 64, 51);
        using var f = grey.Cast(Enums.BandFormat.Float).Copy(interpretation: Enums.Interpretation.Bw);
        var path = Path.Combine(_dir, "f.tif");
        f.Tiffsave(path);
        Assert.Null(PHashReader.Compute(path));
    }

    [Fact]
    public void Truncated_files_fail_loudly()
    {
        using var grey = PHashImages.Photo(128, 128, 61);
        var path = TestImages.Save(grey, _dir, "full.png");
        var bytes = File.ReadAllBytes(path);
        var cut = Path.Combine(_dir, "cut.png");
        File.WriteAllBytes(cut, bytes.AsSpan(0, bytes.Length / 2).ToArray());
        Assert.Throws<VipsException>(() => PHashReader.Compute(cut));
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
    public void Second_known_answer_pins_dct_scaling_and_the_median()
    {
        // Pseudo-random block (LCG, seed 19) from an independent numpy reference (script in the task 10 report). The
        // implementation (unnormalised DCT, median of the 63 AC terms) gives 0x3BC72CCA0FB3014F; an orthonormal DCT gives
        // 0x3BC76CCA0FB3014D, and the upper-middle median of all 64 terms (DC included) gives 0x3BC72CCA0FB3014D.
        var grey = new byte[1024];
        long state = 19;
        for (var i = 0; i < 1024; i++)
        {
            state = (state * 1103515245 + 12345) & 0x7fffffff;
            grey[i] = (byte)((state >> 16) & 255);
        }

        var r = PHash.Compute(grey);
        Assert.Equal(0x3BC72CCA0FB3014FUL, r.Hash);
        Assert.Equal(1.5147, r.Detail, 4);
    }

    [Fact]
    public void Wrong_buffer_size_is_rejected() =>
        Assert.Throws<ArgumentException>(() => PHash.Compute(new byte[10]));
}
