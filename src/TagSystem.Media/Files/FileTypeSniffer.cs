using System.Text;
using TagSystem.Core.Import;

namespace TagSystem.Media.Files;

/// <summary>Magic-byte sniffing (spec §5 step 3). Extensions never decide the type; malformed input returns null.</summary>
public sealed class FileTypeSniffer : IFileTypeSniffer
{
    public FileType? Sniff(ReadOnlySpan<byte> h)
    {
        static bool At(ReadOnlySpan<byte> s, int off, ReadOnlySpan<byte> sig) => s.Length >= off + sig.Length && s.Slice(off, sig.Length).SequenceEqual(sig);

        if (At(h, 0, [0xFF, 0xD8, 0xFF])) return new("image/jpeg", "jpg", MediaKind.Image);
        if (At(h, 0, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return new("image/png", "png", MediaKind.Image);
        if (At(h, 0, "GIF87a"u8) || At(h, 0, "GIF89a"u8)) return new("image/gif", "gif", MediaKind.Image);
        if (At(h, 0, "RIFF"u8) && At(h, 8, "WEBP"u8)) return new("image/webp", "webp", MediaKind.Image);
        if (At(h, 0, "RIFF"u8) && At(h, 8, "AVI "u8)) return new("video/x-msvideo", "avi", MediaKind.Video);
        if (At(h, 0, [0xFF, 0x0A]) || At(h, 0, [0, 0, 0, 0x0C, 0x4A, 0x58, 0x4C, 0x20])) return new("image/jxl", "jxl", MediaKind.Image);
        if (At(h, 0, [0x49, 0x49, 0x2A, 0x00]) || At(h, 0, [0x4D, 0x4D, 0x00, 0x2A])) return new("image/tiff", "tiff", MediaKind.Image);
        if (At(h, 0, "BM"u8)) return new("image/bmp", "bmp", MediaKind.Image);
        if (At(h, 0, [0x1A, 0x45, 0xDF, 0xA3]))
        {
            return h.IndexOf("webm"u8) >= 0 ? new("video/webm", "webm", MediaKind.Video) : new("video/x-matroska", "mkv", MediaKind.Video);
        }

        if (At(h, 4, "ftyp"u8) && h.Length >= 12)
        {
            var brand = Encoding.ASCII.GetString(h.Slice(8, 4));
            return brand switch
            {
                "avif" or "avis" => new("image/avif", "avif", MediaKind.Image),
                "heic" or "heix" or "mif1" or "msf1" or "heim" or "heis" => new("image/heic", "heic", MediaKind.Image),
                "qt  " => new("video/quicktime", "mov", MediaKind.Video),
                _ => new("video/mp4", "mp4", MediaKind.Video),
            };
        }

        return LooksLikeSvg(h) ? new("image/svg+xml", "svg", MediaKind.Vector) : null;
    }

    /// <summary>True when the first element is <c>&lt;svg</c> (spec §7.6). Skips BOM, whitespace, PI, comments, doctype.</summary>
    internal static bool LooksLikeSvg(ReadOnlySpan<byte> h)
    {
        if (h.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) h = h[3..];
        while (true)
        {
            h = h.TrimStart(" \t\r\n"u8);
            if (h.StartsWith("<?"u8)) { var end = h.IndexOf("?>"u8); if (end < 0) return false; h = h[(end + 2)..]; continue; }
            if (h.StartsWith("<!--"u8)) { var end = h.IndexOf("-->"u8); if (end < 0) return false; h = h[(end + 3)..]; continue; }
            if (h.StartsWith("<!DOCTYPE"u8)) { var end = h.IndexOf((byte)'>'); if (end < 0) return false; h = h[(end + 1)..]; continue; }
            break;
        }

        return h.Length > 4 && h.StartsWith("<svg"u8) && h[4] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'>' or (byte)'/';
    }
}
