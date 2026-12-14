using NetVips;
using TagSystem.Core.Thumbs;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

public sealed class ThumbnailEncoderTests
{
    static ThumbnailEncoderTests() => VipsSetup.EnsureInitialized();

    private static Image Flat(int w, int h, params double[] rgb) =>
        Image.Black(w, h, bands: rgb.Length).NewFromImage(rgb).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);

    private static Image Decode(EncodedThumb thumb)
    {
        var img = Image.NewFromBuffer(thumb.Data, failOn: Enums.FailOn.Error);
        Assert.Equal("webpload_buffer", img.Get("vips-loader"));
        Assert.Equal((thumb.Width, thumb.Height), (img.Width, img.Height));
        return img;
    }

    [Fact]
    public void Encodes_webp_with_alpha()
    {
        using var colour = Flat(64, 48, 200, 100, 50);
        using var left = Image.Xyz(64, 48).ExtractBand(0).RelationalConst(Enums.OperationRelational.Less, [32.0]);   // 255 where x < 32
        using var rgba = colour.Bandjoin(left.Invert());                                                                // transparent on the left

        var thumb = ThumbnailEncoder.Encode(rgba);

        using var back = Decode(thumb);
        Assert.Equal((64, 48, 4, Enums.BandFormat.Uchar), (back.Width, back.Height, back.Bands, back.Format));
        Assert.Equal(0, back.Getpoint(8, 24)[3]);
        Assert.Equal(255, back.Getpoint(56, 24)[3]);
        Assert.InRange(back.Getpoint(56, 24)[0], 196, 204);
    }

    [Fact]
    public void Strips_metadata()
    {
        using var colour = Flat(32, 32, 10, 20, 30);
        using var tagged = colour.Mutate(m =>
        {
            m.Set(GValue.BlobType, "icc-profile-data", TestImages.SrgbProfileBytes());
            m.Set(GValue.GIntType, "orientation", 6);
            m.Set(GValue.BlobType, "xmp-data", "<x:xmpmeta xmlns:x='adobe:ns:meta/'/>"u8.ToArray());
        });

        using var back = Decode(ThumbnailEncoder.Encode(tagged));

        Assert.False(back.Contains("icc-profile-data"));
        Assert.False(back.Contains("exif-data"));
        Assert.False(back.Contains("xmp-data"));
        Assert.Equal((32, 32), (back.Width, back.Height));   // orientation is the reader's job, never re-applied here
    }

    [Fact]
    public void Converts_display_p3_to_srgb()
    {
        using var raw = Flat(32, 32, 230, 60, 40);
        using var p3 = raw.Mutate(m => m.Set(GValue.BlobType, "icc-profile-data", TestImages.DisplayP3ProfileBytes()));
        using var expected = p3.IccTransform("srgb", embedded: true, intent: Enums.Intent.Perceptual);
        var want = expected.Getpoint(16, 16);

        using var back = Decode(ThumbnailEncoder.Encode(p3));

        var got = back.Getpoint(16, 16);
        Assert.Equal(3, back.Bands);
        for (var i = 0; i < 3; i++) Assert.InRange(got[i], want[i] - 3, want[i] + 3);
        // The P3 values are not passed through as if they were sRGB: P3 red is redder than sRGB's, so red grows.
        Assert.True(got[0] - 230 > 8, $"red {got[0]} not converted from P3");
    }

    [Fact]
    public void Sixteen_bit_becomes_eight_bit()
    {
        using var black = Image.Black(16, 16, bands: 3).Cast(Enums.BandFormat.Ushort);
        using var wide = black.NewFromImage(32896.0, 65535.0, 0.0).Copy(interpretation: Enums.Interpretation.Rgb16);   // 0.502, 1.0, 0.0
        Assert.Equal(Enums.BandFormat.Ushort, wide.Format);

        using var back = Decode(ThumbnailEncoder.Encode(wide));

        Assert.Equal(Enums.BandFormat.Uchar, back.Format);
        var px = back.Getpoint(8, 8);
        Assert.InRange(px[0], 124, 132);
        Assert.InRange(px[1], 250, 255);
        Assert.InRange(px[2], 0, 4);
    }

    [Fact]
    public void Grey_with_alpha_becomes_srgb_with_alpha()
    {
        using var grey = Image.Black(16, 16).NewFromImage(90.0).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Bw);
        using var top = Image.Xyz(16, 16).ExtractBand(1).RelationalConst(Enums.OperationRelational.Less, [8.0]);   // 255 in the top half
        using var withAlpha = grey.Bandjoin(top.Invert());                                                            // transparent there

        using var back = Decode(ThumbnailEncoder.Encode(withAlpha));

        Assert.Equal(4, back.Bands);   // a fully opaque alpha would be dropped by libwebp; this one is half transparent
        Assert.Equal(0, back.Getpoint(8, 4)[3]);
        Assert.InRange(back.Getpoint(8, 12)[1], 86, 94);
    }

    // A profile lcms cannot use must not lose the thumbnail (or, in the analysis, the hashes read with it).
    [Fact]
    public void Unusable_embedded_profile_is_treated_as_srgb()
    {
        using var colour = Flat(16, 16, 200, 100, 50);
        var junk = TestImages.SrgbProfileBytes();
        junk.AsSpan(128).Fill(0xEE);   // header kept, tag table destroyed
        using var tagged = colour.Mutate(m => m.Set(GValue.BlobType, "icc-profile-data", junk));

        using var back = Decode(ThumbnailEncoder.Encode(tagged));

        Assert.InRange(back.Getpoint(8, 8)[0], 196, 204);
    }

    [Fact]
    public void Lossy_webp_at_quality_80()
    {
        using var grey = Image.Gaussnoise(48, 32, seed: 5).Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey).Copy(interpretation: Enums.Interpretation.Srgb);

        var thumb = ThumbnailEncoder.Encode(rgb);

        Assert.Equal(rgb.WebpsaveBuffer(q: 80, keep: Enums.ForeignKeep.None), thumb.Data);
        Assert.NotEqual(rgb.WebpsaveBuffer(q: 81, keep: Enums.ForeignKeep.None), thumb.Data);
    }
}
