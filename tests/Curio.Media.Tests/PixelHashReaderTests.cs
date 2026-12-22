using NetVips;
using Curio.Media.Imaging;

namespace Curio.Media.Tests;

/// <summary>Runs alone: <see cref="Long_animation_stays_within_coarse_memory_guard"/> measures the whole process's GC heap.</summary>
[Collection(nameof(ProcessMemoryCollection))]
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
    public void Truncated_png_throws_vips_exception()
    {
        using var img = Gradient(256, 256);
        using var rgb = Rgb(img);
        var p = TestImages.Save(rgb, _dir, "t.png");
        var bytes = File.ReadAllBytes(p);
        File.WriteAllBytes(p, bytes[..(bytes.Length / 2)]);
        var header = ImageProbe.Read(p);   // the header is intact
        Assert.Throws<VipsException>(() => PixelHashReader.Compute(p, header, 268_000_000, 2_000_000_000));
    }

    // Documented limitation (PixelHashReader summary): nsgif does not report truncation, so a cut-off GIF hashes as
    // whatever it decodes. If libvips starts reporting it, this test fails and the summary needs updating.
    [Fact]
    public void Truncated_gif_is_not_detected()
    {
        var p = Gif("tg.gif", 100, frames: 3, size: 64);
        var bytes = File.ReadAllBytes(p);
        File.WriteAllBytes(p, bytes[..(bytes.Length * 9 / 10)]);
        Assert.NotNull(Hash(p));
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
    public void Cmyk_tiff_is_hashed_as_cmyk()
    {
        using var img = Gradient(8, 8);
        using var bands = img.Bandjoin(img, img, img);
        using var cmyk = bands.Copy(interpretation: Enums.Interpretation.Cmyk);
        using var srgb = cmyk.Colourspace(Enums.Interpretation.Srgb);
        using var rgba = bands.Copy(interpretation: Enums.Interpretation.Srgb);   // same bytes; 4th band (< 255) is a kept alpha
        var k = Hash(TestImages.Save(cmyk, _dir, "k.tif"));
        Assert.NotNull(k);
        Assert.NotEqual(Hash(TestImages.Save(srgb, _dir, "k-srgb.png")), k);
        Assert.NotEqual(Hash(TestImages.Save(rgba, _dir, "rgba.png")), k);
    }

    [Fact]
    public void Cmyk_with_opaque_alpha_matches_cmyk()
    {
        using var img = Gradient(8, 8);
        using var cmyk = img.Bandjoin(img, img, img).Copy(interpretation: Enums.Interpretation.Cmyk);
        using var cmyka = cmyk.Bandjoin(255).Copy(interpretation: Enums.Interpretation.Cmyk);
        Assert.Equal(Hash(TestImages.Save(cmyk, _dir, "k.tif")), Hash(TestImages.Save(cmyka, _dir, "ka.tif")));
    }

    // I2: only RGB(A) and CMYK(A) are hashed; extra channels would pass as "4 colour bands + alpha".
    [Fact]
    public void Extra_channels_have_no_pixel_hash()
    {
        using var img = Gradient(8, 8);
        using var rgb = Rgb(img);
        using var five = rgb.Bandjoin(img, img);   // sRGB + 2 extra bands
        Assert.Null(Hash(TestImages.Save(five, _dir, "five.tif")));
    }

    // I3: casting float, signed or non-RGB colour spaces to ushort made different images collide; they get no hash.
    [Theory]
    [InlineData("scrgb-float")]
    [InlineData("signed-short")]
    [InlineData("lab-float")]
    [InlineData("labs-short")]
    [InlineData("labq-coded")]
    [InlineData("xyz-float")]
    public void Unhashable_formats_and_colour_spaces_have_no_pixel_hash(string kind)
    {
        using var img = Gradient(8, 8);
        using var rgb = Rgb(img);
        using Image odd = kind switch
        {
            "scrgb-float" => rgb.Cast(Enums.BandFormat.Float).Copy(interpretation: Enums.Interpretation.Scrgb),
            "signed-short" => rgb.Linear([1.0], [-100]).Cast(Enums.BandFormat.Short),
            "lab-float" => rgb.Colourspace(Enums.Interpretation.Lab),
            "labs-short" => rgb.Colourspace(Enums.Interpretation.Labs),
            "labq-coded" => rgb.Colourspace(Enums.Interpretation.Labq),
            _ => rgb.Colourspace(Enums.Interpretation.Xyz),
        };
        Assert.Null(Hash(TestImages.Save(odd, _dir, kind + ".tif")));
    }

    [Fact]
    public void Grey16_and_expanded_rgb16_match()
    {
        using var grey = Gradient(16, 8);
        using var g16 = grey.Cast(Enums.BandFormat.Ushort).Linear([257.0], [0]).Cast(Enums.BandFormat.Ushort).Copy(interpretation: Enums.Interpretation.Grey16);
        using var rgb16 = g16.Bandjoin(g16, g16).Copy(interpretation: Enums.Interpretation.Rgb16);
        Assert.Equal(Hash(TestImages.Save(g16, _dir, "g16.png")), Hash(TestImages.Save(rgb16, _dir, "rgb16.png")));
    }

    // I4: pages without delays are a still described by its first page, not a broken animation. Final review D1: a hash of
    // the first page alone would make files that differ on a later page the same pixels, so such a still has none.
    [Fact]
    public void Multi_page_tiff_is_a_still_without_a_pixel_hash()
    {
        using var img = Gradient(16, 8);
        using var first = Rgb(img);
        using var second = first.Invert();
        using var stacked = Image.Arrayjoin([first, second], across: 1);
        using var pages = stacked.Mutate(m => m.Set(GValue.GIntType, "page-height", 8));
        var two = TestImages.Save(pages, _dir, "two.tif");
        var h = ImageProbe.Read(two);
        Assert.Equal((16, 8, 1, 2, false), (h.Width, h.Height, h.Frames, h.PageCount, h.IsAnimated));
        Assert.Empty(h.DelaysMs);
        Assert.NotNull(Hash(TestImages.Save(first, _dir, "one.tif")));
        Assert.Null(Hash(two));
    }

    private string Webp(string name, Image[] frames, int orientation)
    {
        using var stacked = Image.Arrayjoin(frames, across: 1);
        var delays = new int[frames.Length];
        Array.Fill(delays, 100);
        using var anim = stacked.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", frames[0].Height);
            m.Set(GValue.ArrayIntType, "delay", delays);
            m.Set(GValue.GIntType, "orientation", orientation);
        });
        var path = Path.Combine(_dir, name);
        anim.Webpsave(path, lossless: true);
        return path;
    }

    private byte[] PngBytes(Image img)
    {
        var p = TestImages.Save(img, _dir, $"part{Guid.NewGuid():N}.png");
        return File.ReadAllBytes(p);
    }

    // Final review D4 (round 2): libvips reads only the default image of an APNG (one page, not animated), so two APNGs
    // that differ only after their first frame would be the same pixels. An APNG (acTL before the first IDAT) gets no
    // pixel hash, as a multi-page still; a plain PNG keeps its own.
    [Fact]
    public void Apng_is_probed_as_one_and_gets_no_pixel_hash()
    {
        using var first = Rgb(Gradient(16, 8));
        using var second = first.Invert();
        var plain = TestImages.Save(first, _dir, "plain.png");
        var apng = Path.Combine(_dir, "anim.png");
        File.WriteAllBytes(apng, PngFiles.Apng(PngBytes(first), PngBytes(second)));

        var h = ImageProbe.Read(apng);
        Assert.Equal(("pngload", 16, 8, 1, 1, false, true), (h.Loader, h.Width, h.Height, h.Frames, h.PageCount, h.IsAnimated, h.MayBeApng));
        Assert.Null(Hash(apng));
        Assert.False(ImageProbe.Read(plain).MayBeApng);
        Assert.NotNull(Hash(plain));
    }

    /// <summary>A PNG's chunks as written by <see cref="PngFiles.Chunk"/>, then cut to <paramref name="keep"/> bytes.</summary>
    private string ChunkStream(string name, int keep, params (string Type, byte[] Data)[] chunks)
    {
        using var s = new MemoryStream();
        s.Write(PngFiles.Signature);
        foreach (var (type, data) in chunks) PngFiles.Chunk(s, type, data);
        var bytes = s.ToArray();
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes[..Math.Min(keep, bytes.Length)]);
        return path;
    }

    // The frame count is what acTL claims, never more than the file could hold; anything that cannot be trusted is null.
    [Fact]
    public void Apng_frame_count_comes_from_a_valid_actl_before_the_image_data()
    {
        byte[] ihdr = [0, 0, 0, 16, 0, 0, 0, 8, 8, 2, 0, 0, 0];
        static byte[] Actl(uint frames) => [(byte)(frames >> 24), (byte)(frames >> 16), (byte)(frames >> 8), (byte)frames, 0, 0, 0, 0];
        const int all = int.MaxValue;
        int? Count(string name, params (string, byte[])[] chunks) => ImageProbe.ApngFrames(ChunkStream(name, all, chunks));

        Assert.Equal(3, Count("three", ("IHDR", ihdr), ("acTL", Actl(3)), ("IDAT", new byte[500]), ("IEND", [])));
        Assert.Null(Count("plain", ("IHDR", ihdr), ("IDAT", [1, 2]), ("IEND", [])));
        Assert.Null(Count("late", ("IHDR", ihdr), ("IDAT", [1, 2]), ("acTL", Actl(3)), ("IEND", [])));
        Assert.Null(Count("zero", ("IHDR", ihdr), ("acTL", Actl(0)), ("IDAT", [1, 2])));
        Assert.Null(Count("over-the-spec", ("IHDR", ihdr), ("acTL", Actl(0x80000000u)), ("IDAT", [1, 2])));
        Assert.Null(Count("short-actl", ("IHDR", ihdr), ("acTL", [0, 0, 0, 3]), ("IDAT", [1, 2])));
        Assert.Null(Count("no-image", ("IHDR", ihdr), ("tEXt", [1])));
        Assert.Null(ImageProbe.ApngFrames(ChunkStream("cut-actl", 8 + 25 + 12, ("IHDR", ihdr), ("acTL", Actl(3)), ("IDAT", [1, 2]))));
        Assert.Null(ImageProbe.ApngFrames(Path.Combine(_dir, "gone.png")));
        // A count no file of this size can hold (each frame takes an fcTL chunk and data): bounded by the size.
        var claimed = ChunkStream("huge-count", all, ("IHDR", ihdr), ("acTL", Actl(int.MaxValue)), ("IDAT", new byte[1000]));
        Assert.Equal((int)(new FileInfo(claimed).Length / 38), ImageProbe.ApngFrames(claimed));

        // An acTL whose length lies.
        var bytes = File.ReadAllBytes(ChunkStream("lies", all, ("IHDR", ihdr), ("acTL", Actl(3)), ("IDAT", [1, 2])));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8 + 25), 0x00100000u);
        var lying = Path.Combine(_dir, "lying.png");
        File.WriteAllBytes(lying, bytes);
        Assert.Null(ImageProbe.ApngFrames(lying));
    }

    // The APNG check walks chunk headers from the file, trusting no length beyond the file. When it cannot reach the
    // first IDAT (cut short, a length past the end, not a PNG), it cannot rule out an acTL, so it answers "may be".
    [Fact]
    public void Png_chunk_walk_never_throws_and_answers_may_be_when_it_cannot_reach_the_image_data()
    {
        byte[] ihdr = [0, 0, 0, 16, 0, 0, 0, 8, 8, 2, 0, 0, 0];
        byte[] actl = [0, 0, 0, 2, 0, 0, 0, 0];
        const int all = int.MaxValue;
        Assert.False(ImageProbe.MayBeApng(ChunkStream("plain", all, ("IHDR", ihdr), ("tEXt", new byte[5000]), ("IDAT", [1, 2]), ("IEND", []))));
        Assert.False(ImageProbe.MayBeApng(ChunkStream("late", all, ("IHDR", ihdr), ("IDAT", [1, 2]), ("acTL", actl), ("IEND", []))));
        Assert.True(ImageProbe.MayBeApng(ChunkStream("apng", all, ("IHDR", ihdr), ("iCCP", new byte[5000]), ("acTL", actl), ("IDAT", [1, 2]))));
        Assert.True(ImageProbe.MayBeApng(ChunkStream("cut-header", 8 + 25 + 6, ("IHDR", ihdr), ("IDAT", [1, 2]))));
        Assert.True(ImageProbe.MayBeApng(ChunkStream("cut-data", 8 + 25 + 1000, ("IHDR", ihdr), ("tEXt", new byte[5000]), ("IDAT", [1, 2]))));
        Assert.True(ImageProbe.MayBeApng(ChunkStream("signature-only", 8, ("IHDR", ihdr))));
        Assert.True(ImageProbe.MayBeApng(ChunkStream("empty", 0, ("IHDR", ihdr))));

        // A length past the end of the file, and one with the top bit set (PNG lengths stop at 2^31 - 1).
        var huge = File.ReadAllBytes(ChunkStream("huge", all, ("IHDR", ihdr), ("tEXt", [1]), ("IDAT", [1, 2])));
        foreach (var (name, length) in new[] { ("past-end", 0x00100000u), ("top-bit", 0xFFFFFFF0u) })
        {
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(8 + 25), length);
            var p = Path.Combine(_dir, name);
            File.WriteAllBytes(p, huge);
            Assert.True(ImageProbe.MayBeApng(p), name);
        }

        using var gif = Gradient(4, 4);
        Assert.True(ImageProbe.MayBeApng(TestImages.Save(gif, _dir, "not-a-png.gif")));
    }

    // I5: EXIF orientation applies to every frame of an animation (spec 6.1 "after EXIF orientation"). GIF carries no
    // EXIF, so the fixture is an animated lossless WebP, whose orientation libvips reads.
    [Fact]
    public void Animation_orientation_is_applied_per_frame()
    {
        using var img = Gradient(16, 8);
        using var a = Rgb(img);
        using var b = a.Invert();
        using var ra = a.Rot(Enums.Angle.D90);
        using var rb = b.Rot(Enums.Angle.D90);
        var tagged = Webp("o6.webp", [a, b], 6);
        var rotated = Webp("r.webp", [ra, rb], 1);
        var plain = Webp("p.webp", [a, b], 1);
        var header = ImageProbe.Read(tagged);
        Assert.Equal((6, 2, true), (header.Orientation, header.Frames, header.IsAnimated));
        Assert.Equal(Hash(rotated), Hash(tagged));
        Assert.NotEqual(Hash(plain), Hash(tagged));
    }

    [Fact]
    public void Animation_orientation_with_multi_strip_frames()
    {
        using var img = Gradient(40, 100);   // 100-row frames: two strips each before rotation
        using var a = Rgb(img);
        using var b = a.Invert();
        using var ra = a.Rot(Enums.Angle.D270);
        using var rb = b.Rot(Enums.Angle.D270);
        Assert.Equal(Hash(Webp("r8.webp", [ra, rb, ra], 1)), Hash(Webp("o8.webp", [a, b, a], 8)));
    }

    // M1: orientation-1 stills and animations stream in strips of at most 64 rows.
    [Fact]
    public void Strips_never_exceed_64_rows()
    {
        using var img = Gradient(50, 200);
        using var rgb = Rgb(img);
        var still = TestImages.Save(rgb, _dir, "s.png");
        var anim = Gif("a3.gif", 100, frames: 3, size: 100);
        foreach (var (path, width, rows) in new[] { (still, 50, 200), (anim, 100, 300) })
        {
            var strips = Fetches(path);
            Assert.True(strips.Count > 1, path);
            Assert.All(strips, s => Assert.Equal(width, s.Width));
            Assert.All(strips, s => Assert.InRange(s.Rows, 1, 64));
            Assert.Equal(rows, strips.Sum(s => s.Rows));
        }
    }

    // Final review D2-a (round 2): a fetch copies its rows out of libvips into a new managed array, so a strip of 64
    // full-width rows grows with the width. Every fetch stays within 1 MiB: fewer rows for a wide image, and a row wider
    // than 1 MiB in pieces, left to right, so the hash still sees the rows in order.
    [Theory]
    [InlineData(20_000, 70, 3)]     // 60,000-byte rows: 17 rows per fetch
    [InlineData(140_000, 3, 8)]     // 16-bit RGBA, 1,120,000-byte rows: each row in two pieces
    public void Fetches_stay_within_1_MiB_and_hash_the_rows_in_order(int width, int height, int pixelBytes)
    {
        using var grey = Image.Gaussnoise(width, height, seed: 4).Cast(Enums.BandFormat.Uchar);
        using var rgb = Rgb(grey);
        using var image = pixelBytes == 3
            ? rgb.Copy()
            : rgb.Bandjoin(grey).Cast(Enums.BandFormat.Ushort).Linear([257.0], [0]).Cast(Enums.BandFormat.Ushort)
                .Copy(interpretation: Enums.Interpretation.Rgb16);
        var p = TestImages.Save(image, _dir, $"wide{width}.png");

        var fetches = Fetches(p);
        Assert.All(fetches, f => Assert.InRange((long)f.Width * f.Rows * pixelBytes, 1, 1 << 20));
        Assert.Equal((long)width * height, fetches.Sum(f => (long)f.Width * f.Rows));

        // The same pixels fed in one piece give the same hash.
        using var decoded = Image.NewFromFile(p);
        using var whole = new PixelHasher(width, height, 1, [], pixelBytes == 3 ? 8 : 16, 3, hasAlpha: pixelBytes == 8);
        whole.AppendRows(pixelBytes == 3
            ? decoded.WriteToMemory<byte>()
            : System.Runtime.InteropServices.MemoryMarshal.AsBytes(decoded.WriteToMemory<ushort>().AsSpan()));
        Assert.Equal(whole.Finish([]).ToHex(), Hash(p));
    }

    /// <summary>The (width, rows) of every piece the pixel hash fetched while hashing <paramref name="path"/>.</summary>
    private static List<(int Width, int Rows)> Fetches(string path)
    {
        var fetches = new List<(int Width, int Rows)>();
        PixelHashReader.FetchObserver = (w, r) => fetches.Add((w, r));
        try
        {
            Assert.NotNull(Hash(path));
        }
        finally
        {
            PixelHashReader.FetchObserver = null;
        }

        return fetches;
    }

    // M5: Compute re-checks the caller's header against the reopened file.
    [Fact]
    public void Header_that_does_not_match_the_file_is_rejected()
    {
        using var img = Gradient(16, 8);
        using var rgb = Rgb(img);
        var p = TestImages.Save(rgb, _dir, "h.png");
        var h = ImageProbe.Read(p);
        Assert.Throws<InvalidDataException>(() => PixelHashReader.Compute(p, h with { Width = 15 }, 268_000_000, 2_000_000_000));
        Assert.Throws<InvalidDataException>(() => PixelHashReader.Compute(p, h with { Height = 9 }, 268_000_000, 2_000_000_000));
        Assert.Throws<InvalidDataException>(() => PixelHashReader.Compute(p, h with { Loader = "tiffload" }, 268_000_000, 2_000_000_000));
        Assert.Throws<InvalidDataException>(() => PixelHashReader.Compute(p, h with { Orientation = 6 }, 268_000_000, 2_000_000_000));

        var gif = Gif("h.gif", 100);
        var g = ImageProbe.Read(gif);
        Assert.Throws<InvalidDataException>(() => PixelHashReader.Compute(gif, g with { Frames = 3, DelaysMs = [100, 100, 100] }, 268_000_000, 2_000_000_000));
    }

    [Fact]
    public void Inconsistent_header_is_an_argument_error()
    {
        var gif = Gif("i.gif", 100);
        var g = ImageProbe.Read(gif);
        Assert.Throws<ArgumentException>(() => PixelHashReader.Compute(gif, g with { Frames = 0 }, 268_000_000, 2_000_000_000));
        Assert.Throws<ArgumentException>(() => PixelHashReader.Compute(gif, g with { IsAnimated = false }, 268_000_000, 2_000_000_000));
        Assert.Throws<ArgumentException>(() => PixelHashReader.Compute(gif, g with { DelaysMs = [100] }, 268_000_000, 2_000_000_000));
    }

    // M7 and I3: the probe reports raw bands and the true sample size, so callers can weight the decode gate.
    [Fact]
    public void Probe_reports_raw_bands_and_true_bit_depth()
    {
        using var img = Gradient(8, 8);
        using var rgb = Rgb(img);
        using var rgba = rgb.Bandjoin(128);
        using var wide = rgb.Cast(Enums.BandFormat.Ushort).Copy(interpretation: Enums.Interpretation.Rgb16);
        using var flt = rgb.Cast(Enums.BandFormat.Float).Copy(interpretation: Enums.Interpretation.Scrgb);
        using var grey = img.Copy(interpretation: Enums.Interpretation.Bw);
        ImageHeader P(Image i, string name) => ImageProbe.Read(TestImages.Save(i, _dir, name));
        Assert.Equal((4, 8), (P(rgba, "rgba.png").Bands, P(rgba, "rgba.png").BitDepth));
        Assert.Equal((1, 8), (P(grey, "grey.png").Bands, P(grey, "grey.png").BitDepth));
        Assert.Equal((3, 16), (P(wide, "wide.png").Bands, P(wide, "wide.png").BitDepth));
        Assert.Equal((3, 32), (P(flt, "flt.tif").Bands, P(flt, "flt.tif").BitDepth));
        Assert.Equal(1, P(rgb, "still.png").PageCount);
        Assert.Equal(2, ImageProbe.Read(Gif("pc.gif", 100)).PageCount);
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
        Assert.True(PixelHashReader.IsLossyLoader("heifload"));
        Assert.True(PixelHashReader.IsLossyLoader("jxlload_source"));
        Assert.False(PixelHashReader.IsLossyLoader("pngload"));
        Assert.False(PixelHashReader.IsLossyLoader("gifload"));
        Assert.False(PixelHashReader.IsLossyLoader("tiffload"));   // JPEG-compressed TIFF included (see the summary)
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

    // I1: a release granting a waiter must not block on that waiter's running cancel callback (which waits for the lock).
    [Fact]
    public async Task Release_racing_cancel_never_deadlocks()
    {
        for (var i = 0; i < 1000; i++)
        {
            var gate = new DecodeMemoryGate(100);
            var holder = await gate.EnterAsync(100, Ct);
            using var cts = new CancellationTokenSource();
            var waiter = gate.EnterAsync(100, cts.Token);
            using var barrier = new Barrier(2);
            // Dedicated threads, so a regression leaves two blocked threads behind instead of starving the pool.
            var release = Task.Factory.StartNew(() => { barrier.SignalAndWait(Ct); holder.Dispose(); }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var cancel = Task.Factory.StartNew(() => { barrier.SignalAndWait(Ct); cts.Cancel(); }, Ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            var both = Task.WhenAll(release, cancel);
            var finished = await Task.WhenAny(both, Task.Delay(TimeSpan.FromSeconds(10), Ct));
            Assert.True(finished == both, $"release and cancel deadlocked at iteration {i}");
            await both;

            // Either outcome is fine, but the waiter is settled and the gate ends up empty.
            Assert.True(waiter.IsCompleted, $"waiter unsettled at iteration {i}");
            if (waiter.IsCompletedSuccessfully) (await waiter).Dispose();
            var probe = gate.EnterAsync(100, Ct);
            Assert.True(probe.IsCompletedSuccessfully, $"gate not empty at iteration {i}");
            (await probe).Dispose();
        }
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

    // M6: a zero or negative weight would enlarge the budget.
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(long.MinValue)]
    public async Task Non_positive_weight_is_rejected(long bytes)
    {
        var gate = new DecodeMemoryGate(100);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => gate.EnterAsync(bytes, Ct));
        using var full = await gate.EnterAsync(100, Ct);
        Assert.False(gate.EnterAsync(1, Ct).IsCompleted);   // the budget did not grow
    }

    [Fact]
    public async Task Huge_weight_does_not_overflow_into_fitting()
    {
        var gate = new DecodeMemoryGate(100);
        using var held = await gate.EnterAsync(10, Ct);
        Assert.False(gate.EnterAsync(long.MaxValue, Ct).IsCompleted);   // 10 + long.MaxValue must not wrap negative
    }
}
