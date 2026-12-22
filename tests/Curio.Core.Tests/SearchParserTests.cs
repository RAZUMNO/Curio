using System.Diagnostics;
using System.Globalization;
using System.Text;
using Curio.Core.Search;
using Curio.Core.Tags;

namespace Curio.Core.Tests;

public class SearchParserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private const string Md5 = "0123456789abcdef0123456789abcdef";
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    // ---- rendering: a compact, serializable form of an AST, so tables can be strings ----

    private static string Render(SearchNode? node) => node switch
    {
        null => "null",
        AndNode a => "and(" + string.Join(",", a.Terms.Select(Render)) + ")",
        OrNode o => "or(" + string.Join(",", o.Terms.Select(Render)) + ")",
        NotNode n => "not(" + Render(n.Term) + ")",
        PredicateNode p => Render(p.Predicate),
        _ => throw new InvalidOperationException(node.GetType().Name),
    };

    private static string Render(Predicate p) => p switch
    {
        TypePredicate { Filter: TypeFilter.Format } t => "type:fmt:" + t.Format,
        TypePredicate t => "type:" + t.Filter.ToString().ToLowerInvariant(),
        ComparePredicate c => $"{Field(c.Field)}{Op(c.Op)}{c.Value}/{c.Unit}",
        StatusPredicate s => s.Status.ToString().ToLowerInvariant(),
        ImportedPredicate i => $"imported[{Ms(i.FromMs)},{Ms(i.ToMs)})",
        HashPredicate h => $"{h.Algo.ToString().ToLowerInvariant()}:{Convert.ToHexStringLower(h.Hash)}",
        NamePredicate n => $"name:[{n.Text}]",
        TagPredicate t => $"tag:[{Prefix(t.Group)}{t.Name}]",
        TagPatternPredicate t => $"pattern:{Prefix(t.Group)}[{string.Join(",", t.Parts)}]",
        TagCountPredicate c => $"tags{Op(c.Op)}{c.Value}",
        RatingPredicate r => "rating:" + (r.Rating?.ToString().ToLowerInvariant() ?? "none"),
        FolderPredicate f => f.Path is null ? "folder:none" : $"folder:[{string.Join(",", f.Path)}]",
        _ => throw new InvalidOperationException(p.GetType().Name),
    };

    // A space after the group: "artist wlop" is the tag wlop in artist, "artist:wlop" a general tag with a colon.
    private static string Prefix(string? group) => group is null ? "" : group + " ";

    private static string Field(CompareField f) => f switch
    {
        CompareField.Width => "width",
        CompareField.Height => "height",
        CompareField.SizeBytes => "size",
        _ => "duration",
    };

    private static string Op(CompareOp op) => op switch
    {
        CompareOp.Eq => "=",
        CompareOp.Lt => "<",
        CompareOp.Gt => ">",
        CompareOp.Le => "<=",
        _ => ">=",
    };

    private static string Ms(long ms) => ms == long.MinValue ? "min"
        : ms == long.MaxValue ? "max"
        : DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static ParseResult ParseUtc(string text) => SearchParser.Parse(text, Now, TimeZoneInfo.Utc);

    // ---- valid queries ----

    public static TheoryData<string, string> ValidQueries => new()
    {
        { "", "and()" },
        { "   \t ", "and()" },
        { "inbox", "and(inbox)" },
        { "ARCHIVED", "and(archived)" },
        { "TrAsHeD", "and(trashed)" },
        { "-inbox", "and(not(inbox))" },
        { "type:image", "and(type:image)" },
        { "TYPE:Video", "and(type:video)" },
        { "type:animation", "and(type:animation)" },
        { "type:png", "and(type:fmt:png)" },
        { "type:JPEG", "and(type:fmt:jpg)" },
        { "type:jpg", "and(type:fmt:jpg)" },
        { "type:tif", "and(type:fmt:tiff)" },
        { "type:TIFF", "and(type:fmt:tiff)" },
        { "type:webp", "and(type:fmt:webp)" },
        { "type:svg", "and(type:fmt:svg)" },
        { "width:1000", "and(width=1000/1)" },
        { "width:>1000", "and(width>1000/1)" },
        { "width:=640", "and(width=640/1)" },
        { "width:<100", "and(width<100/1)" },
        { "width:640px", "and(width=640/1)" },
        { "height:<=480", "and(height<=480/1)" },
        { "HEIGHT:>=720", "and(height>=720/1)" },
        { "size:100", "and(size=100/1)" },
        { "size:512b", "and(size=512/1)" },
        { "size:2KB", "and(size=2048/1024)" },
        { "size:1.5mb", "and(size=1572864/104858)" },
        { "size:1gb", "and(size=1073741824/1073741824)" },
        { "size:<=2mb", "and(size<=2097152/1048576)" },
        { "duration:90", "and(duration=90000/1000)" },
        { "duration:250ms", "and(duration=250/1)" },
        { "duration:30s", "and(duration=30000/1000)" },
        { "duration:>2m", "and(duration>120000/60000)" },
        { "duration:1.5h", "and(duration=5400000/360000)" },
        { "duration:>=1H", "and(duration>=3600000/3600000)" },
        { "imported:2026-12-01", "and(imported[2026-12-01T00:00:00Z,2026-12-02T00:00:00Z))" },
        { "imported:>2026-12-01", "and(imported[2026-12-02T00:00:00Z,max))" },
        { "imported:>=2026-12-01", "and(imported[2026-12-01T00:00:00Z,max))" },
        { "imported:<2026-12-01", "and(imported[min,2026-12-01T00:00:00Z))" },
        { "imported:<=2026-12-01", "and(imported[min,2026-12-02T00:00:00Z))" },
        { "imported:7d", "and(imported[2026-12-14T12:00:00Z,max))" },
        { "imported:2W", "and(imported[2026-12-07T12:00:00Z,max))" },
        { "imported:3m", "and(imported[2026-09-21T12:00:00Z,max))" },
        { "imported:1y", "and(imported[2025-12-21T12:00:00Z,max))" },
        { "imported:>7d", "and(imported[min,2026-12-14T12:00:00Z))" },
        { "imported:>=7d", "and(imported[min,2026-12-14T12:00:00Z))" },
        { "imported:<7d", "and(imported[2026-12-14T12:00:00Z,max))" },
        { "imported:<=7d", "and(imported[2026-12-14T12:00:00Z,max))" },
        { "md5:" + Md5, "and(md5:" + Md5 + ")" },
        { "SHA256:" + Sha.ToUpperInvariant(), "and(sha256:" + Sha + ")" },
        { "pixel:" + Sha, "and(pixel:" + Sha + ")" },
        { "name:cat", "and(name:[cat])" },
        { "Name:Cat", "and(name:[Cat])" },
        { "name:cat dog", "and(name:[cat],tag:[dog])" },
        { "name:\"cat dog\"", "and(name:[cat dog])" },
        { "name:\"say \\\"hi\\\"\"", "and(name:[say \"hi\"])" },
        { "name:\"a\\\\b\"", "and(name:[a\\b])" },
        { "name:a:b", "and(name:[a:b])" },
        { "name:\"a|(b)\"", "and(name:[a|(b)])" },
        { "cat", "and(tag:[cat])" },
        { ":x", "and(tag:[:x])" },
        { "-", "and(tag:[-])" },
        { "a b", "and(tag:[a],tag:[b])" },
        { "a   b\tc", "and(tag:[a],tag:[b],tag:[c])" },
        { "(a|b)", "and(or(tag:[a],tag:[b]))" },
        { "( a | b )", "and(or(tag:[a],tag:[b]))" },
        { "-( a | b )", "and(not(or(tag:[a],tag:[b])))" },
        { "( a b )", "and(tag:[a],tag:[b])" },
        { "(a)", "and(tag:[a])" },
        { "-(a)", "and(not(tag:[a]))" },
        { "-( a b )", "and(not(and(tag:[a],tag:[b])))" },
        { "((a b) c)", "and(tag:[a],tag:[b],tag:[c])" },
        { "((a|b)|c)", "and(or(or(tag:[a],tag:[b]),tag:[c]))" },
        { "(a b | c)", "and(or(and(tag:[a],tag:[b]),tag:[c]))" },
        { "(a|b|c)", "and(or(tag:[a],tag:[b],tag:[c]))" },
        { "a(b)c", "and(tag:[a(b)c])" },
        { "(a)-b", "and(tag:[a],not(tag:[b]))" },
        { "(type:image | type:video) width:>1000", "and(or(type:image,type:video),width>1000/1)" },
        { "-type:video", "and(not(type:video))" },
        { "-(-a)", "and(not(not(tag:[a])))" },
        { "--a", "and(not(tag:[-a]))" },
        { "a-b", "and(tag:[a-b])" },
    };

    [Theory]
    [MemberData(nameof(ValidQueries))]
    public void Parses_valid_queries(string input, string expected)
    {
        var result = ParseUtc(input);
        Assert.All(result.Chips, c => Assert.Null(c.ErrorCode));
        Assert.Equal(expected, Render(result.Query));
    }

    // ---- errors ----

    public static TheoryData<string, string, int, int> ErrorQueries => new()
    {
        { "foo:>5", SearchErrors.UnknownPredicate, 0, 6 },
        { "url:x", SearchErrors.UnknownPredicate, 0, 5 },
        { "width:", SearchErrors.BadValue, 0, 6 },
        { "width:abc", SearchErrors.BadValue, 0, 9 },
        { "width:>", SearchErrors.BadValue, 0, 7 },
        { "width:1.", SearchErrors.BadValue, 0, 8 },
        { "width:.5", SearchErrors.BadValue, 0, 8 },
        { "width:10kb", SearchErrors.BadValue, 0, 10 },
        { "size:5q", SearchErrors.BadValue, 0, 7 },
        { "duration:5d", SearchErrors.BadValue, 0, 11 },
        { "type:", SearchErrors.BadValue, 0, 5 },
        { "type:j!g", SearchErrors.BadValue, 0, 8 },
        { "type:abcdefghijklmnopq", SearchErrors.BadValue, 0, 22 },
        { "name:", SearchErrors.BadValue, 0, 5 },
        { "name:\"\"", SearchErrors.BadValue, 0, 7 },
        { "size:99999999999gb", SearchErrors.BadValue, 0, 18 },
        { "type:>image", SearchErrors.BadOperator, 0, 11 },
        { "name:>x", SearchErrors.BadOperator, 0, 7 },
        { "md5:>" + Md5, SearchErrors.BadOperator, 0, 37 },
        { "sha256:<=" + Sha, SearchErrors.BadOperator, 0, 73 },
        { "md5:abc", SearchErrors.BadHash, 0, 7 },
        { "md5:", SearchErrors.BadHash, 0, 4 },
        { "pixel:" + Md5, SearchErrors.BadHash, 0, 38 },
        { "sha256:" + Md5 + "zz", SearchErrors.BadHash, 0, 41 },
        { "imported:2026-13-01", SearchErrors.BadDate, 0, 19 },
        { "imported:2026-02-30", SearchErrors.BadDate, 0, 19 },
        { "imported:2026-1-5", SearchErrors.BadDate, 0, 17 },
        { "imported:yesterday", SearchErrors.BadDate, 0, 18 },
        { "imported:", SearchErrors.BadDate, 0, 9 },
        { "imported:7x", SearchErrors.BadDate, 0, 11 },
        { "(a | b", SearchErrors.UnbalancedGroup, 0, 6 },
        { "a (b (c) d", SearchErrors.UnbalancedGroup, 2, 8 },
        { "a )", SearchErrors.UnbalancedGroup, 2, 1 },
        { "a | b", SearchErrors.UnbalancedGroup, 2, 1 },
        { "name:\"abc", SearchErrors.UnbalancedQuote, 0, 9 },
        { "a name:\"abc d) e", SearchErrors.UnbalancedQuote, 2, 14 },
        { "(a | name:\"x)", SearchErrors.UnbalancedQuote, 0, 13 },
        { "()", SearchErrors.EmptyGroup, 0, 2 },
        { "( )", SearchErrors.EmptyGroup, 0, 3 },
        { "( a | )", SearchErrors.EmptyGroup, 0, 7 },
        { "(|a)", SearchErrors.EmptyGroup, 0, 4 },
        { "-()", SearchErrors.EmptyGroup, 0, 3 },
        { "(a (b | ))", SearchErrors.EmptyGroup, 0, 10 },
    };

    [Theory]
    [MemberData(nameof(ErrorQueries))]
    public void Reports_each_error_code(string input, string code, int start, int length)
    {
        var result = ParseUtc(input);
        Assert.Null(result.Query);
        var bad = Assert.Single(result.Chips, c => c.ErrorCode is not null);
        Assert.Equal(code, bad.ErrorCode);
        Assert.Equal(start, bad.Start);
        Assert.Equal(length, bad.Length);
        Assert.Equal(input.Substring(start, length), bad.Text);
    }

    [Fact]
    public void The_first_error_inside_a_term_wins()
    {
        // The group holds a bad value and then an empty group: the bad value comes first.
        var result = ParseUtc("( width:x | ( ) )");
        Assert.Equal(SearchErrors.BadValue, Assert.Single(result.Chips).ErrorCode);
        // A bad operator is reported before the value is looked at.
        Assert.Equal(SearchErrors.BadOperator, Assert.Single(ParseUtc("md5:>zz").Chips).ErrorCode);
    }

    [Fact]
    public void A_bad_term_does_not_hide_the_other_chips()
    {
        var result = ParseUtc("type:video width:x inbox");
        Assert.Null(result.Query);
        Assert.Collection(result.Chips,
            c => { Assert.Equal((0, 10, "type:video", null), (c.Start, c.Length, c.Text, c.ErrorCode)); },
            c => { Assert.Equal((11, 7, "width:x", SearchErrors.BadValue), (c.Start, c.Length, c.Text, c.ErrorCode)); },
            c => { Assert.Equal((19, 5, "inbox", null), (c.Start, c.Length, c.Text, c.ErrorCode)); });
    }

    // ---- chips ----

    [Fact]
    public void Chips_cover_top_level_terms()
    {
        var result = ParseUtc("type:video ( a | b ) -inbox");
        Assert.Collection(result.Chips,
            c => Assert.Equal(new SearchChip(0, 10, "type:video", null), c),
            c => Assert.Equal(new SearchChip(11, 9, "( a | b )", null), c),
            c => Assert.Equal(new SearchChip(21, 6, "-inbox", null), c));
    }

    [Fact]
    public void Chip_text_is_the_raw_input_slice()
    {
        var result = ParseUtc("  name:\"a \\\"b\\\"\"  Type:JPEG ");
        Assert.Collection(result.Chips,
            c => Assert.Equal(new SearchChip(2, 14, "name:\"a \\\"b\\\"\"", null), c),
            c => Assert.Equal(new SearchChip(18, 9, "Type:JPEG", null), c));
    }

    // ---- tags (spec §5.1) ----

    private static void AssertParses(string input, string expected, SearchVocabulary? vocabulary = null)
    {
        var result = SearchParser.Parse(input, Now, TimeZoneInfo.Utc, vocabulary);
        Assert.All(result.Chips, c => Assert.Null(c.ErrorCode));
        Assert.Equal(expected, Render(result.Query));
    }

    private static void AssertFails(string input, string code, SearchVocabulary? vocabulary = null)
    {
        var result = SearchParser.Parse(input, Now, TimeZoneInfo.Utc, vocabulary);
        Assert.Null(result.Query);
        var chip = Assert.Single(result.Chips);
        Assert.Equal((code, input), (chip.ErrorCode, chip.Text));
    }

    [Theory]
    [InlineData("saber", "tag:[saber]")]
    [InlineData("SABER", "tag:[saber]")]
    [InlineData("Artist:\"Greg Rutkowski\"", "tag:[artist greg_rutkowski]")]
    [InlineData("character:saber", "tag:[character saber]")]
    [InlineData("artist:re:zero", "tag:[artist re:zero]")]
    [InlineData("artist:>5", "tag:[artist >5]")]
    [InlineData("re:zero", "tag:[re:zero]")]
    [InlineData("http://x", "tag:[http://x]")]
    [InlineData("foo:\">5\"", "tag:[foo:>5]")]
    [InlineData("tag:\"type:soul\"", "tag:[type:soul]")]
    [InlineData("tag:type:soul", "tag:[type:soul]")]
    [InlineData("TAG:inbox", "tag:[inbox]")]
    [InlineData("\"inbox\"", "tag:[inbox]")]
    [InlineData("tag:rating:e", "tag:[rating:e]")]
    [InlineData("tag:artist:wlop", "tag:[artist wlop]")]
    [InlineData("\"artist:wlop\"", "tag:[artist wlop]")]
    [InlineData(":d", "tag:[:d]")]
    [InlineData("-_-", "tag:[-_-]")]
    [InlineData("\":)\"", "tag:[:)]")]
    [InlineData("tag:\"___\"", "tag:[___]")]
    [InlineData("-saber", "not(tag:[saber])")]
    [InlineData("-\"-_-\"", "not(tag:[-_-])")]
    [InlineData("--_-", "not(tag:[-_-])")]
    [InlineData("-artist:wlop", "not(tag:[artist wlop])")]
    public void Words_are_tags(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    public static TheoryData<string> OverlongPatterns => new()
    {
        new string('a', 201) + "*",
        new string('a', 100) + "*" + new string('b', 101),
        "artist:*" + new string('a', 201),
        new string('\uFDFA', 4_000) + "*",   // NFKC makes 18 characters of each: SQLite refused it as "pattern too complex"
    };

    [Theory]
    [MemberData(nameof(OverlongPatterns))]
    public void A_pattern_longer_than_a_name_is_a_bad_value(string input) => AssertFails(input, SearchErrors.BadValue);

    [Fact]
    public void A_pattern_as_long_as_a_name_is_read()
    {
        var result = SearchParser.Parse(new string('a', 100) + "*" + new string('b', 100), Now, TimeZoneInfo.Utc);
        Assert.All(result.Chips, c => Assert.Null(c.ErrorCode));
    }

    [Fact]
    public void Only_a_known_group_is_a_prefix()
    {
        var vocabulary = new SearchVocabulary(new HashSet<string> { "re" });
        AssertParses("re:zero", "and(tag:[re zero])", vocabulary);
        AssertParses("re\uFF1Azero", "and(tag:[re zero])", vocabulary);
        AssertParses("artist:wlop", "and(tag:[artist:wlop])", vocabulary);
    }

    [Fact]
    public void The_built_in_groups() =>
        Assert.Equal(["artist", "character", "meta", "series"], SearchVocabulary.BuiltIn.Groups.Order(StringComparer.Ordinal));

    [Theory]
    [InlineData("artist\uFF1Awlop", "tag:[artist wlop]")]                 // full-width colon, Japanese input
    [InlineData("\uFF41\uFF52\uFF54\uFF49\uFF53\uFF54\uFF1Awlop", "tag:[artist wlop]")]
    [InlineData("artist\uFE55wlop", "tag:[artist wlop]")]                 // the other forms that NFKC folds to ':'
    [InlineData("artist\uFE13wlop", "tag:[artist wlop]")]
    [InlineData("\"artist\uFF1Awlop\"", "tag:[artist wlop]")]
    [InlineData("tag\uFF1Aartist\uFF1Awlop", "tag:[artist wlop]")]
    [InlineData("artist\uFF1A*", "pattern:artist [,]")]
    [InlineData("re\uFF1Azero", "tag:[re:zero]")]
    [InlineData("type\uFF1Apng", "type:fmt:png")]
    [InlineData("width\uFF1A>5", "width>5/1")]
    [InlineData("name\uFF1Aa\uFF1Ab", "name:[a\uFF1Ab]")]
    [InlineData("tags\uFF1A0", "tags=0")]
    [InlineData("rating\uFF1Ae", "rating:explicit")]
    public void A_full_width_colon_is_a_colon(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    [Theory]
    [InlineData("foo\uFF1A>5", SearchErrors.UnknownPredicate)]
    [InlineData("url\uFF1Ax", SearchErrors.UnknownPredicate)]
    [InlineData("name\uFF1A>x", SearchErrors.BadOperator)]
    public void A_full_width_colon_gives_the_same_errors(string input, string code) => AssertFails(input, code);

    [Theory]
    [InlineData("url:x")]
    [InlineData("foo:>5")]
    [InlineData("foo:<=a")]
    [InlineData("foo:=a")]
    public void Unknown_predicates(string input) => AssertFails(input, SearchErrors.UnknownPredicate);

    [Theory]
    [InlineData("tag:")]
    [InlineData("tag:\"  \"")]
    [InlineData("artist:")]
    [InlineData("artist:\"\"")]
    [InlineData("\"\"")]
    [InlineData("\u202e")]
    public void A_name_that_is_empty_after_cleaning_is_a_bad_value(string input) => AssertFails(input, SearchErrors.BadValue);

    [Fact]
    public void A_name_longer_than_any_tag_is_a_bad_value()
    {
        AssertParses(new string('a', 200), "and(tag:[" + new string('a', 200) + "])");
        AssertFails(new string('a', 201), SearchErrors.BadValue);
    }

    // ---- folders ----

    [Theory]
    [InlineData("folder:Fate/Saber", "folder:[Fate,Saber]")]
    [InlineData("FOLDER:Fate", "folder:[Fate]")]
    [InlineData("folder\uFF1AFate", "folder:[Fate]")]
    [InlineData("folder:\"My pictures/2024\"", "folder:[My pictures,2024]")]
    [InlineData("-folder:fate", "not(folder:[fate])")]
    [InlineData("folder:none", "folder:none")]
    [InlineData("folder:NONE", "folder:none")]
    [InlineData("folder:/none", "folder:[none]")]
    [InlineData("folder:none/x", "folder:[none,x]")]
    [InlineData("folder:/Fate/Saber/", "folder:[Fate,Saber]")]
    [InlineData("folder:*a*", "folder:[*a*]")]
    [InlineData("folder:a:b", "folder:[a:b]")]
    [InlineData("folder:\"<5\"", "folder:[<5]")]
    [InlineData("folder:a(b)", "folder:[a(b)]")]
    [InlineData("tag:folder:x", "tag:[folder:x]")]
    public void Folder_terms(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    [Theory]
    [InlineData("folder:", SearchErrors.BadFolder)]
    [InlineData("folder:\"\"", SearchErrors.BadFolder)]
    [InlineData("folder:/", SearchErrors.BadFolder)]
    [InlineData("folder://a", SearchErrors.BadFolder)]
    [InlineData("folder:a//b", SearchErrors.BadFolder)]
    [InlineData("folder:a//", SearchErrors.BadFolder)]
    [InlineData("folder:\"a/ /b\"", SearchErrors.BadFolder)]
    [InlineData("folder:<5", SearchErrors.BadOperator)]
    [InlineData("folder:>=a", SearchErrors.BadOperator)]
    [InlineData("folder:=a", SearchErrors.BadOperator)]
    [InlineData("folder:\"a", SearchErrors.UnbalancedQuote)]
    public void Folder_errors(string input, string code)
    {
        AssertFails(input, code);
        Assert.Empty(ParseUtc(input).Folders);
    }

    [Fact]
    public void Folder_spans()
    {
        var result = ParseUtc("x -folder:Fate/Saber (folder:\"A b\" | folder:none) foo:>1");

        Assert.Null(result.Query);
        Assert.Collection(result.Folders,
            f =>
            {
                Assert.Equal((1, 3, "folder:Fate/Saber".Length), (f.Chip, f.Start, f.Length));
                Assert.Equal(["Fate", "Saber"], f.Path);
            },
            f =>
            {
                Assert.Equal((2, 22, "folder:\"A b\"".Length), (f.Chip, f.Start, f.Length));
                Assert.Equal(["A b"], f.Path);
            });
    }

    [Fact]
    public void Folder_predicates_compare_by_key()
    {
        var a = new FolderPredicate(["Fate", "Saber"]);
        var b = new FolderPredicate(["FATE", " \uFF33\uFF41\uFF42\uFF45\uFF52"]);

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new FolderPredicate(["Fate"]));
        Assert.NotEqual(a, new FolderPredicate(["Saber", "Fate"]));
        Assert.NotEqual(a, new FolderPredicate(null));
        Assert.Equal(new FolderPredicate(null), new FolderPredicate(null));
        Assert.NotEqual(new FolderPredicate(null), new FolderPredicate([]));
    }

    // ---- patterns ----

    [Theory]
    [InlineData("blue_*", "pattern:[blue_,]")]
    [InlineData("*_eyes", "pattern:[,_eyes]")]
    [InlineData("artist:*", "pattern:artist [,]")]
    [InlineData("a*b*c", "pattern:[a,b,c]")]
    [InlineData("a**b", "pattern:[a,,b]")]
    [InlineData("Blue*", "pattern:[blue,]")]
    [InlineData("_blue*eyes_", "pattern:[blue,eyes]")]
    [InlineData("\"Long  Blue \"*", "pattern:[long_blue_,]")]
    [InlineData("\"a*b\"*", "pattern:[a*b,]")]
    [InlineData("tag:blue_*", "pattern:[blue_,]")]
    [InlineData("tag:artist:w*", "pattern:artist [w,]")]
    [InlineData("artist:\"Greg \"*", "pattern:artist [greg_,]")]
    [InlineData("re:ze*", "pattern:[re:ze,]")]
    [InlineData("ar*tist:x", "pattern:[ar,tist:x]")]
    [InlineData("\"a*b\"", "tag:[a*b]")]
    [InlineData("a\"*\"b", "tag:[a*b]")]
    [InlineData("name:a*b", "name:[a*b]")]
    [InlineData("-blue_*", "not(pattern:[blue_,])")]
    public void Stars_make_a_pattern(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    [Theory]
    [InlineData("*")]
    [InlineData("**")]
    [InlineData("tag:*")]
    [InlineData("_*")]
    [InlineData("\u202e*")]
    public void A_bare_star_is_a_bad_pattern(string input) => AssertFails(input, SearchErrors.BadPattern);

    [Fact]
    public void Patterns_compare_by_their_parts()
    {
        var a = new TagPatternPredicate("artist", ["a", ""]);
        var b = new TagPatternPredicate("artist", new List<string> { "a", "" });
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new TagPatternPredicate(null, ["a", ""]));
        Assert.NotEqual(a, new TagPatternPredicate("artist", ["", "a"]));
    }

    // ---- tags: and rating: ----

    [Theory]
    [InlineData("tags:0", "tags=0")]
    [InlineData("TAGS:<5", "tags<5")]
    [InlineData("tags:>=10", "tags>=10")]
    [InlineData("tags:<=3", "tags<=3")]
    [InlineData("tags:>2", "tags>2")]
    [InlineData("tags:=7", "tags=7")]
    public void Tag_counts(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    [Theory]
    [InlineData("tags:")]
    [InlineData("tags:x")]
    [InlineData("tags:-1")]
    [InlineData("tags:1.5")]
    [InlineData("tags:>")]
    [InlineData("tags:5x")]
    [InlineData("tags:99999999999999999999")]
    public void Bad_tag_counts(string input) => AssertFails(input, SearchErrors.BadValue);

    [Theory]
    [InlineData("rating:g", "general")]
    [InlineData("rating:general", "general")]
    [InlineData("rating:s", "sensitive")]
    [InlineData("rating:Sensitive", "sensitive")]
    [InlineData("rating:q", "questionable")]
    [InlineData("rating:questionable", "questionable")]
    [InlineData("rating:e", "explicit")]
    [InlineData("Rating:Explicit", "explicit")]
    [InlineData("rating:none", "none")]
    public void Ratings(string input, string expected) => AssertParses(input, "and(rating:" + expected + ")");

    [Theory]
    [InlineData("rating:x", SearchErrors.BadValue)]
    [InlineData("rating:", SearchErrors.BadValue)]
    [InlineData("rating:0", SearchErrors.BadValue)]
    [InlineData("rating:<e", SearchErrors.BadOperator)]
    [InlineData("rating:=e", SearchErrors.BadOperator)]
    public void Bad_ratings(string input, string code) => AssertFails(input, code);

    // ---- brackets inside words ----

    [Theory]
    [InlineData("saber_(fate)", "tag:[saber_(fate)]")]
    [InlineData("( saber_(fate) | rin )", "or(tag:[saber_(fate)],tag:[rin])")]
    [InlineData("(saber_(fate))", "tag:[saber_(fate)]")]
    [InlineData("a(b)c", "tag:[a(b)c]")]
    [InlineData("a_((b)|c)", "tag:[a_((b)|c)]")]
    [InlineData("saber_(fa", "tag:[saber_(fa]")]
    [InlineData("-saber_(fate)", "not(tag:[saber_(fate)])")]
    [InlineData("\"x\"(y)", "tag:[x(y)]")]
    public void Brackets_inside_a_word_belong_to_it(string input, string expected) => AssertParses(input, "and(" + expected + ")");

    [Fact]
    public void A_group_is_not_closed_by_a_bracket_of_its_word() => AssertFails("(a_(b)", SearchErrors.UnbalancedGroup);

    [Fact]
    public void A_space_ends_a_word_with_an_open_bracket() => AssertParses("saber_(fa te", "and(tag:[saber_(fa],tag:[te])");

    // ---- where the tag terms are ----

    [Fact]
    public void Tag_terms_have_their_place_in_the_text()
    {
        const string text = "  -artist:\"Greg R\"  ( saber_(fate) | -(rin type:png) ) blue_* rating:e name:x inbox \"a b\"";
        var result = ParseUtc(text);

        Assert.Equal(
            [
                (0, "artist:\"Greg R\"", "artist", "greg_r"),
                (1, "saber_(fate)", (string?)null, "saber_(fate)"),
                (1, "rin", null, "rin"),
                (6, "\"a b\"", null, "a_b"),
            ],
            result.Tags.Select(t => (t.Chip, text.Substring(t.Start, t.Length), t.Group, t.Name)));
    }

    [Fact]
    public void Tag_terms_are_reported_beside_an_error()
    {
        var term = Assert.Single(ParseUtc("width:x saber").Tags);
        Assert.Equal((1, 8, 5, "saber"), (term.Chip, term.Start, term.Length, term.Name));
    }

    // ---- empty text ----

    [Fact]
    public void Empty_text_matches_everything()
    {
        foreach (var text in new[] { "", " ", "\t\r\n  " })
        {
            var result = ParseUtc(text);
            Assert.Equal(new AndNode([]), result.Query);
            Assert.Empty(result.Chips);
            Assert.Empty(result.Tags);
        }
    }

    // ---- imported: local days and spans ----

    // UTC-5 with DST (+1 h) from the second Sunday of March to the first Sunday of November, both at 02:00 local.
    private static TimeZoneInfo UsLikeZone(int transitionHour = 2)
    {
        var start = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, transitionHour, 0, 0), 3, 2, DayOfWeek.Sunday);
        var end = TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, transitionHour, 0, 0), 11, 1, DayOfWeek.Sunday);
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1), start, end);
        return TimeZoneInfo.CreateCustomTimeZone("Curio/Test", TimeSpan.FromHours(-5), "Test", "Test standard", "Test daylight", [rule]);
    }

    private static ImportedPredicate Imported(ParseResult result)
    {
        var and = Assert.IsType<AndNode>(result.Query);
        var node = Assert.IsType<PredicateNode>(Assert.Single(and.Terms));
        return Assert.IsType<ImportedPredicate>(node.Predicate);
    }

    private static string RangeOf(string text, TimeZoneInfo zone, DateTimeOffset? now = null)
    {
        var p = Imported(SearchParser.Parse(text, now ?? Now, zone));
        return $"{Ms(p.FromMs)} {Ms(p.ToMs)} {(p.ToMs - p.FromMs) / 3_600_000.0:0.##}h";
    }

    [Fact]
    public void Imported_day_is_a_local_range()
    {
        var zone = UsLikeZone();
        // A normal day (EDT, UTC-4): 24 h.
        Assert.Equal("2026-06-15T04:00:00Z 2026-06-16T04:00:00Z 24h", RangeOf("imported:2026-06-15", zone));
        // Spring forward, 2026-03-08: midnight is EST (UTC-5), the next midnight is EDT (UTC-4): 23 h.
        Assert.Equal("2026-03-08T05:00:00Z 2026-03-09T04:00:00Z 23h", RangeOf("imported:2026-03-08", zone));
        // Fall back, 2026-11-01: midnight is EDT, the next midnight is EST: 25 h.
        Assert.Equal("2026-11-01T04:00:00Z 2026-11-02T05:00:00Z 25h", RangeOf("imported:2026-11-01", zone));
    }

    [Fact]
    public void Imported_day_operators_use_the_local_day_edges()
    {
        var zone = UsLikeZone();
        Assert.StartsWith("2026-03-09T04:00:00Z max", RangeOf("imported:>2026-03-08", zone));
        Assert.StartsWith("2026-03-08T05:00:00Z max", RangeOf("imported:>=2026-03-08", zone));
        Assert.StartsWith("min 2026-03-08T05:00:00Z", RangeOf("imported:<2026-03-08", zone));
        Assert.StartsWith("min 2026-03-09T04:00:00Z", RangeOf("imported:<=2026-03-08", zone));
    }

    [Fact]
    public void A_day_that_starts_in_a_dst_gap_starts_after_the_gap()
    {
        // Spring forward at 00:00 local: local midnight on 2026-03-08 does not exist, the day starts at 01:00 (EDT = UTC-4).
        var zone = UsLikeZone(transitionHour: 0);
        Assert.Equal("2026-03-08T05:00:00Z 2026-03-09T04:00:00Z 23h", RangeOf("imported:2026-03-08", zone));
    }

    [Fact]
    public void Imported_relative_spans()
    {
        var utc = TimeZoneInfo.Utc;
        Assert.StartsWith("2026-12-14T12:00:00Z max", RangeOf("imported:7d", utc));
        Assert.StartsWith("2026-12-07T12:00:00Z max", RangeOf("imported:2w", utc));
        Assert.StartsWith("2026-09-21T12:00:00Z max", RangeOf("imported:3m", utc));
        Assert.StartsWith("2025-12-21T12:00:00Z max", RangeOf("imported:1y", utc));
        Assert.StartsWith("min 2026-12-14T12:00:00Z", RangeOf("imported:>7d", utc));
        Assert.StartsWith("2026-12-14T12:00:00Z max", RangeOf("imported:<7d", utc));

        // Months across a month end clamp the day: 31 May - 3 months = 28 Feb.
        var may31 = new DateTimeOffset(2026, 5, 31, 12, 0, 0, TimeSpan.Zero);
        Assert.StartsWith("2026-02-28T12:00:00Z max", RangeOf("imported:3m", utc, may31));
        // A leap day - 1 year = 28 Feb.
        var leap = new DateTimeOffset(2024, 2, 29, 12, 0, 0, TimeSpan.Zero);
        Assert.StartsWith("2023-02-28T12:00:00Z max", RangeOf("imported:1y", utc, leap));
    }

    [Fact]
    public void Imported_months_count_local_calendar_months()
    {
        var zone = UsLikeZone();
        // 2026-06-15 12:00Z is 08:00 EDT. Three months back is 2026-03-15 08:00 EDT = 12:00Z; six months back is
        // 2025-12-15 08:00 EST = 13:00Z.
        var now = new DateTimeOffset(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);
        Assert.StartsWith("2026-03-15T12:00:00Z max", RangeOf("imported:3m", zone, now));
        Assert.StartsWith("2025-12-15T13:00:00Z max", RangeOf("imported:6m", zone, now));
    }

    [Fact]
    public void Huge_spans_are_bad_values_not_exceptions()
    {
        foreach (var text in new[] { "imported:99999999y", "imported:999999y", "imported:999999m", "imported:99999999d" })
        {
            var chip = Assert.Single(ParseUtc(text).Chips);
            Assert.Equal(SearchErrors.BadValue, chip.ErrorCode);
        }
    }

    // ---- numbers ----

    private static ComparePredicate Compare(string text)
    {
        var and = Assert.IsType<AndNode>(ParseUtc(text).Query);
        return Assert.IsType<ComparePredicate>(Assert.IsType<PredicateNode>(Assert.Single(and.Terms)).Predicate);
    }

    [Fact]
    public void Size_and_duration_units()
    {
        Assert.Equal(new ComparePredicate(CompareField.SizeBytes, CompareOp.Eq, 1_572_864, 104_858), Compare("size:1.5mb"));
        Assert.Equal(new ComparePredicate(CompareField.SizeBytes, CompareOp.Eq, 100, 1), Compare("size:100"));
        Assert.Equal(new ComparePredicate(CompareField.SizeBytes, CompareOp.Ge, 3L << 30, 1L << 30), Compare("size:>=3GB"));
        Assert.Equal(new ComparePredicate(CompareField.DurationMs, CompareOp.Eq, 90_000, 1_000), Compare("duration:90"));
        Assert.Equal(new ComparePredicate(CompareField.DurationMs, CompareOp.Eq, 250, 1), Compare("duration:250ms"));
        Assert.Equal(new ComparePredicate(CompareField.DurationMs, CompareOp.Lt, 5_400_000, 360_000), Compare("duration:<1.5h"));
        Assert.Equal(new ComparePredicate(CompareField.DurationMs, CompareOp.Eq, 1, 1), Compare("duration:0.0005s")); // 0.5 ms rounds away from zero; four decimals of a second are below a millisecond: exact
        Assert.Equal(new ComparePredicate(CompareField.Width, CompareOp.Gt, 1000, 1), Compare("width:>1000"));
    }

    [Theory]
    [InlineData("size:1.5mb", 1_572_864, 104_858)]        // one decimal: ±0.05 MB
    [InlineData("size:1.50mb", 1_572_864, 10_486)]        // typing the zero is typing the precision
    [InlineData("size:2.0mb", 2_097_152, 104_858)]
    [InlineData("size:2mb", 2_097_152, 1_048_576)]        // an integer keeps the unit's size
    [InlineData("size:100", 100, 1)]
    [InlineData("duration:1.25s", 1_250, 10)]             // two decimals of a second: ±5 ms
    [InlineData("duration:1.5s", 1_500, 100)]
    [InlineData("duration:1.5h", 5_400_000, 360_000)]
    [InlineData("duration:2.5", 2_500, 100)]              // a bare number is seconds
    [InlineData("duration:1.5ms", 2, 1)]                  // never below 1
    [InlineData("duration:0.0005s", 1, 1)]
    [InlineData("size:1.5b", 2, 1)]
    [InlineData("width:100.5", 101, 1)]
    public void Decimals_set_the_precision_of_equality(string text, long value, long unit)
    {
        var c = Compare(text);
        Assert.Equal(CompareOp.Eq, c.Op);
        Assert.Equal((value, unit), (c.Value, c.Unit));
    }

    [Fact]
    public void A_decimal_with_many_digits_is_exact_and_never_throws()
    {
        var c = Compare("size:1." + new string('5', 40) + "mb");
        Assert.Equal(1, c.Unit);
    }

    [Fact]
    public void Overflow_is_bad_value()
    {
        foreach (var text in new[]
                 {
                     "size:99999999999gb", "width:99999999999999999999", "duration:9999999999999999h",
                     "size:" + new string('9', 400), "height:1" + new string('0', 30),
                 })
        {
            var chip = Assert.Single(ParseUtc(text).Chips);
            Assert.Equal(SearchErrors.BadValue, chip.ErrorCode);
        }
        // The largest value that fits is accepted.
        Assert.Equal(long.MaxValue, Compare("width:9223372036854775807").Value);
        Assert.Equal(SearchErrors.BadValue, Assert.Single(ParseUtc("width:9223372036854775808").Chips).ErrorCode);
    }

    // ---- hashes ----

    [Theory]
    [InlineData("md5", 31, false)]
    [InlineData("md5", 32, true)]
    [InlineData("md5", 33, false)]
    [InlineData("sha256", 63, false)]
    [InlineData("sha256", 64, true)]
    [InlineData("sha256", 65, false)]
    [InlineData("pixel", 63, false)]
    [InlineData("pixel", 64, true)]
    [InlineData("pixel", 32, false)]
    public void Hash_lengths(string name, int digits, bool valid)
    {
        foreach (var hex in new[] { new string('a', digits), new string('A', digits), new string('7', digits) })
        {
            var chip = Assert.Single(ParseUtc($"{name}:{hex}").Chips);
            Assert.Equal(valid ? null : SearchErrors.BadHash, chip.ErrorCode);
        }
    }

    [Fact]
    public void Hash_predicates_compare_by_bytes()
    {
        var a = new HashPredicate(HashAlgoFilter.Md5, Convert.FromHexString(Md5));
        var b = new HashPredicate(HashAlgoFilter.Md5, Convert.FromHexString(Md5));
        Assert.NotSame(a.Hash, b.Hash);
        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, new HashPredicate(HashAlgoFilter.Pixel, Convert.FromHexString(Md5)));
        Assert.NotEqual(a, new HashPredicate(HashAlgoFilter.Md5, Convert.FromHexString(Md5.Replace('0', '1'))));
        Assert.Equal(new AndNode([new PredicateNode(a)]), ParseUtc("md5:" + Md5.ToUpperInvariant()).Query);
    }

    // ---- limits and robustness ----

    private static void AssertTooComplex(string input)
    {
        var result = ParseUtc(input);
        Assert.Null(result.Query);
        var chip = Assert.Single(result.Chips);
        Assert.Equal(SearchErrors.TooComplex, chip.ErrorCode);
        Assert.Equal(0, chip.Start);
        Assert.Equal(input.Length, chip.Length);
        Assert.Equal(input, chip.Text);
    }

    [Fact]
    public void Too_complex_input()
    {
        AssertTooComplex(string.Concat(Enumerable.Repeat("a ", 2_500)));                        // 5,000 chars
        AssertTooComplex(string.Concat(Enumerable.Repeat("a ", 300)));                          // 300 terms
        AssertTooComplex(new string('(', 20) + "a" + new string(')', 20));                      // 20 deep
        AssertTooComplex(new string('(', 17) + "a" + new string(')', 17));                      // one too deep
        AssertTooComplex(string.Concat(Enumerable.Repeat("-(", 17)) + "a" + new string(')', 17));
        AssertTooComplex(new string('(', 5_000));
        AssertTooComplex(new string('"', 4_097));
    }

    [Fact]
    public void The_limits_themselves_are_allowed()
    {
        Assert.NotNull(ParseUtc("name:" + new string('a', 4_091)).Query);                       // 4,096 chars
        Assert.NotNull(ParseUtc(string.Join(' ', Enumerable.Repeat("a", 256))).Query);          // 256 terms
        Assert.Null(ParseUtc(string.Join(' ', Enumerable.Repeat("a", 257))).Query);
        Assert.Equal(SearchErrors.TooComplex, Assert.Single(ParseUtc(string.Join(' ', Enumerable.Repeat("a", 257))).Chips).ErrorCode);
        Assert.NotNull(ParseUtc(new string('(', 16) + "a" + new string(')', 16)).Query);     // 16 deep
    }

    [Fact]
    public void Parses_long_input_quickly()
    {
        var random = new Random(20261221);
        var chars = new char[4_096];
        for (var i = 0; i < chars.Length; i++) chars[i] = (char)random.Next(32, 127);
        var text = new string(chars);

        var (best, result) = BestOfFive(text);

        Assert.NotEmpty(result.Chips);
        Assert.True(best < 50, $"took {best} ms at best of five");
    }

    /// <summary>
    /// The fastest of five parses (after a warm-up): a garbage-collection pause or a preempted thread on a slow CI runner
    /// slows one run, while a parser with a super-linear path is slow in every run. The 50 ms budget stays.
    /// </summary>
    private static (long BestMs, ParseResult Result) BestOfFive(string text)
    {
        var result = ParseUtc(text); // warm-up
        var best = long.MaxValue;
        for (var run = 0; run < 5; run++)
        {
            var watch = Stopwatch.StartNew();
            result = ParseUtc(text);
            watch.Stop();
            best = Math.Min(best, watch.ElapsedMilliseconds);
        }

        return (best, result);
    }

    [Fact]
    public void Hostile_inputs_stay_fast()
    {
        var inputs = new[]
        {
            new string('"', 4_096),
            string.Concat(Enumerable.Repeat("name:\"", 600)),
            string.Concat(Enumerable.Repeat("(a|", 1_000)),
            string.Concat(Enumerable.Repeat("imported:99999999y ", 220)),
            string.Concat(Enumerable.Repeat("size:9999999999999999999gb ", 150)),
            string.Concat(Enumerable.Repeat("\\\"", 2_048)),
            string.Concat(Enumerable.Repeat("md5:", 1_000)),
            string.Concat(Enumerable.Repeat("-", 4_096)),
            string.Concat(Enumerable.Repeat(")(", 2_048)),
            string.Concat(Enumerable.Repeat("(a)", 1_365)),
            new string('*', 4_096),
            string.Concat(Enumerable.Repeat("a*", 2_048)),
            "a" + new string('(', 4_095),
            string.Concat(Enumerable.Repeat("a(", 2_048)),
            new string(':', 4_096),
            string.Concat(Enumerable.Repeat("artist\uFF1A* ", 250)),
        };
        foreach (var input in inputs)
        {
            var (best, result) = BestOfFive(input);
            Assert.NotEmpty(result.Chips);
            Assert.True(best < 50, $"took {best} ms at best of five for {input[..Math.Min(20, input.Length)]}");
        }
    }

    [Fact]
    public void Fuzz_never_throws_and_stays_linear()
    {
        var random = new Random(7);
        const string alphabet = "()|-\"\\: \tab1<>=.md5:name:type:width:size:imported:7dkbs\u00e9\u202e_\uFF1Atags:rating:artist:**********(((((((((())))))))))::::::::::";
        for (var n = 0; n < 4_000; n++)
        {
            var length = random.Next(0, 80);
            var sb = new StringBuilder(length);
            for (var i = 0; i < length; i++) sb.Append(alphabet[random.Next(alphabet.Length)]);
            var text = sb.ToString();

            var result = SearchParser.Parse(text, Now, TimeZoneInfo.Utc);

            foreach (var term in result.Tags)
            {
                var chip = result.Chips[term.Chip];
                Assert.True(term.Start >= chip.Start && term.Length > 0 && term.Start + term.Length <= chip.Start + chip.Length,
                    $"tag term outside its chip in '{text}'");
                Assert.True(term.Name.Length > 0);
            }

            var end = 0;
            foreach (var chip in result.Chips)
            {
                Assert.True(chip.Start >= end, $"overlap in '{text}'");
                Assert.True(chip.Length > 0);
                Assert.True(chip.Start + chip.Length <= text.Length);
                Assert.Equal(text.Substring(chip.Start, chip.Length), chip.Text);
                Assert.False(char.IsWhiteSpace(chip.Text[0]) || char.IsWhiteSpace(chip.Text[^1]), $"padded chip in '{text}'");
                end = chip.Start + chip.Length;
            }

            var anyError = result.Chips.Any(c => c.ErrorCode is not null);
            Assert.Equal(anyError, result.Query is null);
            if (text.AsSpan().IsWhiteSpace()) Assert.Empty(result.Chips);
        }
    }
}
