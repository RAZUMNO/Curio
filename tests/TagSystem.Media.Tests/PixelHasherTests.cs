using System.Buffers.Binary;
using System.Security.Cryptography;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public class PixelHasherTests
{
    private static byte[] Rgb() => [10, 20, 30, 40, 50, 60];          // 2x1 RGB
    private static byte[] Rgba(byte a2) => [10, 20, 30, 255, 40, 50, 60, a2];

    private static string H(byte[] rows, bool alpha, int depth = 8, int[]? delays = null)
    {
        var frames = Math.Max(1, delays?.Length ?? 0);
        using var h = new PixelHasher(2, 1, frames, frames == 1 ? [] : delays!, depth, 3, alpha);
        for (var f = 0; f < frames; f++) h.AppendRows(rows);
        return h.Finish([]).ToHex();
    }

    private static string Chunked(byte[] rows, int chunk, int w, int h, int depth, int bands, bool alpha, byte[]? icc = null)
    {
        using var hasher = new PixelHasher(w, h, 1, [], depth, bands, alpha);
        for (var i = 0; i < rows.Length; i += chunk) hasher.AppendRows(rows.AsSpan(i, Math.Min(chunk, rows.Length - i)));
        return hasher.Finish(icc ?? []).ToHex();
    }

    [Fact] public void Opaque_alpha_matches_rgb() => Assert.Equal(H(Rgb(), false), H(Rgba(255), true));
    [Fact] public void Transparent_pixel_differs() => Assert.NotEqual(H(Rgb(), false), H(Rgba(254), true));
    [Fact] public void Delay_changes_hash() => Assert.NotEqual(H(Rgb(), false, delays: [100, 50]), H(Rgb(), false, delays: [100, 51]));
    [Fact] public void Pixel_changes_hash() => Assert.NotEqual(H(Rgb(), false), H([10, 20, 31, 40, 50, 60], false));
    [Fact] public void Bit_depth_changes_hash() => Assert.NotEqual(H(Rgb(), false), H([10, 0, 20, 0, 30, 0, 40, 0, 50, 0, 60, 0], false, 16));

    [Fact]
    public void Standard_srgb_profile_hashes_like_no_profile()
    {
        var srgb = TestImages.SrgbProfileBytes();
        using var a = new PixelHasher(2, 1, 1, [], 8, 3, false);
        a.AppendRows(Rgb());
        using var b = new PixelHasher(2, 1, 1, [], 8, 3, false);
        b.AppendRows(Rgb());
        Assert.Equal(a.Finish([]), b.Finish(srgb));
    }

    [Fact]
    public void Other_profile_changes_hash()
    {
        Assert.NotEqual(Chunked(Rgb(), 6, 2, 1, 8, 3, false), Chunked(Rgb(), 6, 2, 1, 8, 3, false, TestImages.DisplayP3ProfileBytes()));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    public void Chunk_boundaries_do_not_matter_rgba8(int chunk)
    {
        var rows = new byte[4 * 3 * 4];
        for (var i = 0; i < rows.Length; i++) rows[i] = (byte)(i * 7 + 1);
        for (var i = 3; i < rows.Length; i += 4) rows[i] = i == 15 ? (byte)3 : (byte)255;
        Assert.Equal(Chunked(rows, rows.Length, 4, 3, 8, 3, true), Chunked(rows, chunk, 4, 3, 8, 3, true));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    public void Chunk_boundaries_do_not_matter_rgba16_opaque_equals_rgb16(int chunk)
    {
        const int pixels = 6;
        var rgba = new byte[pixels * 8];
        var rgb = new byte[pixels * 6];
        for (var p = 0; p < pixels; p++)
        {
            for (var s = 0; s < 6; s++) rgba[p * 8 + s] = rgb[p * 6 + s] = (byte)(p * 13 + s);
            rgba[p * 8 + 6] = rgba[p * 8 + 7] = 255;
        }

        Assert.Equal(Chunked(rgb, rgb.Length, 3, 2, 16, 3, false), Chunked(rgba, chunk, 3, 2, 16, 3, true));
    }

    [Fact]
    public void Large_opaque_input_spans_scratch_flushes()
    {
        const int w = 300, h = 300;
        var rgba = new byte[w * h * 4];
        var rgb = new byte[w * h * 3];
        for (var p = 0; p < w * h; p++)
        {
            for (var s = 0; s < 3; s++) rgba[p * 4 + s] = rgb[p * 3 + s] = (byte)(p + s * 31);
            rgba[p * 4 + 3] = 255;
        }

        // One append call: 90000 pixels exceed the 64 KiB scratch several times, so the flush path runs.
        Assert.Equal(Chunked(rgb, 1000, w, h, 8, 3, false), Chunked(rgba, rgba.Length, w, h, 8, 3, true));
    }

    [Fact]
    public void Too_much_data_is_rejected()
    {
        using var h = new PixelHasher(2, 1, 1, [], 8, 3, false);
        h.AppendRows(Rgb());
        Assert.Throws<InvalidOperationException>(() => h.AppendRows(new byte[1]));
    }

    [Fact]
    public void Too_little_data_is_rejected_even_mid_pixel()
    {
        using var h = new PixelHasher(2, 1, 1, [], 8, 3, false);
        h.AppendRows(new byte[5]);
        Assert.Throws<InvalidOperationException>(() => h.Finish([]));
    }

    [Fact]
    public void Too_little_data_is_rejected_when_whole_pixel_is_missing()
    {
        using var h = new PixelHasher(2, 1, 1, [], 8, 3, false);
        h.AppendRows(new byte[3]);
        Assert.Throws<InvalidOperationException>(() => h.Finish([]));
    }

    // M2: a 16-bit alpha sample is opaque only when both bytes are 0xFF.
    [Theory]
    [InlineData(0xFF, 0x00)]
    [InlineData(0x00, 0xFF)]
    [InlineData(0xFE, 0xFF)]
    public void Rgba16_with_non_opaque_alpha_differs_from_rgb16(int lo, int hi)
    {
        byte[] rgb = [1, 2, 3, 4, 5, 6];
        byte[] rgba = [1, 2, 3, 4, 5, 6, (byte)lo, (byte)hi];
        using var a = new PixelHasher(1, 1, 1, [], 16, 3, false);
        a.AppendRows(rgb);
        using var b = new PixelHasher(1, 1, 1, [], 16, 3, true);
        b.AppendRows(rgba);
        Assert.NotEqual(a.Finish([]), b.Finish([]));
    }

    // M4: pins the non-sRGB ICC branch (digest = SHA-256 of the profile bytes), computed with Python hashlib.
    [Fact]
    public void Known_answer_unrecognized_profile()
    {
        using var h = new PixelHasher(2, 1, 1, [], 8, 3, false);
        h.AppendRows(Rgb());
        Assert.Equal("5a57f9373866dc0b17e4f1f24afc0120efd4ac0c72cbc35b21b2f1aaa28977bb", h.Finish(new byte[200]).ToHex());
    }

    [Fact]
    public void Constructor_validates_arguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelHasher(0, 1, 1, [], 8, 3, false));
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelHasher(1, 1, 1, [], 12, 3, false));
        Assert.Throws<ArgumentException>(() => new PixelHasher(1, 1, 2, [10], 8, 3, false));
    }

    // I1: the header must be self-delimiting, so every accepted input has one canonical form.
    [Fact]
    public void Animations_need_exactly_one_delay_per_frame()
    {
        Assert.Throws<ArgumentException>(() => new PixelHasher(2, 2, 2, [], 8, 3, true));
        Assert.Throws<ArgumentException>(() => new PixelHasher(2, 2, 2, [8], 8, 3, true));
        Assert.Throws<ArgumentException>(() => new PixelHasher(2, 2, 2, [8, 4, 1], 8, 3, true));
        using var ok = new PixelHasher(2, 2, 2, [8, 4], 8, 3, false);
    }

    [Fact]
    public void Stills_carry_no_delays()
    {
        Assert.Throws<ArgumentException>(() => new PixelHasher(2, 1, 1, [100], 8, 3, false));
        using var ok = new PixelHasher(2, 1, 1, [], 8, 3, false);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void Only_three_or_four_colour_bands_are_accepted(int bands) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new PixelHasher(1, 1, 1, [], 8, bands, false));

    [Fact]
    public void Cmyk_four_band_input_hashes_and_differs_from_rgb_with_same_bytes()
    {
        byte[] bytes = [10, 20, 30, 40, 50, 60, 70, 80, 90, 100, 110, 120];
        using var cmyk = new PixelHasher(3, 1, 1, [], 8, 4, false);   // 3 CMYK pixels
        cmyk.AppendRows(bytes);
        using var rgb = new PixelHasher(4, 1, 1, [], 8, 3, false);    // the same 12 bytes as 4 RGB pixels
        rgb.AppendRows(bytes);
        Assert.NotEqual(rgb.Finish([]).ToHex(), cmyk.Finish([]).ToHex());
    }

    [Fact]
    public void Former_collision_pair_can_no_longer_both_be_built()
    {
        // Formerly both hashed to c8cd0753...8bd61ba9: A = (frames 2, no delays, RGBA), B = (frames 2, delays [8,4], RGB).
        Assert.Throws<ArgumentException>(() => new PixelHasher(2, 2, 2, [], 8, 3, true));
        using var b = new PixelHasher(2, 2, 2, [8, 4], 8, 3, false);
        b.AppendRows(new byte[24]);
        Assert.StartsWith("c8cd0753", b.Finish([]).ToHex()); // B keeps its hash: the layout did not change
    }

    // Known-answer test: pins the persistent byte layout (see the PixelHasher summary).
    // Expected value computed independently with SHA-256 over the documented bytes.
    [Fact]
    public void Known_answer_rgb8_and_rgba16()
    {
        Assert.Equal("30c59d3e5689a6cf80df0d6bd23784a109b50219116f154449064155011842d2", H(Rgb(), false));
        // Two-frame form (stills carry no delays): Python hashlib over the documented layout.
        Assert.Equal("aaebf3e28629c5623fbd3be3931d416eca0874ec1f7d4450b5a1804825d5281d", H(Rgb(), false, delays: [100, 50]));
        using var h = new PixelHasher(1, 1, 1, [], 16, 3, true);
        h.AppendRows([1, 2, 3, 4, 5, 6, 7, 0]);
        Assert.Equal("77751971ac7bf2cecda4a0383debbf3e5d5f372769f99401719ef6736544e1b6", h.Finish([]).ToHex());
    }

    [Fact]
    public void Known_answer_matches_documented_layout()
    {
        // Rebuild the byte sequence by hand from the documented layout.
        var bytes = new List<byte>();
        bytes.AddRange("TSPH1"u8.ToArray());
        foreach (var v in new[] { 2, 1, 2, 100, 50, 8, 3 })
        {
            var le = new byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(le, v);
            bytes.AddRange(le);
        }

        bytes.AddRange(Rgb());
        bytes.AddRange(Rgb());
        bytes.AddRange(new byte[32]);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes.ToArray())), H(Rgb(), false, delays: [100, 50]));
    }
}
