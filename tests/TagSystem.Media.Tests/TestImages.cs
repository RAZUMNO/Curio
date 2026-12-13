using System.Buffers.Binary;
using System.Text;
using NetVips;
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

    public static string Save(Image img, string dir, string name)
    {
        var path = Path.Combine(dir, name);
        img.WriteToFile(path);
        return path;
    }

    /// <summary>
    /// A valid non-interlaced PNG of zero samples (every row filter 0), written row by row, so any width can be built
    /// without libvips holding the image. <paramref name="colourType"/>: 2 = RGB, 6 = RGBA.
    /// </summary>
    public static string ZeroPng(string dir, string name, int width, int height, int bitDepth, int colourType)
    {
        var channels = colourType == 6 ? 4 : 3;
        var path = Path.Combine(dir, name);
        using var file = File.Create(path);
        file.Write(PngSignature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = (byte)bitDepth;
        ihdr[9] = (byte)colourType;
        PngChunk(file, "IHDR", ihdr);
        using var idat = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + (long)width * channels * bitDepth / 8];
            for (var y = 0; y < height; y++) z.Write(row);
        }

        PngChunk(file, "IDAT", idat.ToArray());
        PngChunk(file, "IEND", []);
        return path;
    }

    public static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>Writes one PNG chunk: length, type, data, CRC-32 of type and data.</summary>
    public static void PngChunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> word = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
        s.Write(word);
        var typed = new byte[4 + data.Length];
        Encoding.ASCII.GetBytes(type, typed);
        data.CopyTo(typed.AsSpan(4));
        s.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(word, Crc32(typed));
        s.Write(word);
    }

    private static uint Crc32(ReadOnlySpan<byte> bytes)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in bytes)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }

        return ~c;
    }
}
