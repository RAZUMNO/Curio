using System.Buffers.Binary;

namespace Curio.Media.Imaging;

/// <summary>
/// The picture size a BMP, JPEG XL, HEIC or AVIF file's own header claims, read in managed, bounds-checked code before
/// ffprobe or ffmpeg see the file (final review K-2): it decides whether they run at all, sizes their pixel cap and their
/// gate lease, and gives the size of a file over the pixel limit, which is not decoded. The claim only bounds: a file that
/// holds a larger picture than it claims is stopped by <c>-max_pixels</c>.
/// </summary>
internal static class FallbackHeader
{
    /// <summary>The largest HEIF <c>meta</c> or <c>moov</c> box read.</summary>
    private const int MaxBoxBytes = 4 << 20;

    /// <summary>Top-level boxes looked at.</summary>
    private const int MaxBoxes = 256;

    /// <summary>
    /// The claimed size of <paramref name="path"/>, sniffed as <paramref name="sniffedExt"/>, as displayed where the header
    /// says it is turned; null when it cannot be read (an unreadable or unusual header, another type, or a HEIF with a video
    /// track, whose size this does not follow).
    /// </summary>
    public static (int Width, int Height)? Read(string path, string sniffedExt)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096);
            return sniffedExt switch
            {
                "bmp" => Bmp(stream),
                "jxl" => Jxl(stream),
                "heic" or "avif" => Heif(stream),
                _ => null,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static (int, int)? Size(long width, long height) =>
        width is > 0 and <= int.MaxValue && height is > 0 and <= int.MaxValue ? ((int)width, (int)height) : null;

    private static (int, int)? Bmp(Stream stream)
    {
        Span<byte> b = stackalloc byte[26];
        if (stream.ReadAtLeast(b, b.Length, throwOnEndOfStream: false) < b.Length || b[0] != 'B' || b[1] != 'M') return null;
        var header = BinaryPrimitives.ReadUInt32LittleEndian(b[14..]);
        if (header == 12) return Size(BinaryPrimitives.ReadUInt16LittleEndian(b[18..]), BinaryPrimitives.ReadUInt16LittleEndian(b[20..]));
        if (header < 40) return null;
        // A negative height: rows stored top down.
        return Size(BinaryPrimitives.ReadInt32LittleEndian(b[18..]), Math.Abs((long)BinaryPrimitives.ReadInt32LittleEndian(b[22..])));
    }

    /// <summary>The codestream's SizeHeader and orientation, bare or in the <c>jxlc</c> or first <c>jxlp</c> box of a container.</summary>
    private static (int, int)? Jxl(Stream stream)
    {
        Span<byte> b = stackalloc byte[32];
        var n = stream.ReadAtLeast(b, 2, throwOnEndOfStream: false);
        if (n < 2) return null;
        if (b[0] != 0xFF || b[1] != 0x0A)
        {
            stream.Position = 0;
            var found = false;
            foreach (var (type, start, length) in Boxes(stream, 0, stream.Length))
            {
                if (type is not ("jxlc" or "jxlp")) continue;
                stream.Position = start + (type == "jxlp" ? 4 : 0);
                found = length >= 2;
                break;
            }

            if (!found || stream.ReadAtLeast(b[..2], 2, throwOnEndOfStream: false) < 2 || b[0] != 0xFF || b[1] != 0x0A) return null;
        }
        else
        {
            stream.Position = 2;
        }

        b.Clear();
        stream.ReadAtLeast(b, b.Length, throwOnEndOfStream: false);
        var bits = new Bits(b);
        var small = bits.Take(1) == 1;
        long height = small ? (bits.Take(5) + 1) * 8 : bits.Dimension();
        var ratio = bits.Take(3);
        var width = ratio switch
        {
            0 => small ? (bits.Take(5) + 1) * 8 : bits.Dimension(),
            1 => height,
            2 => height * 12 / 10,
            3 => height * 4 / 3,
            4 => height * 3 / 2,
            5 => height * 16 / 9,
            6 => height * 5 / 4,
            _ => height * 2,
        };
        // ImageMetadata: all_default, else extra_fields, then the orientation; 5 to 8 turn the picture a quarter.
        if (bits.Take(1) == 0 && bits.Take(1) == 1 && bits.Take(3) + 1 >= 5) (width, height) = (height, width);
        return Size(width, height);
    }

    /// <summary>The bits of a JPEG XL codestream, least significant first.</summary>
    private ref struct Bits(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _at;

        public long Take(int count)
        {
            long value = 0;
            for (var k = 0; k < count; k++, _at++)
            {
                if (_at >> 3 < _bytes.Length) value |= (long)(_bytes[_at >> 3] >> (_at & 7) & 1) << k;
            }

            return value;
        }

        public long Dimension() => 1 + Take(Take(2) switch { 0 => 9, 1 => 13, 2 => 18, _ => 30 });
    }

    /// <summary>
    /// The largest <c>ispe</c> of the file's item properties (the primary picture, or a grid's output; its tiles and
    /// thumbnails are smaller), turned when an <c>irot</c> turns by a quarter.
    /// </summary>
    private static (int, int)? Heif(Stream stream)
    {
        (long Width, long Height) largest = (0, 0);
        var turned = false;
        foreach (var (type, start, length) in Boxes(stream, 0, stream.Length))
        {
            if (type == "moov") return null;
            if (type != "meta") continue;
            if (length is < 4 or > MaxBoxBytes) break;
            var meta = new byte[length];
            stream.Position = start;
            stream.ReadExactly(meta);
            using var inner = new MemoryStream(meta);
            foreach (var (t1, s1, l1) in Boxes(inner, 4, meta.Length))   // a full box: version and flags first
            {
                if (t1 != "iprp") continue;
                foreach (var (t2, s2, l2) in Boxes(inner, s1, s1 + l1))
                {
                    if (t2 != "ipco") continue;
                    foreach (var (t3, s3, l3) in Boxes(inner, s2, s2 + l2, int.MaxValue))
                    {
                        if (t3 == "ispe" && l3 >= 12)
                        {
                            long w = BinaryPrimitives.ReadUInt32BigEndian(meta.AsSpan((int)s3 + 4));
                            long h = BinaryPrimitives.ReadUInt32BigEndian(meta.AsSpan((int)s3 + 8));
                            if (w * (double)h > largest.Width * (double)largest.Height) largest = (w, h);
                        }
                        else if (t3 == "irot" && l3 >= 1)
                        {
                            turned |= (meta[(int)s3] & 1) == 1;
                        }
                    }
                }
            }

            break;   // a file has one; many large ones would each be read
        }

        return turned ? Size(largest.Height, largest.Width) : Size(largest.Width, largest.Height);
    }

    /// <summary>The ISO boxes between <paramref name="from"/> and <paramref name="to"/>: type, where the content starts, its length.</summary>
    private static IEnumerable<(string Type, long Start, long Length)> Boxes(Stream stream, long from, long to, int most = MaxBoxes)
    {
        var header = new byte[16];
        for (var at = from; at + 8 <= to && most-- > 0;)
        {
            stream.Position = at;
            if (stream.ReadAtLeast(header.AsSpan(0, 8), 8, throwOnEndOfStream: false) < 8) yield break;
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = System.Text.Encoding.Latin1.GetString(header, 4, 4);
            var content = 8L;
            if (size == 1)
            {
                if (at + 16 > to || stream.ReadAtLeast(header.AsSpan(8, 8), 8, throwOnEndOfStream: false) < 8) yield break;
                size = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(8));
                content = 16;
            }
            else if (size == 0)
            {
                size = to - at;
            }

            if (size < content || size > to - at) yield break;
            yield return (type, at + content, size - content);
            at += size;
        }
    }
}
