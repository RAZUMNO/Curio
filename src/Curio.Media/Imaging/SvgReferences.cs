using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Text;

namespace Curio.Media.Imaging;

/// <summary>
/// The <c>data:</c> references of one SVG (final review K-1). librsvg, given no base URI, loads nothing else: every other URL
/// is refused by its own resolver (no base), but a <c>data:</c> URL is loaded from wherever it stands, and what it holds is
/// parsed by the MIME type it declares or by its first bytes: a nested SVG (which none of the pre-scan's caps would see), a
/// style sheet, XML for XInclude, or a picture decoded at full size. So <see cref="SvgPreScan"/> gives every place librsvg
/// 2.63 takes a URL from to this class, which passes only a PNG, JPEG, GIF or WebP picture, checked by its content, weighs it
/// by the size in its header and counts it. Anything it cannot read for certain is refused.
/// <list type="bullet">
/// <item>URL attributes (<see cref="Url"/>): <c>href</c> and <c>xlink:href</c> on any element (images, feImage, use,
/// gradients, patterns, textPath, tref: the last ones load another document with <c>#id</c>), and <c>path</c>, an alias of
/// <c>href</c> on image and feImage. Tabs and line breaks anywhere, and spaces and controls around, are dropped as the URL
/// parser drops them; the scheme's case does not matter.</item>
/// <item>CSS (<see cref="Css"/>): style elements, <c>style</c> attributes and the presentation attributes that take a URL
/// (<see cref="IsCssAttribute"/>): every <c>url(…)</c> and <c>@import</c>. Any <c>data:</c> that begins a string or follows a
/// <c>(</c> counts, wherever it is (comments are not parsed), with CSS escapes decoded; CSS holding both a backslash and such
/// a <c>data:</c> is refused.</item>
/// <item>The <c>xml-stylesheet</c> instruction (<see cref="StylesheetInstruction"/>): no <c>data:</c> and no reference.</item>
/// <item>XInclude: <see cref="SvgPreScan"/> refuses the elements themselves. External entities and DTDs are not loaded, and
/// internal subsets are refused (<see cref="SvgMarkupCheck"/>).</item>
/// </list>
/// A font's bytes are let through in CSS only (<c>@font-face</c>, which librsvg ignores; neither a picture nor XML, so a
/// <c>url()</c> that did name one would load nothing).
/// </summary>
internal sealed class SvgReferences(SvgScanLimits limits, Action checkpoint)
{
    /// <summary>The embedded pictures so far.</summary>
    public int Images { get; private set; }

    /// <summary>Their pixels, width x height of each, summed (saturating).</summary>
    public long ImagePixels { get; private set; }

    private const long Saturated = 1L << 50;

    /// <summary>True for an attribute (of no namespace) whose value librsvg reads as CSS that may hold a URL.</summary>
    public static bool IsCssAttribute(string name) => name is "style" or "fill" or "stroke" or "filter" or "clip-path" or "mask"
        or "marker" or "marker-start" or "marker-mid" or "marker-end";

    /// <summary>A URL attribute's value: the refusal, or null when it loads nothing or an allowed picture.</summary>
    public string? Url(string value)
    {
        if (!value.Contains(':', StringComparison.Ordinal)) return null;
        var url = value.Replace("\t", "", StringComparison.Ordinal).Replace("\n", "", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal).AsSpan();
        var from = 0;
        while (from < url.Length && url[from] <= ' ') from++;
        var to = url.Length;
        while (to > from && url[to - 1] <= ' ') to--;
        url = url[from..to];
        return url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? Data(url, css: false) : null;
    }

    /// <summary>A style sheet, a <c>style</c> attribute or a presentation attribute.</summary>
    public string? Css(string value)
    {
        var escaped = value.Contains('\\', StringComparison.Ordinal);
        if (!escaped && !value.Contains(':', StringComparison.Ordinal)) return null;
        // Without the spaces and controls, which the URL parser drops: "url( 'data:" and "url('data:" read the same.
        var text = Compact(escaped ? Unescape(value) : value);
        var next = text.IndexOf("data:", StringComparison.OrdinalIgnoreCase);
        while (next >= 0)
        {
            checkpoint();
            var at = next;
            next = text.IndexOf("data:", at + 5, StringComparison.OrdinalIgnoreCase);
            var before = at == 0 ? '\0' : text[at - 1];
            if (at != 0 && before is not ('(' or '"' or '\'')) continue;
            if (escaped) return SvgPreScan.DataUnreadable;

            // To the end of the string or url(), and never into the next data: (each character is read once).
            var end = next < 0 ? text.Length : next;
            var close = before switch { '"' or '\'' => before, '(' => ')', _ => '\0' };
            if (close != '\0' && text.AsSpan(at, end - at).IndexOf(close) is var length and >= 0) end = at + length;
            if (Data(text.AsSpan(at, end - at), css: true) is { } refused) return refused;
        }

        return null;
    }

    /// <summary>
    /// The pseudo-attributes of an <c>xml-stylesheet</c> instruction. librsvg reads them as XML attributes, so a reference in
    /// them could spell <c>data:</c>; a style sheet in a <c>data:</c> URL is never a picture.
    /// </summary>
    public static string? StylesheetInstruction(string data) =>
        data.Contains('&', StringComparison.Ordinal) || Compact(data).Contains("data:", StringComparison.OrdinalIgnoreCase)
            ? SvgPreScan.StylesheetData
            : null;

    private static string Compact(string value)
    {
        var buffer = new char[value.Length];
        var n = 0;
        foreach (var c in value)
        {
            if (c > ' ') buffer[n++] = c;
        }

        return new string(buffer, 0, n);
    }

    /// <summary>CSS escapes decoded: a backslash and up to six hex digits (and one space), or the character itself.</summary>
    private static string Unescape(string css)
    {
        var sb = new StringBuilder(css.Length);
        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (c != '\\' || i + 1 >= css.Length)
            {
                sb.Append(c);
                continue;
            }

            var code = 0;
            var j = i + 1;
            for (; j < css.Length && j <= i + 6 && char.IsAsciiHexDigit(css[j]); j++)
            {
                code = code * 16 + (css[j] <= '9' ? css[j] - '0' : (css[j] | 0x20) - 'a' + 10);
            }

            if (j == i + 1)
            {
                if (css[j] is not ('\n' or '\r' or '\f')) sb.Append(css[j]);   // else a line continuation
                i = j;
                continue;
            }

            sb.Append(Rune.IsValid(code) && code != 0 ? char.ConvertFromUtf32(code) : "\uFFFD");
            if (j < css.Length && css[j] is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (css[j] == '\r' && j + 1 < css.Length && css[j + 1] == '\n') j++;
                j++;
            }

            i = j - 1;
        }

        return sb.ToString();
    }

    /// <summary>One <c>data:</c> URL, from its scheme on: read as the data_url crate reads it, then judged by its bytes.</summary>
    private string? Data(ReadOnlySpan<char> url, bool css)
    {
        checkpoint();
        var rest = url[5..];
        var comma = rest.IndexOf(',');
        // No comma: nothing loads. A '#' ends the URL for a reference to another document's element.
        if (comma < 0 || rest.Contains('#')) return SvgPreScan.DataUnreadable;

        var header = rest[..comma].Trim();
        var base64 = false;
        if (header.EndsWith("base64", StringComparison.OrdinalIgnoreCase))
        {
            var before = header[..^6].TrimEnd(' ');
            base64 = before.EndsWith(";");
        }

        var semicolon = header.IndexOf(';');
        var type = semicolon < 0 ? header : header[..semicolon];
        // A declared SVG or XML type is parsed as one whatever the bytes are.
        if (type.Contains("svg", StringComparison.OrdinalIgnoreCase) || type.Contains("xml", StringComparison.OrdinalIgnoreCase))
            return SvgPreScan.DataNotRaster;

        if (Decode(rest[(comma + 1)..], base64) is not { } bytes) return SvgPreScan.DataUnreadable;
        checkpoint();
        if (css && IsFont(bytes)) return null;
        return Picture(bytes);
    }

    private static byte[]? Decode(ReadOnlySpan<char> body, bool base64)
    {
        var bytes = new byte[Encoding.UTF8.GetByteCount(body)];
        Encoding.UTF8.GetBytes(body, bytes);
        var n = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            var b = bytes[i];
            if (b == '%' && i + 2 < bytes.Length && char.IsAsciiHexDigit((char)bytes[i + 1]) && char.IsAsciiHexDigit((char)bytes[i + 2]))
            {
                b = Convert.FromHexString([(char)bytes[i + 1], (char)bytes[i + 2]])[0];
                i += 2;
            }

            if (base64 && b is (byte)' ' or (byte)'\t' or (byte)'\n' or (byte)'\f' or (byte)'\r') continue;
            bytes[n++] = b;
        }

        if (!base64) return bytes[..n];

        // Forgiving base64: padding may be left out.
        if (n % 4 == 0 && n > 0 && bytes[n - 1] == '=') n -= bytes[n - 2] == '=' ? 2 : 1;
        if (n % 4 == 1 || bytes.AsSpan(0, n).Contains((byte)'=')) return null;
        var padded = new byte[(n + 3) / 4 * 4];
        bytes.AsSpan(0, n).CopyTo(padded);
        padded.AsSpan(n).Fill((byte)'=');
        return Base64.DecodeFromUtf8InPlace(padded, out var written) == OperationStatus.Done ? padded[..written] : null;
    }

    private static bool IsFont(ReadOnlySpan<byte> b) =>
        b.StartsWith("wOFF"u8) || b.StartsWith("wOF2"u8) || b.StartsWith("OTTO"u8) || b.StartsWith("ttcf"u8)
        || b.StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]);

    /// <summary>Weighs and counts a picture; the refusal when the bytes are no PNG, JPEG, GIF or WebP, or too large.</summary>
    private string? Picture(ReadOnlySpan<byte> b)
    {
        (long Width, long Height)? size;
        if (b.StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A])) size = Png(b);
        else if (b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) size = Jpeg(b);
        else if (b.StartsWith("GIF87a"u8) || b.StartsWith("GIF89a"u8)) size = Gif(b);
        else if (b.Length >= 12 && b.StartsWith("RIFF"u8) && b[8..12].SequenceEqual("WEBP"u8)) size = Webp(b);
        else return SvgPreScan.DataNotRaster;

        if (size is not { Width: > 0, Height: > 0 } s) return SvgPreScan.DataUnreadable;
        if (s.Width > limits.MaxImagePixels / s.Height) return SvgPreScan.ImageTooLarge;
        ImagePixels = Math.Min(Saturated, ImagePixels + s.Width * s.Height);
        return ++Images > limits.MaxImages ? SvgPreScan.TooManyImages : null;
    }

    private static (long, long)? Png(ReadOnlySpan<byte> b) => b.Length >= 24 && b[12..16].SequenceEqual("IHDR"u8)
        ? (BinaryPrimitives.ReadUInt32BigEndian(b[16..]), BinaryPrimitives.ReadUInt32BigEndian(b[20..]))
        : null;

    /// <summary>
    /// The largest of every frame header (SOF0 to SOF15) anywhere in the bytes, an EXIF thumbnail's included, so that no
    /// difference between this and the decoder's walk of the segments can hide one.
    /// </summary>
    private static (long, long)? Jpeg(ReadOnlySpan<byte> b)
    {
        (long Width, long Height)? size = null;
        for (var at = 0; ;)
        {
            var ff = b[at..].IndexOf((byte)0xFF);
            if (ff < 0 || at + ff + 10 > b.Length) return size;
            at += ff + 1;
            var marker = b[at];
            if (marker is < 0xC0 or > 0xCF or 0xC4 or 0xC8 or 0xCC) continue;
            // Length (2), precision (1), height (2), width (2), components (1).
            var segment = b[(at + 1)..];
            if (segment[2] is not (8 or 12 or 16) || segment[7] is < 1 or > 4) continue;
            var height = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
            var width = BinaryPrimitives.ReadUInt16BigEndian(segment[5..]);
            if (width == 0 || height == 0) return null;   // a height given later (DNL)
            if (size is null || (long)width * height > size.Value.Width * size.Value.Height) size = (width, height);
        }
    }

    /// <summary>The screen, grown to hold the first frame (the one the decoder reads), which may be larger.</summary>
    private static (long, long)? Gif(ReadOnlySpan<byte> b)
    {
        if (b.Length < 13) return null;
        long width = BinaryPrimitives.ReadUInt16LittleEndian(b[6..]), height = BinaryPrimitives.ReadUInt16LittleEndian(b[8..]);
        var i = 13 + ((b[10] & 0x80) != 0 ? 3 << ((b[10] & 7) + 1) : 0);
        while (i + 10 <= b.Length)
        {
            if (b[i] == 0x2C)
            {
                long right = BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 1)..]) + BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 5)..]);
                long bottom = BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 3)..]) + BinaryPrimitives.ReadUInt16LittleEndian(b[(i + 7)..]);
                return (Math.Max(width, right), Math.Max(height, bottom));
            }

            if (b[i] != 0x21) return null;
            for (i += 2; i < b.Length && b[i] != 0; i += b[i] + 1)
            {
            }

            i++;
        }

        return null;
    }

    /// <summary>The largest of the canvas and every picture chunk, an animation's frames included.</summary>
    private static (long, long)? Webp(ReadOnlySpan<byte> b)
    {
        (long Width, long Height)? size = null;
        var pictures = false;
        var i = 12;
        while (i + 8 <= b.Length)
        {
            var type = b[i..(i + 4)];
            var length = BinaryPrimitives.ReadUInt32LittleEndian(b[(i + 4)..]);
            var data = b[(i + 8)..];
            (long Width, long Height)? own = null;
            if (type.SequenceEqual("VP8X"u8) && data.Length >= 10)
            {
                own = (U24(data[4..]) + 1, U24(data[7..]) + 1);
            }
            else if (type.SequenceEqual("VP8 "u8))
            {
                if (data.Length < 10 || !data[3..6].SequenceEqual((ReadOnlySpan<byte>)[0x9D, 0x01, 0x2A])) return null;
                own = (BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(data[8..]) & 0x3FFF);
                pictures = true;
            }
            else if (type.SequenceEqual("VP8L"u8))
            {
                if (data.Length < 5 || data[0] != 0x2F) return null;
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(data[1..]);
                own = ((bits & 0x3FFF) + 1, (bits >> 14 & 0x3FFF) + 1);
                pictures = true;
            }
            else if (type.SequenceEqual("ANMF"u8))
            {
                if (data.Length < 16) return null;
                own = (U24(data[6..]) + 1, U24(data[9..]) + 1);
                i += 8 + 16;   // its picture chunks follow inside it
                size = Larger(size, own);
                continue;
            }

            size = Larger(size, own);
            var next = i + 8L + length + (length & 1);
            if (next > b.Length) break;
            i = (int)next;
        }

        return pictures ? size : null;

        static long U24(ReadOnlySpan<byte> s) => s[0] | s[1] << 8 | s[2] << 16;

        static (long, long)? Larger((long Width, long Height)? a, (long Width, long Height)? b) =>
            b is not { } n || (a is { } o && o.Width * o.Height >= n.Width * n.Height) ? a : n;
    }
}
