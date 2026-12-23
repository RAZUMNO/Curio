using System.Diagnostics;
using Curio.Data.Library;
using Curio.Media.Files;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.TestSupport;
using Xunit;

namespace Curio.Data.Tests;

public sealed class TagPageQueriesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly LibrarySession _session;
    private readonly SqliteDatabase _db;

    public TagPageQueriesTests()
    {
        _session = LibrarySession.CreateAsync(_tmp.Path, new FakeClock(1_000), new FileStore()).GetAwaiter().GetResult();
        _db = _session.Db;
    }

    public void Dispose()
    {
        _session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _tmp.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private void Set(long tag, long files, long created, long? used, long? matches = null) => _db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE tags SET file_count = $f, created_at = $c, last_used = $u, match_count = $m WHERE id = $id", tx)
            .P("$f", files).P("$c", created).P("$u", used).P("$m", matches).P("$id", tag);
        return cmd.ExecuteNonQuery();
    }, Ct).GetAwaiter().GetResult();

    private async Task<long[]> Ids(string filter = "", long? group = null, TagSort sort = TagSort.Name, bool descending = false) =>
        await TagPageQueries.IdsAsync(_db, filter, group, sort, descending, Ct);

    private sealed record Seeded(long Id, string Group, string Name, long Files, long Created, long? Used);

    private List<Seeded> SeedRandom()
    {
        var random = new Random(7);
        string[] groups = ["", "artist", "character"];
        string[] names = ["saber", "sab", "zed", "alpha", "blue_eyes", "eye", "セイバー", "青い目", "a", "b_2", "100%_real", "x\\y", "zz2", "zz3", "zz19", "zz20", "zz200", "zz007", "zz7"];
        var seeded = new List<Seeded>();
        foreach (var group in groups)
            foreach (var name in names)
            {
                var id = TagSeed.Tag(_db, name, group);
                var tag = new Seeded(id, group, name, random.Next(3), random.Next(4), random.Next(3) == 0 ? null : random.Next(4));
                // Shown and sorted by: the files that show the tag when a rule touches it, else those given it.
                if (random.Next(3) == 0)
                {
                    Set(id, 9 - tag.Files, tag.Created, tag.Used, matches: tag.Files);
                }
                else
                {
                    Set(id, tag.Files, tag.Created, tag.Used);
                }

                seeded.Add(tag);
            }

        return seeded;
    }

    // Numbers count as numbers; names that differ only in leading zeros go by code point, as SQLite's binary collation.
    private static readonly Comparer<string> Natural = Comparer<string>.Create((a, b) => NaturalOrder.Compare(a, b) is var n && n != 0
        ? n
        : System.Text.Encoding.UTF8.GetBytes(a).AsSpan().SequenceCompareTo(System.Text.Encoding.UTF8.GetBytes(b)));

    [Theory]
    [InlineData(TagSort.Name)]
    [InlineData(TagSort.Files)]
    [InlineData(TagSort.Created)]
    [InlineData(TagSort.LastUsed)]
    public async Task Every_sort_matches_a_naive_one_in_both_directions(TagSort sort)
    {
        var all = SeedRandom();
        foreach (var descending in new[] { false, true })
        {
            int Sign(int c) => descending ? -c : c;
            var expected = all.ToList();
            expected.Sort((a, b) =>
            {
                var first = sort switch
                {
                    TagSort.Files => Sign(a.Files.CompareTo(b.Files)),
                    TagSort.Created => Sign(a.Created.CompareTo(b.Created)),
                    // Tags never used come last in both directions.
                    TagSort.LastUsed => a.Used is null || b.Used is null
                        ? (a.Used is null).CompareTo(b.Used is null)
                        : Sign(a.Used.Value.CompareTo(b.Used.Value)),
                    _ => 0,
                };
                if (first != 0) return first;
                if (sort == TagSort.Name) return Sign(Natural.Compare(a.Name, b.Name) is var n && n != 0 ? n : a.Id.CompareTo(b.Id));
                var name = Natural.Compare(a.Name, b.Name);
                return name != 0 ? name : a.Id.CompareTo(b.Id);
            });
            Assert.Equal(expected.Select(t => t.Id), await Ids(sort: sort, descending: descending));
        }
    }

    [Fact]
    public async Task Names_with_numbers_go_in_the_order_of_the_numbers()
    {
        string[] names = ["zz200", "zz20", "zz3", "zz19", "zz2", "zz21"];
        var ids = names.ToDictionary(n => n, n => TagSeed.Tag(_db, n));
        long[] inOrder = [ids["zz2"], ids["zz3"], ids["zz19"], ids["zz20"], ids["zz21"], ids["zz200"]];

        Assert.Equal(inOrder, await Ids());
        Assert.Equal(inOrder.Reverse(), await Ids(descending: true));
        Assert.Equal(inOrder, await Ids("zz"));
        Assert.Equal(inOrder, (await TagPageQueries.UnusedAsync(_db, Ct)).Select(t => t.Id));
        foreach (var id in ids.Values.Where(i => i != ids["zz2"])) TagSeed.Parent(_db, ids["zz2"], id);
        Assert.Equal(inOrder[1..], (await TagPageQueries.RulesAsync(_db, ids["zz2"], Ct)).Select(r => r.Other));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("ab", "ab")]
    [InlineData("SABER", "saber")]
    [InlineData("Blue Eyes", "blue_eyes")]
    [InlineData("eye", "eye")]
    [InlineData("a", "a")]
    [InlineData("イバ", "イバ")]
    [InlineData("セイバー", "セイバー")]
    [InlineData("%", "%")]
    [InlineData("0%_", "0%")]
    [InlineData("x\\", "x\\")]
    [InlineData("\"", "\"")]
    [InlineData("nothing", "nothing")]
    public async Task The_filter_finds_names_that_contain_it(string filter, string? contained)
    {
        var all = SeedRandom();
        var expected = all.Where(t => contained is null || t.Name.Contains(contained, StringComparison.Ordinal)).Select(t => t.Id);
        Assert.Equal(expected.Order(), (await Ids(filter)).Order());
    }

    [Theory]
    [InlineData("artist:", "artist", "")]
    [InlineData("Artist:sab", "artist", "sab")]
    [InlineData("character：eye", "character", "eye")]
    public async Task A_group_prefix_limits_the_filter_to_that_group(string filter, string group, string contained)
    {
        var all = SeedRandom();
        var expected = all.Where(t => t.Group == group && t.Name.Contains(contained, StringComparison.Ordinal)).Select(t => t.Id);
        Assert.NotEmpty(expected);
        Assert.Equal(expected.Order(), (await Ids(filter)).Order());
    }

    [Fact]
    public async Task An_unknown_prefix_is_part_of_the_name()
    {
        var zero = TagSeed.Tag(_db, "re:zero");
        TagSeed.Tag(_db, "zero");
        Assert.Equal([zero], await Ids("re:ze"));
    }

    [Fact]
    public async Task A_group_id_limits_the_list_with_and_without_a_filter()
    {
        var general = TagSeed.Tag(_db, "saber");
        var artist = TagSeed.Tag(_db, "saber", "artist");
        TagSeed.Tag(_db, "other", "artist");
        Assert.Equal([general], await Ids(group: 1));
        Assert.Equal([artist], await Ids("sab", group: 2));
        Assert.Empty(await Ids("character:sab", group: 2));
    }

    [Fact]
    public async Task A_filter_longer_than_any_name_finds_nothing()
    {
        TagSeed.Tag(_db, "a");
        Assert.Empty(await Ids(new string('a', 201)));
    }

    [Fact]
    public async Task Rows_come_in_the_asked_order_with_their_rules()
    {
        var saber = TagSeed.Tag(_db, "saber", "character");
        var sabre = TagSeed.Tag(_db, "sabre");
        var seiba = TagSeed.Tag(_db, "seiba");
        var fate = TagSeed.Tag(_db, "fate", "series");
        var knight = TagSeed.Tag(_db, "knight");
        TagSeed.Synonym(_db, sabre, saber);
        TagSeed.Synonym(_db, seiba, saber);
        TagSeed.Parent(_db, saber, fate);
        TagSeed.Parent(_db, saber, knight);
        Set(saber, 7, 0, null);

        var rows = await TagPageQueries.RowsAsync(_db, [sabre, 999_999, saber, fate], Ct);

        Assert.Equal([sabre, saber, fate], rows.Select(r => r.Info.Id));
        Assert.Equal("character:saber", rows[0].SynonymOf);
        Assert.Equal((0, 0), (rows[0].Synonyms, rows[0].Parents));
        Assert.Null(rows[1].SynonymOf);
        Assert.Equal((2, 2), (rows[1].Synonyms, rows[1].Parents));
        Assert.Equal((7L, "saber", "character"), (rows[1].Info.FileCount, rows[1].Info.Display, rows[1].Info.Ref.Group));
        Assert.Equal((0, 0), (rows[2].Synonyms, rows[2].Parents));
    }

    [Fact]
    public async Task No_ids_are_no_rows() => Assert.Empty(await TagPageQueries.RowsAsync(_db, [], Ct));

    [Fact]
    [Trait("Category", "Performance")]
    public async Task The_ids_of_100_000_tags_are_read_quickly()
    {
        await _db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 100000)
                , m(i, digits) AS (SELECT i, printf('%08d', abs(random() % 100000000)) || i FROM n)
                INSERT INTO tags(group_id, name, sort_key, display, file_count, created_at, last_used)
                SELECT 1 + i % 5, 'tag_' || digits, 'tag_0' || char(48 + length(ltrim(digits, '0'))) || ltrim(digits, '0'), 'x',
                       abs(random() % 1000), i, iif(i % 7 = 0, i, NULL) FROM m
                """, tx);
            return cmd.ExecuteNonQuery();
        }, Ct);
        foreach (var sort in Enum.GetValues<TagSort>())
        {
            var best = double.MaxValue;
            for (var i = 0; i < 5; i++)
            {
                var watch = Stopwatch.StartNew();
                Assert.Equal(100_000, (await Ids(sort: sort)).Length);
                best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
            }

            TestContext.Current.TestOutputHelper!.WriteLine($"{sort}: {best:F1} ms");
            Assert.True(best < 500, $"{sort} took {best:F0} ms");
        }

        var filtered = Stopwatch.StartNew();
        await Ids("g_0");
        TestContext.Current.TestOutputHelper!.WriteLine($"filter of 3: {filtered.Elapsed.TotalMilliseconds:F1} ms");
        filtered.Restart();
        await Ids("g_");
        TestContext.Current.TestOutputHelper!.WriteLine($"filter of 2: {filtered.Elapsed.TotalMilliseconds:F1} ms");
    }
}
