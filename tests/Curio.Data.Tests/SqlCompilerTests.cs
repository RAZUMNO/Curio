using Microsoft.Data.Sqlite;
using Curio.Core.Search;
using Curio.Data.Search;

namespace Curio.Data.Tests;

public class SqlCompilerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
    private const string Sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static SearchNode? Parse(string text) => SearchParser.Parse(text, Now, TimeZoneInfo.Utc).Query;

    private static (string Where, IReadOnlyList<SqliteParameter> Parameters) Compile(string text, LibraryView view = LibraryView.All) =>
        SqlCompiler.Compile(Parse(text), view);

    /// <summary>One query per kind of predicate, each with a value that would be easy to spot in SQL text.</summary>
    public static TheoryData<string> OneOfEachKind() =>
    [
        "type:zzzfmt9",
        "type:image",
        "width:>123456789",
        "height:<=987654321",
        "size:777kb",
        "duration:31s",
        "imported:2026-11-05",
        "md5:0123456789abcdef0123456789abcdef",
        "sha256:" + Sha,
        "pixel:" + Sha,
        "name:quokkas",
        "name:ab",
        "name:\"'; DROP TABLE files; --\"",
        "name:\"say \\\"hi\\\" 50%_off\"",
        "inbox",
        "cat",
        "-name:wombats",
        "(name:koalas | width:>4242) type:wallaby",
    ];

    [Theory]
    [MemberData(nameof(OneOfEachKind))]
    public void Values_are_parameters(string query)
    {
        var node = Parse(query);
        Assert.NotNull(node);
        var (where, parameters) = SqlCompiler.Compile(node, LibraryView.All);

        // Every parameter is named $p0, $p1, … in order, and the SQL names no other parameter.
        Assert.Equal(Enumerable.Range(0, parameters.Count).Select(i => "$p" + i), parameters.Select(p => p.ParameterName));
        var used = System.Text.RegularExpressions.Regex.Matches(where, @"\$\w+").Select(m => m.Value).Distinct().Order().ToList();
        Assert.Equal(parameters.Select(p => p.ParameterName).Order(), used);

        // No value of the query appears in the SQL text.
        foreach (var p in parameters)
        {
            var text = p.Value switch
            {
                string s => s,
                byte[] b => Convert.ToHexStringLower(b),
                var v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)!,
            };
            Assert.DoesNotContain(text, where, StringComparison.OrdinalIgnoreCase);
        }

        foreach (var word in new[] { "zzzfmt9", "123456789", "987654321", "quokkas", "DROP", "wombats", "koalas", "4242", "wallaby", "0123456789abcdef", "2026" })
            Assert.DoesNotContain(word, where, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Every_kind_of_predicate_was_compiled_to_parameters_or_constants()
    {
        // The status words and a bare word carry no value; the rest bind theirs.
        Assert.Empty(Compile("inbox").Parameters);
        Assert.Empty(Compile("cat").Parameters);
        Assert.Equal(["$p0"], Compile("type:webp").Parameters.Select(p => p.ParameterName));
        Assert.Equal(2, Compile("size:2mb").Parameters.Count);
        Assert.Single(Compile("sha256:" + Sha).Parameters);   // the hash is used twice in the SQL, bound once
    }

    [Fact]
    public void Views_and_status_intersect()
    {
        Assert.Equal("status = 'inbox'", SqlCompiler.Compile(null, LibraryView.Inbox).Where);
        Assert.Equal("status <> 'trashed'", SqlCompiler.Compile(null, LibraryView.All).Where);
        Assert.Equal("status = 'trashed'", SqlCompiler.Compile(null, LibraryView.Trash).Where);

        // A status predicate ANDs with the view: Inbox + archived can match nothing.
        Assert.Equal("status = 'inbox' AND (status = 'archived')", Compile("archived", LibraryView.Inbox).Where);
        Assert.Equal("status <> 'trashed' AND (status = 'inbox')", Compile("inbox").Where);
        Assert.Equal("status = 'trashed' AND (status = 'trashed')", Compile("trashed", LibraryView.Trash).Where);

        // The All view's text is exactly what the partial indexes of 0002 are declared with.
        Assert.StartsWith("status <> 'trashed'", Compile("type:image").Where);
    }

    [Fact]
    public void Unit_equality_is_a_range()
    {
        // duration:30s rounds to 29.5–30.5 s; size:2mb to 1.5–2.5 MiB; the upper end is open.
        var (where, ps) = Compile("duration:30s");
        Assert.Contains("(duration_ms IS NOT NULL AND duration_ms >= $p0 AND duration_ms < $p1)", where);
        Assert.Equal([29_500L, 30_500L], ps.Select(p => (long)p.Value!));

        (where, ps) = Compile("size:2mb");
        Assert.Contains("(size >= $p0 AND size < $p1)", where);
        Assert.Equal([1_572_864L, 2_621_440L], ps.Select(p => (long)p.Value!));

        // A decimal sets the precision: size:1.5mb rounds to 1.5 MiB ± 0.05 MiB (Unit 104,858 → half is 52,429).
        (where, ps) = Compile("size:1.5mb");
        Assert.Contains("(size >= $p0 AND size < $p1)", where);
        Assert.Equal([1_572_864L - 52_429, 1_572_864L + 52_429], ps.Select(p => (long)p.Value!));

        // Without a unit (or with one byte/px/ms) it is exact.
        (where, ps) = Compile("width:800");
        Assert.Contains("(width IS NOT NULL AND width = $p0)", where);
        Assert.DoesNotContain("<", where.Replace("<>", ""));
        Assert.Equal([800L], ps.Select(p => (long)p.Value!));

        // The other operators compare the typed value as it is.
        Assert.Contains("height <= $p0", Compile("height:<=240").Where);
        Assert.Contains("size > $p0", Compile("size:>1mb").Where);
        Assert.Contains("duration_ms < $p0", Compile("duration:<1m").Where);
        Assert.Contains("width >= $p0", Compile("width:>=64px").Where);
    }

    [Fact]
    public void Unit_range_saturates_instead_of_overflowing()
    {
        var node = new PredicateNode(new ComparePredicate(CompareField.SizeBytes, CompareOp.Eq, long.MaxValue, 1L << 30));
        var (where, ps) = SqlCompiler.Compile(node, LibraryView.All);
        Assert.Contains("size >= $p0", where);
        Assert.Equal(long.MaxValue, (long)ps[1].Value!);
    }

    [Fact]
    public void Nodes_compile_to_the_documented_text()
    {
        Assert.Equal("status <> 'trashed' AND 1", SqlCompiler.Compile(new AndNode([]), LibraryView.All).Where);
        Assert.Equal("status <> 'trashed' AND 0", SqlCompiler.Compile(new OrNode([]), LibraryView.All).Where);
        Assert.Equal("status <> 'trashed' AND (0)", Compile("cat").Where);                                  // a bare word matches nothing
        Assert.Equal("status <> 'trashed' AND (NOT (status = 'archived'))", Compile("-archived").Where);
        Assert.Equal("status <> 'trashed' AND ((status = 'archived' OR status = 'inbox'))", Compile("(archived | inbox)").Where);
        Assert.Equal("status <> 'trashed' AND (NOT ((status = 'archived' OR 0)))", Compile("-(archived | cat)").Where);
    }

    [Fact]
    public void Type_predicates_use_mime_frame_count_and_extension()
    {
        Assert.Contains("(mime LIKE 'image/%' AND coalesce(frame_count, 1) <= 1)", Compile("type:image").Where);
        Assert.Contains("(mime LIKE 'image/%' AND coalesce(frame_count, 1) > 1)", Compile("type:animation").Where);
        Assert.Contains("mime LIKE 'video/%'", Compile("type:video").Where);
        var (where, ps) = Compile("type:webp");
        Assert.Contains("ext = $p0", where);
        Assert.Equal("webp", ps[0].Value);
    }

    [Fact]
    public void Imported_leaves_out_open_ends()
    {
        var both = SqlCompiler.Compile(new PredicateNode(new ImportedPredicate(100, 200)), LibraryView.All);
        Assert.Contains("(imported_at >= $p0 AND imported_at < $p1)", both.Where);
        var from = SqlCompiler.Compile(new PredicateNode(new ImportedPredicate(100, long.MaxValue)), LibraryView.All);
        Assert.Contains("imported_at >= $p0", from.Where);
        Assert.DoesNotContain("imported_at <", from.Where);
        Assert.Single(from.Parameters);
        var to = SqlCompiler.Compile(new PredicateNode(new ImportedPredicate(long.MinValue, 200)), LibraryView.All);
        Assert.Contains("imported_at < $p0", to.Where);
        Assert.DoesNotContain("imported_at >=", to.Where);
        var open = SqlCompiler.Compile(new PredicateNode(new ImportedPredicate(long.MinValue, long.MaxValue)), LibraryView.All);
        Assert.Empty(open.Parameters);
        Assert.DoesNotContain("imported_at", open.Where);
    }

    [Fact]
    public void Names_use_fts_for_three_characters_and_like_for_fewer()
    {
        var (fts, p) = Compile("name:abc");
        Assert.Contains("file_names_fts MATCH $p0", fts);
        Assert.Equal("\"abc\"", p[0].Value);

        (fts, p) = Compile("name:\"a\\\"b c\"");   // a"b c
        Assert.Contains("file_names_fts MATCH $p0", fts);
        Assert.Equal("\"a\"\"b c\"", p[0].Value);   // one quoted FTS string, the quote doubled

        var (like, q) = Compile("name:ab");
        Assert.Contains("name LIKE $p0 ESCAPE '\\'", like);
        Assert.DoesNotContain("file_names_fts", like);
        Assert.Equal("%ab%", q[0].Value);

        (like, q) = Compile("name:%");
        Assert.Equal("%\\%%", q[0].Value);
        (like, q) = Compile("name:_");
        Assert.Equal("%\\_%", q[0].Value);
        (like, q) = Compile("name:\"\\\\\"");
        Assert.Equal("%\\\\%", q[0].Value);

        // Three characters, not three UTF-16 units: one astral character is one.
        var astral = SqlCompiler.Compile(new PredicateNode(new NamePredicate("\U0001F600\U0001F600")), LibraryView.All);
        Assert.Contains("name LIKE $p0", astral.Where);
        var three = SqlCompiler.Compile(new PredicateNode(new NamePredicate("\U0001F600\U0001F600\U0001F600")), LibraryView.All);
        Assert.Contains("file_names_fts MATCH $p0", three.Where);
    }

    [Fact]
    public void Hashes_match_the_files_own_column_or_the_known_hashes_row()
    {
        var (where, ps) = Compile("md5:0123456789abcdef0123456789abcdef");
        Assert.Contains("files.id IN (SELECT id FROM files WHERE md5 = $p0 UNION SELECT CASE status", where);
        Assert.Contains("algo = 'md5' AND hash = $p0 AND status IN ('in_library', 'same_pixels', 'replaced')", where);
        Assert.Contains("CASE status WHEN 'replaced' THEN replaced_by_file_id ELSE file_id END", where);
        Assert.Contains("IS NOT NULL", where);   // a NULL in the IN list would turn "not in" into NULL, and NOT of it would match nothing
        Assert.Single(ps);
        Assert.Contains("sha256 = $p0 AND storage = 'store'", Compile("sha256:" + Sha).Where);   // each storage by a constant: its partial index
        Assert.Contains("sha256 = $p0 AND storage = 'linked'", Compile("sha256:" + Sha).Where);
        // pixel_hash is nullable: `= $p` alone does not prove the partial index's condition and `IS $p` never uses it.
        Assert.Contains("pixel_hash IS NOT NULL AND pixel_hash = $p0", Compile("pixel:" + Sha).Where);
        Assert.Contains("algo = 'pixel'", Compile("pixel:" + Sha).Where);
    }

    [Theory]
    [InlineData(SortKey.Imported, "imported_at")]
    [InlineData(SortKey.Size, "size")]
    [InlineData(SortKey.Resolution, "coalesce(width * height, -1)")]
    [InlineData(SortKey.Duration, "coalesce(duration_ms, -1)")]
    public void Sort_expressions_match_the_index_text(SortKey key, string expected) =>
        Assert.Equal(expected, SqlCompiler.SortExpression(key));
}
