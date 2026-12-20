namespace TagSystem.Media.Imaging;

/// <summary>
/// The first step of <see cref="SvgPreScan"/> (fix round 3): one linear pass over the characters of an SVG, decoded as
/// <see cref="System.Xml.XmlReader"/> and librsvg's libxml2 will decode them, that refuses what <see cref="System.Xml.XmlReader"/>
/// must never be given: an internal DTD subset (any <c>[…]</c> part of the DOCTYPE; its declarations would make
/// <see cref="System.Xml.XmlReader"/>'s DTD parser run for minutes or overflow the stack, and libxml2 would apply entities and
/// attribute defaults the scan does not see), an encoding the pass cannot check, a run of whitespace longer than
/// <see cref="SvgPreScan.MaxWhitespaceRun"/> (rescanned by <see cref="System.Xml.XmlReader"/> on every buffer refill inside a tag),
/// and more than <see cref="SvgPreScan.MaxAttributes"/> attributes on one element (all held at once).
/// <para>The pass knows only the markup that delimits what it counts: the XML declaration, comments, processing instructions,
/// CDATA sections, the DOCTYPE (read strictly: name, then <c>SYSTEM</c> or <c>PUBLIC</c> literals) and tags (quote-aware). It does
/// not validate the rest; <see cref="System.Xml.XmlReader"/> does that after it, and refuses what is malformed.</para>
/// </summary>
internal static class SvgMarkupCheck
{
    /// <summary>Characters between two calls of the checkpoint (the budget and the token).</summary>
    private const int CheckEvery = 1 << 16;

    /// <summary>
    /// The refusal for <paramref name="svg"/> (<see cref="SvgPreScan.InternalSubset"/>, <see cref="SvgPreScan.UncheckedEncoding"/>,
    /// <see cref="SvgPreScan.WhitespaceRun"/>, <see cref="SvgPreScan.Attributes"/>, <see cref="SvgPreScan.Malformed"/>), or null when
    /// <see cref="System.Xml.XmlReader"/> may read it. <paramref name="checkpoint"/> runs every <see cref="CheckEvery"/> characters
    /// and may throw to stop the pass.
    /// </summary>
    public static string? Check(byte[] svg, Action checkpoint)
    {
        var b = svg;
        // Byte order marks and the byte patterns XmlReader and libxml2 take for UTF-16, UTF-32 or EBCDIC without one.
        if (b.Length >= 4 && ((b[0] == 0 && b[1] == 0) || (b[0] == 0xFF && b[1] == 0xFE && b[2] == 0 && b[3] == 0)
                              || (b[0] == 0x4C && b[1] == 0x6F && b[2] == 0xA7 && b[3] == 0x94)))
            return SvgPreScan.UncheckedEncoding;
        if (b.Length >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Run(new Utf16(b, 2, bigEndian: true), Bom.Utf16, checkpoint);
        if (b.Length >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Run(new Utf16(b, 2, bigEndian: false), Bom.Utf16, checkpoint);
        if (b.Length >= 2 && (b[0] == 0 || b[1] == 0)) return SvgPreScan.UncheckedEncoding;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return Run(new Bytes(b, 3), Bom.Utf8, checkpoint);
        return Run(new Bytes(b, 0), Bom.None, checkpoint);
    }

    private enum Bom { None, Utf8, Utf16 }

    /// <summary>The characters of the document, one UTF-16 code unit each; any non-ASCII unit is just "not markup" here.</summary>
    private interface IChars
    {
        int Length { get; }

        char this[int i] { get; }
    }

    /// <summary>
    /// An 8-bit encoding in which every byte below 0x80 is that ASCII character and no multi-byte sequence holds one (UTF-8,
    /// US-ASCII, ISO-8859-1): its markup is the same whichever of them the reader picks.
    /// </summary>
    private readonly struct Bytes(byte[] bytes, int start) : IChars
    {
        public int Length => bytes.Length - start;

        public char this[int i] => (char)bytes[start + i];
    }

    private readonly struct Utf16(byte[] bytes, int start, bool bigEndian) : IChars
    {
        public int Length => (bytes.Length - start) / 2;

        public char this[int i] => bigEndian
            ? (char)((bytes[start + 2 * i] << 8) | bytes[start + 2 * i + 1])
            : (char)(bytes[start + 2 * i] | (bytes[start + 2 * i + 1] << 8));
    }

    private static string? Run<T>(T chars, Bom bom, Action checkpoint) where T : struct, IChars
    {
        var lexer = new Lexer<T>(chars, checkpoint);
        if (lexer.XmlDeclarationEncoding(out var encoding) is { } bad) return bad;
        if (!EncodingIsChecked(bom, encoding)) return SvgPreScan.UncheckedEncoding;
        return lexer.Document();
    }

    /// <summary>
    /// Whether the declared encoding (null when none) is one the pass reads as the reader does: with a UTF-16 byte order mark
    /// UTF-16; with a UTF-8 one UTF-8; without one UTF-8 (the default), US-ASCII or ISO-8859-1.
    /// </summary>
    private static bool EncodingIsChecked(Bom bom, string? encoding)
    {
        if (encoding is null) return true;
        var e = encoding.ToUpperInvariant();
        return bom switch
        {
            Bom.Utf16 => e == "UTF-16",
            Bom.Utf8 => e == "UTF-8",
            _ => e is "UTF-8" or "US-ASCII" or "ISO-8859-1",
        };
    }

    private sealed class Lexer<T>(T s, Action checkpoint) where T : struct, IChars
    {
        private readonly int _n = s.Length;
        private int _i;
        private int _nextCheck;
        private int _whitespace;          // the current run of whitespace in text or in a tag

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
                    if (Space(c) is { } refused) return refused;
                    _i++;
                    continue;
                }

                _whitespace = 0;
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
        /// in one is part of it), each <c>=</c> outside them is an attribute, and whitespace runs between the parts are counted.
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
                    if (!SkipLiteral()) return SvgPreScan.Malformed;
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
