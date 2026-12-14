using System.Buffers.Binary;
using System.Text;
using NetVips;
using TagSystem.Core.Thumbs;
using TagSystem.Media.Imaging;

namespace TagSystem.Media.Tests;

/// <summary>Test media generated with libvips (no binary fixtures except tests/fixtures).</summary>
public static class TestImages
{
    static TestImages() => VipsSetup.EnsureInitialized();

    /// <summary>libvips' built-in sRGB profile, attached by icc_transform with the "srgb" output profile.</summary>
    public static byte[] SrgbProfileBytes()
    {
        using var img = Image.Black(2, 2, bands: 3).Copy(interpretation: Enums.Interpretation.Srgb).Cast(Enums.BandFormat.Uchar);
        using var tagged = img.IccTransform("srgb", inputProfile: "srgb");   // attaches the output profile
        return (byte[])tagged.Get("icc-profile-data");
    }

    /// <summary>The sRGB profile with its primaries replaced by Display P3 (D50-adapted) values.</summary>
    public static byte[] DisplayP3ProfileBytes()
    {
        var p = SrgbProfileBytes();
        WriteXyz(p, "rXYZ", 0.5151, 0.2412, -0.0011);
        WriteXyz(p, "gXYZ", 0.2920, 0.6922, 0.0419);
        WriteXyz(p, "bXYZ", 0.1571, 0.0666, 0.7841);
        return p;
    }

    private static void WriteXyz(byte[] icc, string tag, double x, double y, double z)
    {
        var count = BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(128));
        for (var i = 0; i < count; i++)
        {
            var e = 132 + i * 12;
            if (Encoding.ASCII.GetString(icc, e, 4) != tag) continue;
            var off = BinaryPrimitives.ReadInt32BigEndian(icc.AsSpan(e + 4));
            void W(int at, double v) => BinaryPrimitives.WriteInt32BigEndian(icc.AsSpan(at), (int)Math.Round(v * 65536));
            W(off + 8, x); W(off + 12, y); W(off + 16, z);
        }
    }

    /// <summary>A flat sRGB uchar image with one band per value (3 for RGB, 4 for RGBA).</summary>
    public static Image Solid(int w, int h, params double[] values) =>
        Image.Black(w, h, bands: values.Length).NewFromImage(values).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);

    /// <summary>Decodes a thumbnail, checking that it is WebP of the size it claims.</summary>
    public static Image Webp(EncodedThumb thumb)
    {
        var img = Image.NewFromBuffer(thumb.Data, failOn: Enums.FailOn.Error);
        Assert.Equal("webpload_buffer", img.Get("vips-loader"));
        Assert.Equal((thumb.Width, thumb.Height), (img.Width, img.Height));
        return img;
    }

    public static string Save(Image img, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        img.WriteToFile(path);
        return path;
    }
}
