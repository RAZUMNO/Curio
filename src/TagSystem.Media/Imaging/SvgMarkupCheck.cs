using System.Text;

namespace TagSystem.Media.Imaging;

/// <summary>
/// The first step of <see cref="SvgPreScan"/>: it decodes the SVG's bytes to characters once (fix round 4), strictly, and makes
/// one linear pass over those characters, the same ones <see cref="System.Xml.XmlReader"/> then reads
/// (<see cref="SvgChunkedReader"/>), so the two can never see different markup. The pass refuses what
/// <see cref="System.Xml.XmlReader"/> must never be given: an internal DTD subset (any <c>[…]</c> part of the DOCTYPE; its
/// declarations would make <see cref="System.Xml.XmlReader"/>'s DTD parser run for minutes or overflow the stack, and libxml2
/// would apply entities and attribute defaults the scan does not see), a run of whitespace longer than
/// <see cref="SvgPreScan.MaxWhitespaceRun"/> (rescanned by <see cref="System.Xml.XmlReader"/> on every buffer refill inside a tag),
/// more than <see cref="SvgPreScan.MaxAttributes"/> attributes on one element (all held at once), and a character or entity
/// reference longer than <see cref="SvgPreScan.MaxReferenceLength"/> (leading zeros rescanned on every refill).
/// <para>Decoding (fix round 4): the encoding comes from the byte order mark and the XML declaration, as libxml2 picks it, and only
/// these are accepted: UTF-8 (with or without a byte order mark; declared UTF-8 or nothing), UTF-16 with a byte order mark
/// (declared UTF-16 or nothing), and, without a byte order mark, declared US-ASCII or ISO-8859-1. Every other encoding is refused
/// (<see cref="SvgPreScan.UncheckedEncoding"/>), and so is any byte sequence the strict decoder cannot decode
/// (<see cref="SvgPreScan.Undecodable"/>): invalid or overlong UTF-8, encoded surrogates, a lone UTF-16 surrogate or odd byte, a
/// byte at or above 0x80 in US-ASCII. For what is accepted, libxml2 decodes the same characters: valid UTF-8 and UTF-16 have one
/// decoding, ISO-8859-1 maps each byte to the code point of its value, and US-ASCII without high bytes is ASCII.</para>
/// <para>The pass knows only the markup that delimits what it counts: the XML declaration, comments, processing instructions,
/// CDATA sections, the DOCTYPE (read strictly: name, then <c>SYSTEM</c> or <c>PUBLIC</c> literals), tags (quote-aware) and
/// references in text and attribute values. It does not validate the rest; <see cref="System.Xml.XmlReader"/> does that after it,
/// and refuses what is malformed.</para>
/// </summary>
internal static class SvgMarkupCheck
{
    /// <summary>Characters between two calls of the checkpoint (the budget and the token).</summary>
    private const int CheckEvery = 1 << 16;

    /// <summary>Bytes decoded between two calls of the checkpoint.</summary>
    private const int DecodeChunk = 1 << 20;

    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly Encoding StrictUtf16Le = new UnicodeEncoding(bigEndian: false, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly Encoding StrictUtf16Be = new UnicodeEncoding(bigEndian: true, byteOrderMark: false, throwOnInvalidBytes: true);
    private static readonly Encoding StrictAscii = Strict(Encoding.ASCII);

    private static Encoding Strict(Encoding encoding)
    {
        var strict = (Encoding)encoding.Clone();
        strict.DecoderFallback = DecoderFallback.ExceptionFallback;
        return strict;
    }

    /// <summary>
    /// Decodes <paramref name="svg"/> into <paramref name="chars"/> (its first <paramref name="length"/> characters) and checks
    /// them: the refusal (<see cref="SvgPreScan.UncheckedEncoding"/>, <see cref="SvgPreScan.Undecodable"/>,
    /// <see cref="SvgPreScan.InternalSubset"/>, <see cref="SvgPreScan.WhitespaceRun"/>, <see cref="SvgPreScan.Attributes"/>,
    /// <see cref="SvgPreScan.ReferenceTooLong"/>, <see cref="SvgPreScan.Malformed"/>), or null when
    /// <see cref="System.Xml.XmlReader"/> may read exactly these characters. <paramref name="checkpoint"/> runs every
    /// <see cref="CheckEvery"/> characters and every <see cref="DecodeChunk"/> bytes decoded, and may throw to stop the pass.
    /// </summary>
    public static string? Check(byte[] svg, Action checkpoint, out char[] chars, out int length)
    {
        chars = [];
        length = 0;
        var b = svg;
        // The byte patterns libxml2 takes for UTF-32, EBCDIC or UTF-16 without a byte order mark.
        if (b.Length >= 4 && ((b[0] == 0 && b[1] == 0) || (b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0)
                              || (b[0] == 0x4C && b[1] == 0x6F && b[2] == 0xA7 && b[3] == 0x94)))
            return SvgPreScan.UncheckedEncoding;
        Encoding encoding;
        int start;
        string? declared = null;
        var utf16 = false;
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) (encoding, start, utf16) = (StrictUtf16Be, 2, true);
        else if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) (encoding, start, utf16) = (StrictUtf16Le, 2, true);
        else if (b.Length >= 2 && (b[0] == 0 || b[1] == 0)) return SvgPreScan.UncheckedEncoding;
        else
        {
            // An 8-bit encoding: its XML declaration is read from the bytes (each one character, as in ISO-8859-1) to pick the
            // decoder; the declaration is read again from the decoded characters below, and must say the same.
            var bom = b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;
            start = bom ? 3 : 0;
            if (new Lexer<Bytes>(new Bytes(b, start), checkpoint).XmlDeclarationEncoding(out declared) is { } bad) return bad;
            var name = declared?.ToUpperInvariant();
            Encoding? picked = name switch
            {
                null or "UTF-8" => StrictUtf8,
                "US-ASCII" when !bom => StrictAscii,
                "ISO-8859-1" when !bom => Encoding.Latin1,
                _ => null,
            };
            if (picked is null) return SvgPreScan.UncheckedEncoding;
            encoding = picked;
        }

        if (Decode(encoding, b, start, checkpoint, out chars, out length) is { } undecodable) return undecodable;

        var lexer = new Lexer<Chars>(new Chars(chars, length), checkpoint);
        if (lexer.XmlDeclarationEncoding(out var again) is { } malformed) return malformed;
        var same = utf16 ? again is null || again.Equals("UTF-16", StringComparison.OrdinalIgnoreCase) : again == declared;
        return same ? lexer.Document() : SvgPreScan.UncheckedEncoding;
    }

    /// <summary>Decodes <paramref name="b"/> from <paramref name="start"/> with the strict <paramref name="encoding"/>; a refusal when it cannot.</summary>
    private static string? Decode(Encoding encoding, byte[] b, int start, Action checkpoint, out char[] chars, out int length)
    {
        var decoder = encoding.GetDecoder();
        chars = new char[encoding.GetMaxCharCount(b.Length - start)];
        length = 0;
        try
        {
            var at = start;
            do
            {
                checkpoint();
                var n = Math.Min(DecodeChunk, b.Length - at);
                decoder.Convert(b, at, n, chars, length, chars.Length - length, flush: at + n == b.Length, out var used, out var produced, out _);
                at += used;
                length += produced;
            }
            while (at < b.Length);
        }
        catch (DecoderFallbackException)
        {
            return SvgPreScan.Undecodable;
        }

        return null;
    }

    /// <summary>The characters the pass reads, one UTF-16 code unit each.</summary>
    private interface IChars
    {
        int Length { get; }

        char this[int i] { get; }
    }

    /// <summary>Bytes as ISO-8859-1 characters, only to read an 8-bit encoding's XML declaration before decoding.</summary>
    private readonly struct Bytes(byte[] bytes, int start) : IChars
    {
        public int Length => bytes.Length - start;

        public char this[int i] => (char)bytes[start + i];
    }

    /// <summary>The decoded characters, which <see cref="System.Xml.XmlReader"/> reads too.</summary>
    private readonly struct Chars(char[] chars, int length) : IChars
    {
        public int Length => length;

        public char this[int i] => chars[i];
    }

    private sealed class Lexer<T>(T s, Action checkpoint) where T : struct, IChars
    {
        private readonly int _n = s.Length;
        private int _i;
        private int _nextCheck;
        private int _whitespace;          // the current run of whitespace in text or in a tag
        private int _reference = -1;      // characters after the "&" of the current reference, -1 outside one

        private char At(int i) => i < _n ? s[i] : '\0';

        private static bool IsSpace(char c) => c is ' ' or '\t' or '\r' or '\n';

        private bool StartsWith(string text)
        {
            if (_i + text.Length > _n) return false;
            for (var k = 0; k < text.Length; k++)
            {
                if (s[_i + k] != text[k]) return false;
            }

            return true;
        }

        private void Tick()
        {
            if (_i < _nextCheck) return;
            checkpoint();
            _nextCheck = _i + CheckEvery;
        }

        /// <summary>Moves past the next <paramref name="end"/> (from the current position); false when there is none.</summary>
        private bool SkipPast(string end)
        {
            for (; _i <= _n - end.Length; _i++)
            {
                Tick();
                if (s[_i] == end[0] && StartsWith(end))
                {
                    _i += end.Length;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Counts one character of a whitespace run (or ends the run); a refusal when the run is over the cap.</summary>
        private string? Space(char c)
        {
            if (!IsSpace(c))
            {
                _whitespace = 0;
                return null;
            }

            return ++_whitespace > SvgPreScan.MaxWhitespaceRun ? SvgPreScan.WhitespaceRun : null;
        }

        /// <summary>
        /// Counts one character of text or of an attribute value for the reference it may be in (from its <c>&amp;</c> to its
        /// <c>;</c>); a refusal when the reference is over the cap. Any <c>&amp;</c> starts one: in text and attribute values it
        /// must, or <see cref="System.Xml.XmlReader"/> refuses the file anyway.
        /// </summary>
        private string? Reference(char c)
        {
            if (c == '&')
            {
                _reference = 0;
                return null;
            }

            if (_reference < 0) return null;
            if (c == ';')
            {
                _reference = -1;
                return null;
            }

            return ++_reference > SvgPreScan.MaxReferenceLength ? SvgPreScan.ReferenceTooLong : null;
        }

        private string? SkipSpaces(out int count)
        {
            count = 0;
            for (; _i < _n && IsSpace(s[_i]); _i++, count++)
            {
                Tick();
                if (Space(s[_i]) is { } refused) return refused;
            }

            _whitespace = 0;
            return null;
        }

        /// <summary>
        /// Reads the XML declaration when the document starts with one and gives its <c>encoding</c> (null when it names none);
        /// a refusal when it cannot be read as pseudo-attributes.
        /// </summary>
        public string? XmlDeclarationEncoding(out string? encoding)
        {
            encoding = null;
            if (!StartsWith("<?xml") || !IsSpace(At(5))) return null;
            _i = 5;
            while (true)
            {
                if (SkipSpaces(out _) is { } refused) return refused;
                if (StartsWith("?>"))
                {
                    _i += 2;
                    return null;
                }

                var nameStart = _i;
                while (_i < _n && At(_i) is >= 'a' and <= 'z') _i++;
                var name = Text(nameStart, _i);
                if (name.Length == 0 || SkipSpaces(out _) is not null || At(_i) != '=') return SvgPreScan.Malformed;
                _i++;
                if (SkipSpaces(out _) is not null || Literal() is not { } value) return SvgPreScan.Malformed;
                if (name == "encoding") encoding = value;
            }
        }

        private string Text(int from, int to)
        {
            var chars = new char[to - from];
            for (var k = 0; k < chars.Length; k++) chars[k] = s[from + k];
            return new string(chars);
        }

        /// <summary>A quoted literal at the current position (its text, without quotes), the position after it; null when none.</summary>
        private string? Literal()
        {
            var quote = At(_i);
            if (quote is not ('"' or '\'')) return null;
            var start = ++_i;
            for (; _i < _n; _i++)
            {
                Tick();
                if (s[_i] == quote) return Text(start, _i++);
            }

            return null;
        }

        /// <summary>Skips a quoted literal without keeping its text; false when it is not closed.</summary>
        private bool SkipLiteral()
        {
            var quote = s[_i++];
            for (; _i < _n; _i++)
            {
                Tick();
                if (s[_i] == quote)
                {
                    _i++;
                    return true;
                }
            }

            return false;
        }

        /// <summary>Skips a quoted attribute value, counting its references; a refusal, or malformed when it is not closed.</summary>
        private string? SkipAttributeValue()
        {
            var quote = s[_i++];
            for (; _i < _n; _i++)
            {
                Tick();
                var c = s[_i];
                if (c == quote)
                {
                    _i++;
                    _reference = -1;
                    return null;
                }

                if (Reference(c) is { } refused) return refused;
            }

            return SvgPreScan.Malformed;
        }

        /// <summary>The rest of the document after the XML declaration.</summary>
        public string? Document()
        {
            var prolog = true;         // before the root element: the only place a DOCTYPE may stand
            var doctype = false;
            while (_i < _n)
            {
                Tick();
                var c = s[_i];
                if (c != '<')
                {
                    if ((Space(c) ?? Reference(c)) is { } refused) return refused;
                    _i++;
                    continue;
                }

                _whitespace = 0;
                _reference = -1;
                if (StartsWith("<!--"))
                {
                    _i += 4;
                    if (!SkipPast("-->")) return SvgPreScan.Malformed;
                }
                else if (StartsWith("<?"))
                {
                    _i += 2;
                    if (!SkipPast("?>")) return SvgPreScan.Malformed;
                }
                else if (StartsWith("<![CDATA["))
                {
                    _i += 9;
                    if (!SkipPast("]]>")) return SvgPreScan.Malformed;
                }
                else if (StartsWith("<!DOCTYPE"))
                {
                    if (!prolog || doctype) return SvgPreScan.Malformed;
                    doctype = true;
                    _i += 9;
                    if (Doctype() is { } refused) return refused;
                }
                else if (StartsWith("<!"))
                {
                    return SvgPreScan.Malformed;
                }
                else
                {
                    prolog = false;
                    _i++;
                    if (Tag() is { } refused) return refused;
                }
            }

            return null;
        }

        /// <summary>
        /// The DOCTYPE after its keyword, read strictly: <c>S Name (S SYSTEM S Literal | S PUBLIC S Literal S Literal)? S? &gt;</c>.
        /// A <c>[</c> where the grammar allows the internal subset refuses the file; anything else unexpected is malformed.
        /// </summary>
        private string? Doctype()
        {
            if (SkipSpaces(out var spaces) is { } refused) return refused;
            if (spaces == 0) return SvgPreScan.Malformed;
            var nameStart = _i;
            while (_i < _n && !IsSpace(s[_i]) && s[_i] is not ('[' or '>' or '"' or '\'' or '<')) _i++;
            if (_i == nameStart) return SvgPreScan.Malformed;
            if ((refused = SkipSpaces(out spaces)) is not null) return refused;
            var literals = StartsWith("SYSTEM") ? 1 : StartsWith("PUBLIC") ? 2 : 0;
            if (literals > 0)
            {
                if (spaces == 0) return SvgPreScan.Malformed;
                _i += 6;
                for (var k = 0; k < literals; k++)
                {
                    if ((refused = SkipSpaces(out spaces)) is not null) return refused;
                    if (spaces == 0 || At(_i) is not ('"' or '\'') || !SkipLiteral()) return SvgPreScan.Malformed;
                }

                if ((refused = SkipSpaces(out _)) is not null) return refused;
            }

            switch (At(_i))
            {
                case '[':
                    return SvgPreScan.InternalSubset;
                case '>':
                    _i++;
                    return null;
                default:
                    return SvgPreScan.Malformed;
            }
        }

        /// <summary>
        /// A start or end tag after its <c>&lt;</c>, to its <c>&gt;</c>: quoted values are skipped whole (a <c>&gt;</c> or <c>=</c>
        /// in one is part of it) with their references counted, each <c>=</c> outside them is an attribute, and whitespace runs
        /// between the parts are counted.
        /// </summary>
        private string? Tag()
        {
            var attributes = 0;
            while (_i < _n)
            {
                Tick();
                var c = s[_i];
                if (c == '>')
                {
                    _i++;
                    _whitespace = 0;
                    return null;
                }

                if (Space(c) is { } refused) return refused;
                if (c is '"' or '\'')
                {
                    if (SkipAttributeValue() is { } refusedValue) return refusedValue;
                    continue;
                }

                if (c == '<') return SvgPreScan.Malformed;
                if (c == '=' && ++attributes > SvgPreScan.MaxAttributes) return SvgPreScan.Attributes;
                _i++;
            }

            return SvgPreScan.Malformed;
        }
    }
}
