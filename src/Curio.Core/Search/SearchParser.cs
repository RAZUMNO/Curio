using System.Globalization;
using System.Text;

namespace Curio.Core.Search;

/// <summary>
/// Parses the search box text (spec §11) into an AST plus one chip per top-level term. Pure text in, structure out: no SQL,
/// no database. It never throws and runs in linear time: the text is cut into tokens by a hand-written scanner (no regexes),
/// the limits (<see cref="MaxChars"/>, <see cref="MaxTerms"/>, <see cref="MaxDepth"/>) are checked while scanning, and the
/// recursive-descent parser then recurses at most <see cref="MaxDepth"/> levels.
/// </summary>
public static class SearchParser
{
    public const int MaxChars = 4_096;
    public const int MaxTerms = 256;
    public const int MaxDepth = 16;

    /// <summary>Digits allowed in the number of an <c>imported:7d</c> span (bigger spans are far outside any library's history).</summary>
    private const int MaxSpanDigits = 6;

    public static ParseResult Parse(string text, DateTimeOffset now, TimeZoneInfo zone)
    {
        text ??= "";
        if (text.Length > MaxChars) return TooComplex(text);

        var tokens = Lex(text, out var tooComplex);
        if (tooComplex) return TooComplex(text);

        return new Parser(text, tokens, now, zone).Run();
    }

    private static ParseResult TooComplex(string text) =>
        new(null, [new SearchChip(0, text.Length, text, SearchErrors.TooComplex)], false);

    // ------------------------------------------------------------------------------------------------------------
    // Stage 1: the lexer

    private enum TokenKind { Word, LParen, RParen, Bar, Minus }

    /// <summary>
    /// One token. For a <see cref="TokenKind.Word"/>: <see cref="Text"/> is the word with quotes removed and escapes resolved,
    /// <see cref="Colon"/> the index in <see cref="Text"/> of its first unquoted colon (-1: none), <see cref="RawColon"/> the
    /// index of that colon in the input.
    /// </summary>
    private readonly record struct Token(
        TokenKind Kind, int Start, int Length, string Text, int Colon, int RawColon, bool WasQuoted, bool QuoteError);

    private static Token[] Lex(string s, out bool tooComplex)
    {
        tooComplex = false;
        var tokens = new List<Token>();
        var sb = new StringBuilder();
        var words = 0;
        var depth = 0;
        var afterMinus = false;
        var i = 0;

        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '(')
            {
                if (++depth > MaxDepth) { tooComplex = true; return []; }
                tokens.Add(new Token(TokenKind.LParen, i, 1, "(", -1, -1, false, false));
                i++;
                afterMinus = false;
                continue;
            }

            if (c == ')')
            {
                if (depth > 0) depth--;
                tokens.Add(new Token(TokenKind.RParen, i, 1, ")", -1, -1, false, false));
                i++;
                afterMinus = false;
                continue;
            }

            if (c == '|')
            {
                tokens.Add(new Token(TokenKind.Bar, i, 1, "|", -1, -1, false, false));
                i++;
                afterMinus = false;
                continue;
            }

            // A minus negates the term that follows it directly (a word or a group); a lone "-" is an ordinary word,
            // and so is the "-" right after a minus ("--a" is "not the word -a").
            if (c == '-' && !afterMinus && i + 1 < s.Length && !char.IsWhiteSpace(s[i + 1]) && s[i + 1] is not (')' or '|'))
            {
                tokens.Add(new Token(TokenKind.Minus, i, 1, "-", -1, -1, false, false));
                i++;
                afterMinus = true;
                continue;
            }

            afterMinus = false;
            if (++words > MaxTerms) { tooComplex = true; return []; }
            tokens.Add(LexWord(s, ref i, sb));
        }

        return [.. tokens];
    }

    private static Token LexWord(string s, ref int i, StringBuilder sb)
    {
        var start = i;
        sb.Clear();
        var colon = -1;
        var rawColon = -1;
        var wasQuoted = false;
        var quoteError = false;

        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c) || c is '(' or ')' or '|') break;

            if (c == '"')
            {
                wasQuoted = true;
                i++;
                var closed = false;
                while (i < s.Length)
                {
                    var q = s[i];
                    if (q == '\\' && i + 1 < s.Length && s[i + 1] is '"' or '\\')
                    {
                        sb.Append(s[i + 1]);
                        i += 2;
                    }
                    else if (q == '"')
                    {
                        i++;
                        closed = true;
                        break;
                    }
                    else
                    {
                        sb.Append(q);
                        i++;
                    }
                }

                if (!closed) quoteError = true;
                continue;
            }

            if (c == ':' && colon < 0)
            {
                colon = sb.Length;
                rawColon = i;
            }

            sb.Append(c);
            i++;
        }

        return new Token(TokenKind.Word, start, i - start, sb.ToString(), colon, rawColon, wasQuoted, quoteError);
    }

    // ------------------------------------------------------------------------------------------------------------
    // Stage 2: recursive descent over the tokens

    private sealed class Parser(string text, Token[] tokens, DateTimeOffset now, TimeZoneInfo zone)
    {
        private int _pos;
        private string? _error;
        private bool _hasBareWords;

        public ParseResult Run()
        {
            var chips = new List<SearchChip>();
            var terms = new List<SearchNode>();
            var anyError = false;

            while (_pos < tokens.Length)
            {
                var first = tokens[_pos];
                _error = null;
                SearchNode? node = null;
                var end = first.Start + first.Length;

                if (first.Kind is TokenKind.RParen or TokenKind.Bar)
                {
                    // A stray ")" or a "|" outside a group.
                    _pos++;
                    _error = SearchErrors.UnbalancedGroup;
                }
                else
                {
                    node = ParseTerm(out var splice);
                    var last = tokens[_pos - 1];
                    end = last.Start + last.Length;
                    // An unclosed quote runs to the end of the input, trailing blanks included: the chip does not.
                    while (end > first.Start + 1 && char.IsWhiteSpace(text[end - 1])) end--;
                    if (node is not null) AddTerm(terms, node, splice);
                }

                if (_error is not null) anyError = true;
                chips.Add(new SearchChip(first.Start, end - first.Start, text.Substring(first.Start, end - first.Start), _error));
            }

            return new ParseResult(anyError ? null : new AndNode(terms), chips, _hasBareWords);
        }

        /// <summary>Adds a term to its parent's list; an AND from a plain group is spliced in (<c>( a b )</c> is <c>a b</c>).</summary>
        private static void AddTerm(List<SearchNode> list, SearchNode node, bool splice)
        {
            if (splice && node is AndNode and) list.AddRange(and.Terms);
            else list.Add(node);
        }

        private void Fail(string code) => _error ??= code;

        /// <summary>term := '-'? (group | word). <paramref name="splice"/>: the node is an un-negated group's AND.</summary>
        private SearchNode? ParseTerm(out bool splice)
        {
            splice = false;
            var negate = false;
            if (tokens[_pos].Kind == TokenKind.Minus)
            {
                negate = true;
                _pos++;
            }

            SearchNode? node;
            if (tokens[_pos].Kind == TokenKind.LParen)
            {
                node = ParseGroup();
                splice = !negate;
            }
            else
            {
                node = ParseWord(tokens[_pos]);
                _pos++;
            }

            return negate && node is not null ? new NotNode(node) : node;
        }

        /// <summary>group := '(' alt ('|' alt)* ')' where alt := term+.</summary>
        private SearchNode? ParseGroup()
        {
            _pos++; // "("
            var alternatives = new List<SearchNode>();
            var broken = false;

            while (true)
            {
                var alt = new List<SearchNode>();
                var seen = 0;
                while (_pos < tokens.Length && tokens[_pos].Kind is not (TokenKind.Bar or TokenKind.RParen))
                {
                    seen++;
                    var node = ParseTerm(out var splice);
                    if (node is null) broken = true;
                    else AddTerm(alt, node, splice);
                }

                if (_pos >= tokens.Length)
                {
                    Fail(SearchErrors.UnbalancedGroup);
                    return null;
                }

                if (seen == 0)
                {
                    Fail(SearchErrors.EmptyGroup);
                    broken = true;
                }
                else if (alt.Count > 0)
                {
                    alternatives.Add(alt.Count == 1 ? alt[0] : new AndNode(alt));
                }

                var closer = tokens[_pos++];
                if (closer.Kind == TokenKind.RParen) break;
            }

            if (broken || _error is not null) return null;
            return alternatives.Count == 1 ? alternatives[0] : new OrNode(alternatives);
        }

        // ---- words ----

        private SearchNode? ParseWord(Token t)
        {
            if (t.QuoteError)
            {
                Fail(SearchErrors.UnbalancedQuote);
                return null;
            }

            var predicate = ParsePredicate(t);
            return predicate is null ? null : new PredicateNode(predicate);
        }

        private Predicate? ParsePredicate(Token t)
        {
            if (t.Colon <= 0)
            {
                // No predicate name: a status keyword, or a bare word (also ":x", where the name part is empty).
                if (t.Colon < 0 && !t.WasQuoted)
                {
                    if (t.Text.Equals("inbox", StringComparison.OrdinalIgnoreCase)) return new StatusPredicate(FileStatusFilter.Inbox);
                    if (t.Text.Equals("archived", StringComparison.OrdinalIgnoreCase)) return new StatusPredicate(FileStatusFilter.Archived);
                    if (t.Text.Equals("trashed", StringComparison.OrdinalIgnoreCase)) return new StatusPredicate(FileStatusFilter.Trashed);
                }

                _hasBareWords = true;
                return new BareWordPredicate(t.Text);
            }

            var name = t.Text.AsSpan(0, t.Colon);
            var value = t.Text.AsSpan(t.Colon + 1);

            if (name.Equals("name", StringComparison.OrdinalIgnoreCase)) return ParseName(t, value);
            if (name.Equals("type", StringComparison.OrdinalIgnoreCase)) return ParseType(value);
            if (name.Equals("width", StringComparison.OrdinalIgnoreCase)) return ParseCompare(CompareField.Width, value);
            if (name.Equals("height", StringComparison.OrdinalIgnoreCase)) return ParseCompare(CompareField.Height, value);
            if (name.Equals("size", StringComparison.OrdinalIgnoreCase)) return ParseCompare(CompareField.SizeBytes, value);
            if (name.Equals("duration", StringComparison.OrdinalIgnoreCase)) return ParseCompare(CompareField.DurationMs, value);
            if (name.Equals("imported", StringComparison.OrdinalIgnoreCase)) return ParseImported(value);
            if (name.Equals("md5", StringComparison.OrdinalIgnoreCase)) return ParseHash(HashAlgoFilter.Md5, 32, value);
            if (name.Equals("sha256", StringComparison.OrdinalIgnoreCase)) return ParseHash(HashAlgoFilter.Sha256, 64, value);
            if (name.Equals("pixel", StringComparison.OrdinalIgnoreCase)) return ParseHash(HashAlgoFilter.Pixel, 64, value);

            Fail(SearchErrors.UnknownPredicate);
            return null;
        }

        private Predicate? ParseName(Token t, ReadOnlySpan<char> value)
        {
            // An operator is looked for in the input as typed, so name:"<x" (quoted) is a name that starts with "<".
            var rawAfterColon = t.RawColon + 1 < t.Start + t.Length ? text[t.RawColon + 1] : '\0';
            if (rawAfterColon is '<' or '>' or '=')
            {
                Fail(SearchErrors.BadOperator);
                return null;
            }

            if (value.IsEmpty)
            {
                Fail(SearchErrors.BadValue);
                return null;
            }

            return new NamePredicate(value.ToString());
        }

        private Predicate? ParseType(ReadOnlySpan<char> value)
        {
            if (StartsWithOperator(value))
            {
                Fail(SearchErrors.BadOperator);
                return null;
            }

            if (value.Equals("image", StringComparison.OrdinalIgnoreCase)) return new TypePredicate(TypeFilter.Image, null);
            if (value.Equals("video", StringComparison.OrdinalIgnoreCase)) return new TypePredicate(TypeFilter.Video, null);
            if (value.Equals("animation", StringComparison.OrdinalIgnoreCase)) return new TypePredicate(TypeFilter.Animation, null);

            if (value.Length is >= 1 and <= 16)
            {
                var ok = true;
                foreach (var c in value)
                {
                    if (!(char.IsAsciiDigit(c) || char.IsAsciiLetter(c))) { ok = false; break; }
                }

                if (ok)
                {
                    var format = value.ToString().ToLowerInvariant();
                    format = format switch { "jpeg" => "jpg", "tif" => "tiff", _ => format };
                    return new TypePredicate(TypeFilter.Format, format);
                }
            }

            Fail(SearchErrors.BadValue);
            return null;
        }

        private Predicate? ParseHash(HashAlgoFilter algo, int digits, ReadOnlySpan<char> value)
        {
            if (StartsWithOperator(value))
            {
                Fail(SearchErrors.BadOperator);
                return null;
            }

            if (value.Length != digits)
            {
                Fail(SearchErrors.BadHash);
                return null;
            }

            foreach (var c in value)
            {
                if (!char.IsAsciiHexDigit(c))
                {
                    Fail(SearchErrors.BadHash);
                    return null;
                }
            }

            return new HashPredicate(algo, Convert.FromHexString(value));
        }

        // ---- operators and numbers ----

        private static bool StartsWithOperator(ReadOnlySpan<char> v) => !v.IsEmpty && v[0] is '<' or '>' or '=';

        /// <summary>Strips a leading operator: <c>&lt;=</c>, <c>&gt;=</c>, <c>&lt;</c>, <c>&gt;</c>, <c>=</c>; none means <c>=</c>.</summary>
        private static CompareOp TakeOperator(ref ReadOnlySpan<char> v)
        {
            if (v.StartsWith("<=")) { v = v[2..]; return CompareOp.Le; }
            if (v.StartsWith(">=")) { v = v[2..]; return CompareOp.Ge; }
            if (v.StartsWith("<")) { v = v[1..]; return CompareOp.Lt; }
            if (v.StartsWith(">")) { v = v[1..]; return CompareOp.Gt; }
            if (v.StartsWith("=")) { v = v[1..]; return CompareOp.Eq; }
            return CompareOp.Eq;
        }

        /// <summary>Splits <c>^\d+(\.\d+)?</c> off the front. False when the value does not start with a number.</summary>
        private static bool TakeNumber(ref ReadOnlySpan<char> v, out ReadOnlySpan<char> number, out int integerDigits)
        {
            var i = 0;
            while (i < v.Length && char.IsAsciiDigit(v[i])) i++;
            integerDigits = i;
            if (i == 0)
            {
                number = default;
                return false;
            }

            if (i + 1 < v.Length && v[i] == '.' && char.IsAsciiDigit(v[i + 1]))
            {
                i++;
                while (i < v.Length && char.IsAsciiDigit(v[i])) i++;
            }

            number = v[..i];
            v = v[i..];
            return true;
        }

        private Predicate? ParseCompare(CompareField field, ReadOnlySpan<char> value)
        {
            var op = TakeOperator(ref value);
            if (!TakeNumber(ref value, out var number, out var integerDigits) || integerDigits > 19)
            {
                Fail(SearchErrors.BadValue);
                return null;
            }

            long unit;
            switch (field)
            {
                case CompareField.Width or CompareField.Height:
                    unit = value.IsEmpty || value.Equals("px", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
                    break;
                case CompareField.SizeBytes:
                    unit = value.IsEmpty ? 1 : UnitOf(value, ("b", 1), ("kb", 1L << 10), ("mb", 1L << 20), ("gb", 1L << 30));
                    break;
                default:
                    unit = value.IsEmpty ? 1_000 : UnitOf(value, ("ms", 1), ("s", 1_000), ("m", 60_000), ("h", 3_600_000));
                    break;
            }

            // At most 19 integer digits times a unit under 2^32 stays inside decimal's range, so no exceptions here.
            if (unit == 0
                || !decimal.TryParse(number, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount))
            {
                Fail(SearchErrors.BadValue);
                return null;
            }

            var scaled = Math.Round(amount * unit, MidpointRounding.AwayFromZero);
            if (scaled > long.MaxValue)
            {
                Fail(SearchErrors.BadValue);
                return null;
            }

            return new ComparePredicate(field, op, (long)scaled, TypedPrecision(unit, number));
        }

        /// <summary>
        /// The precision of an equality: the unit's size for a whole number (<c>size:2mb</c> rounds to the megabyte), and for
        /// a number with decimals the unit's size divided by ten for each decimal digit typed (<c>size:1.5mb</c> rounds to
        /// 0.1 MB: 104,858 bytes; <c>duration:1.25s</c> to 10 ms), never below 1 (which compares exactly).
        /// </summary>
        private static long TypedPrecision(long unit, ReadOnlySpan<char> number)
        {
            var point = number.IndexOf('.');
            if (point < 0) return unit;
            var precision = (decimal)unit;
            for (var digits = number.Length - point - 1; digits > 0 && precision >= 1; digits--) precision /= 10;
            return Math.Max(1, (long)Math.Round(precision, MidpointRounding.AwayFromZero));
        }

        private static long UnitOf(ReadOnlySpan<char> suffix, params (string Name, long Size)[] units)
        {
            foreach (var (name, size) in units)
            {
                if (suffix.Equals(name, StringComparison.OrdinalIgnoreCase)) return size;
            }

            return 0;
        }

        // ---- imported: ----

        private Predicate? ParseImported(ReadOnlySpan<char> value)
        {
            var op = TakeOperator(ref value);

            // A span: digits and one of d, w, m, y.
            if (value.Length >= 2 && char.IsAsciiLetter(value[^1]) && value[..^1].IndexOfAnyExceptInRange('0', '9') < 0)
            {
                return ParseSpan(op, value[..^1], char.ToLowerInvariant(value[^1]));
            }

            if (value.Length == 10
                && DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                && day.Year is >= 1900 and <= 9000)
            {
                var start = LocalDayStartMs(day);
                var next = LocalDayStartMs(day.AddDays(1));
                return op switch
                {
                    CompareOp.Gt => new ImportedPredicate(next, long.MaxValue),
                    CompareOp.Ge => new ImportedPredicate(start, long.MaxValue),
                    CompareOp.Lt => new ImportedPredicate(long.MinValue, start),
                    CompareOp.Le => new ImportedPredicate(long.MinValue, next),
                    _ => new ImportedPredicate(start, next),
                };
            }

            Fail(SearchErrors.BadDate);
            return null;
        }

        private Predicate? ParseSpan(CompareOp op, ReadOnlySpan<char> digits, char unit)
        {
            if (unit is not ('d' or 'w' or 'm' or 'y'))
            {
                Fail(SearchErrors.BadDate);
                return null;
            }

            if (digits.Length > MaxSpanDigits)
            {
                Fail(SearchErrors.BadValue);
                return null;
            }

            var n = int.Parse(digits, NumberStyles.None, CultureInfo.InvariantCulture);
            long cutoff;
            try
            {
                cutoff = unit switch
                {
                    'd' => now.AddDays(-n).ToUnixTimeMilliseconds(),
                    'w' => now.AddDays(-7.0 * n).ToUnixTimeMilliseconds(),
                    _ => LocalToUtcMs(TimeZoneInfo.ConvertTime(now, zone).DateTime.AddMonths(unit == 'm' ? -n : -12 * n)),
                };
            }
            catch (ArgumentOutOfRangeException)
            {
                // A span that reaches before the year 1: far beyond any history.
                Fail(SearchErrors.BadValue);
                return null;
            }

            // "older than" is >, >=; "within" is =, <, <=. Both are half-open at the cutoff.
            return op is CompareOp.Gt or CompareOp.Ge
                ? new ImportedPredicate(long.MinValue, cutoff)
                : new ImportedPredicate(cutoff, long.MaxValue);
        }

        private long LocalDayStartMs(DateOnly day) => LocalToUtcMs(day.ToDateTime(TimeOnly.MinValue));

        /// <summary>A local time as UTC Unix ms. A time inside a DST gap moves to the first valid local time after the gap.</summary>
        private long LocalToUtcMs(DateTime local)
        {
            local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
            for (var i = 0; i < 24 * 60 && zone.IsInvalidTime(local); i++) local = local.AddMinutes(1);
            var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
            return new DateTimeOffset(utc, TimeSpan.Zero).ToUnixTimeMilliseconds();
        }
    }
}
