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
        if (At(h, 0, [0x49, 0x49, 0x2B, 0x00]) || At(h, 0, [0x4D, 0x4D, 0x00, 0x2B])) return new("image/tiff", "tiff", MediaKind.Image);
        if (LooksLikeBmp(h)) return new("image/bmp", "bmp", MediaKind.Image);
        if (At(h, 0, [0x1A, 0x45, 0xDF, 0xA3]))
        {
            return EbmlDocType(h).SequenceEqual("webm"u8) ? new("video/webm", "webm", MediaKind.Video) : new("video/x-matroska", "mkv", MediaKind.Video);
        }

        if (At(h, 4, "ftyp"u8))
        {
            return SniffFtyp(h);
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
            if (h.StartsWith("<?"u8)) { var end = h[2..].IndexOf("?>"u8); if (end < 0) return false; h = h[(end + 4)..]; continue; }
            if (h.StartsWith("<!--"u8)) { var end = h[4..].IndexOf("-->"u8); if (end < 0) return false; h = h[(end + 7)..]; continue; }
            if (h.StartsWith("<!DOCTYPE"u8)) { if (!SkipSvgDoctype(ref h)) return false; continue; }
            break;
        }

        return h.Length > 4 && h.StartsWith("<svg"u8) && h[4] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'>' or (byte)'/';
    }

    /// <summary>Skips <c>&lt;!DOCTYPE svg ...&gt;</c> including an internal subset; false for any other doctype or an unterminated one.</summary>
    private static bool SkipSvgDoctype(ref ReadOnlySpan<byte> h)
    {
        var rest = h[9..];
        if (rest.IsEmpty || !IsXmlSpace(rest[0])) return false;
        rest = rest.TrimStart(" \t\r\n"u8);
        if (!rest.StartsWith("svg"u8) || rest.Length < 4 || !(IsXmlSpace(rest[3]) || rest[3] is (byte)'>' or (byte)'[')) return false;
        rest = rest[3..];
        var stop = rest.IndexOfAny((byte)'>', (byte)'[');
        if (stop < 0) return false;
        if (rest[stop] == (byte)'[')
        {
            var close = rest[stop..].IndexOf((byte)']');
            if (close < 0) return false;
            rest = rest[(stop + close + 1)..];
            stop = rest.IndexOf((byte)'>');
            if (stop < 0) return false;
        }

        h = rest[(stop + 1)..];
        return true;
    }

    private static bool IsXmlSpace(byte b) => b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n';

    private static bool LooksLikeBmp(ReadOnlySpan<byte> h)
    {
        if (h.Length < 18 || h[0] != (byte)'B' || h[1] != (byte)'M') return false;
        if (h[6] != 0 || h[7] != 0 || h[8] != 0 || h[9] != 0) return false;
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(h[14..]) is 12 or 40 or 52 or 56 or 64 or 108 or 124;
    }

    /// <summary>The EBML DocType value, looked up inside the first 64 bytes only (an MKV title may mention "webm").</summary>
    private static ReadOnlySpan<byte> EbmlDocType(ReadOnlySpan<byte> h)
    {
        var window = h[..Math.Min(64, h.Length)];
        var at = window.IndexOf((ReadOnlySpan<byte>)[0x42, 0x82]);
        if (at < 0 || at + 3 > window.Length) return default;
        var size = window[at + 2];
        if ((size & 0x80) == 0) return default;
        var len = size & 0x7F;
        return at + 3 + len <= window.Length ? window.Slice(at + 3, len) : default;
    }

    private static FileType? SniffFtyp(ReadOnlySpan<byte> h)
    {
        if (h.Length < 12) return null;
        var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(h);
        int start; // offset of the major brand
        int end;
        if (size == 0) { start = 8; end = h.Length; }
        else if (size == 1) { start = 16; end = h.Length; } // 64-bit largesize: the box is capped to the head we have
        else if (size < 16) return null;
        else { start = 8; end = (int)Math.Min(size, (uint)h.Length); }

        if (start + 4 > h.Length) return null;
        var major = Encoding.ASCII.GetString(h.Slice(start, 4));
        var compatStart = start + 8; // major, minor version, then compatible brands

        static FileType Avif() => new("image/avif", "avif", MediaKind.Image);
        static FileType Heic() => new("image/heic", "heic", MediaKind.Image);
        static bool IsAvif(string b) => b is "avif" or "avis";
        static bool IsHeic(string b) => b is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis";

        if (IsAvif(major)) return Avif();
        if (IsHeic(major)) return Heic();
        if (major == "qt  ") return new("video/quicktime", "mov", MediaKind.Video);
        if (IsVideoBrand(major)) return new("video/mp4", "mp4", MediaKind.Video);

        // A generic or unknown major brand (mif1, msf1, ...) is decided by the compatible brands: AVIF first.
        var sawHeic = false;
        for (var i = compatStart; i + 4 <= end; i += 4)
        {
            var b = Encoding.ASCII.GetString(h.Slice(i, 4));
            if (IsAvif(b)) return Avif();
            sawHeic |= IsHeic(b);
        }

        return sawHeic ? Heic() : null;
    }

    private static bool IsVideoBrand(string b) =>
        b is "isom" or "iso2" or "iso3" or "iso4" or "iso5" or "iso6" or "iso7" or "iso8" or "iso9" or "mp41" or "mp42"
            or "avc1" or "M4V " or "dash" or "MSNV" or "f4v " or "mmp4"
        || b.StartsWith("3gp", StringComparison.Ordinal) || b.StartsWith("3g2", StringComparison.Ordinal);
}
