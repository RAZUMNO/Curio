using System.Buffers.Binary;
using System.Text;

namespace Curio.Media.Tests;

/// <summary>
/// Hand-built PNG files for tests: chunk by chunk, so a test controls what libvips would not write (any width, APNG
/// chunks, broken chunk streams). Also compiled into Curio.Data.Tests.
/// </summary>
public static class PngFiles
{
    public static ReadOnlySpan<byte> Signature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// <summary>
    /// A valid non-interlaced PNG of zero samples (every row filter 0), written row by row, so any width can be built
    /// without libvips holding the image. <paramref name="colourType"/>: 2 = RGB, 6 = RGBA.
    /// </summary>
    public static string ZeroPng(string dir, string name, int width, int height, int bitDepth, int colourType)
    {
        var channels = colourType == 6 ? 4 : 3;
        var path = Path.Combine(dir, name);
        using var file = File.Create(path);
        file.Write(Signature);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = (byte)bitDepth;
        ihdr[9] = (byte)colourType;
        Chunk(file, "IHDR", ihdr);
        using var idat = new MemoryStream();
        using (var z = new System.IO.Compression.ZLibStream(idat, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
        {
            var row = new byte[1 + (long)width * channels * bitDepth / 8];
            for (var y = 0; y < height; y++) z.Write(row);
        }

        Chunk(file, "IDAT", idat.ToArray());
        Chunk(file, "IEND", []);
        return path;
    }

    /// <summary>
    /// An APNG of two frames: the default image (IDAT) is <paramref name="first"/>'s, the second frame (fdAT) carries
    /// <paramref name="second"/>'s image data. Both must be non-interlaced PNGs with the same IHDR.
    /// </summary>
    public static byte[] Apng(byte[] first, byte[] second)
    {
        var a = Chunks(first);
        var b = Chunks(second);
        var ihdr = a.Single(c => c.Type == "IHDR").Data;
        Assert.Equal(ihdr, b.Single(c => c.Type == "IHDR").Data);
        using var s = new MemoryStream();
        s.Write(Signature);
        Chunk(s, "IHDR", ihdr);
        Chunk(s, "acTL", [.. U32(2), .. U32(0)]);   // two frames, loop forever
        Chunk(s, "fcTL", FrameControl(0, ihdr));
        foreach (var c in a.Where(c => c.Type == "IDAT")) Chunk(s, "IDAT", c.Data);
        Chunk(s, "fcTL", FrameControl(1, ihdr));
        Chunk(s, "fdAT", [.. U32(2), .. b.Where(c => c.Type == "IDAT").SelectMany(c => c.Data)]);
        Chunk(s, "IEND", []);
        return s.ToArray();
    }

    /// <summary>Recomputes the CRC of the chunk that starts (at its length field) at <paramref name="at"/>.</summary>
    public static void FixCrc(byte[] png, int at)
    {
        var length = (int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(at));
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(at + 8 + length), Crc32(png.AsSpan(at + 4, 4 + length)));
    }

    /// <summary>fcTL: sequence number, the full width and height at 0,0, 1/10 s, no dispose, source blend.</summary>
    private static byte[] FrameControl(uint sequence, byte[] ihdr) =>
        [.. U32(sequence), .. ihdr[..8], .. U32(0), .. U32(0), 0, 1, 0, 10, 0, 0];

    private static byte[] U32(uint v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(b, v);
        return b;
    }

    /// <summary>The chunks of a well-formed PNG, in file order.</summary>
    public static List<(string Type, byte[] Data)> Chunks(byte[] png)
    {
        Assert.True(png.AsSpan().StartsWith(Signature));
        var chunks = new List<(string, byte[])>();
        for (var at = 8; at < png.Length;)
        {
            var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            chunks.Add((Encoding.ASCII.GetString(png, at + 4, 4), png[(at + 8)..(at + 8 + length)]));
            at += 12 + length;
        }

        return chunks;
    }

    /// <summary>Writes one PNG chunk: length, type, data, CRC-32 of type and data.</summary>
    public static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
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
