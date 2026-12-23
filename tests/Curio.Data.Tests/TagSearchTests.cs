using System.Globalization;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.Data.Tests;

public class TagSearchTests : IAsyncLifetime
{
    private TempDir _tmp = null!;
    private LibrarySession _session = null!;
    private TagIndex _index = null!;
    private SearchEngine _engine = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SqliteDatabase Db => _session.Db;

    public async ValueTask InitializeAsync()
    {
        _tmp = new TempDir();
        _session = await SearchTestKit.NewLibrary(_tmp);
        _index = new TagIndex(Db);
        _engine = new SearchEngine(Db, _index);
    }

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _tmp.Dispose();
    }

    // Reads the rules into the index's graph, as the host does.
    private Task<TagService> OpenTags() => TagService.OpenAsync(Db, _index, new Curio.Data.Tests.FakeClock(5_000));

    private long File(Action<SeedFile>? edit = null) => SearchSeed.Insert(Db, edit);

    private void Exec(string sql, params (string Name, object Value)[] parameters) => Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        foreach (var (name, value) in parameters) cmd.P(name, value);
        return cmd.ExecuteNonQuery();
    }).GetAwaiter().GetResult();

    private Task<List<long>> Find(string query, LibraryView view = LibraryView.All) =>
        SearchTestKit.Collect(_engine, query, view, Ct);

    private async Task AssertFinds(string query, params long[] files) =>
        Assert.Equal(files.Order(), (await Find(query)).Order());

    [Fact]
    public async Task Finds_what_a_tag_shows()
    {
        var saber = TagSeed.Tag(Db, "saber", "character");
        var artoria = TagSeed.Tag(Db, "artoria", "character");
        var servant = TagSeed.Tag(Db, "servant");
        var person = TagSeed.Tag(Db, "person");
        var otherSaber = TagSeed.Tag(Db, "saber");                 // the same name in general
        TagSeed.Synonym(Db, artoria, saber);
        TagSeed.Parent(Db, saber, servant);
        TagSeed.Parent(Db, servant, person);
        long a = File(), b = File(), c = File(), d = File(), e = File();
        TagSeed.Give(Db, saber, a);
        TagSeed.Give(Db, artoria, b);
        TagSeed.Give(Db, servant, c);
        TagSeed.Give(Db, otherSaber, d);
        await OpenTags();

        await AssertFinds("character:saber", a, b);
        await AssertFinds("character:artoria", a, b);              // a synonym shows what its preferred tag shows
        await AssertFinds("servant", a, b, c);                     // parent
        await AssertFinds("person", a, b, c);                      // grand-parent
        await AssertFinds("saber", a, b, d);                       // without a group: every group
        await AssertFinds("saber -character:saber", d);
        await AssertFinds("-servant", d, e);
    }

    [Fact]
    public async Task Unknown_tags_match_nothing()
    {
        long a = File(), b = File();
        TagSeed.Give(Db, TagSeed.Tag(Db, "cat"), a);
        await OpenTags();

        await AssertFinds("dog");
        await AssertFinds("-dog", a, b);
        await AssertFinds("artist:cat");                            // the tag is general, not an artist
        await AssertFinds("-artist:cat", a, b);
        await AssertFinds("(cat | dog)", a);
        await AssertFinds("do*");
        await AssertFinds("-do*", a, b);
    }

    [Theory]
    [InlineData("blue_*", "eyes hair")]
    [InlineData("*_eyes", "eyes red")]
    [InlineData("*e_e*", "eyes")]
    [InlineData("artist:*", "artist")]
    [InlineData("artist:blue*", "artist")]
    [InlineData("100%*", "percent")]                                // % is a plain character
    [InlineData("100_*", "under")]                                  // so is _
    [InlineData("a\\b*", "slash")]                                  // and \
    [InlineData("character:blue*", "")]
    [InlineData("navy*", "eyes")]                                   // a synonym's name finds what its preferred tag shows
    [InlineData("colou*", "eyes hair")]                             // and a parent what its children bring
    public async Task Patterns(string query, string expected)
    {
        var files = new Dictionary<string, long>();
        void Tagged(string label, long tag)
        {
            files[label] = File();
            TagSeed.Give(Db, tag, files[label]);
        }

        var blueEyes = TagSeed.Tag(Db, "blue_eyes");
        var blueHair = TagSeed.Tag(Db, "blue_hair");
        var colour = TagSeed.Tag(Db, "colour");
        Tagged("eyes", blueEyes);
        Tagged("hair", blueHair);
        Tagged("red", TagSeed.Tag(Db, "red_eyes"));
        Tagged("artist", TagSeed.Tag(Db, "bluebird", "artist"));
        Tagged("percent", TagSeed.Tag(Db, "100%_wool"));
        Tagged("under", TagSeed.Tag(Db, "100_wool"));
        Tagged("slash", TagSeed.Tag(Db, "a\\bc"));
        Tagged("other", TagSeed.Tag(Db, "axbc"));
        TagSeed.Synonym(Db, TagSeed.Tag(Db, "navy_eyes"), blueEyes);
        TagSeed.Parent(Db, blueEyes, colour);
        TagSeed.Parent(Db, blueHair, colour);
        await OpenTags();

        await AssertFinds(query, [.. expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(l => files[l])]);
    }

    [Fact]
    public async Task A_pattern_over_more_than_200_tags_is_one_set()
    {
        var files = SearchSeed.InsertMany(Db, 230, (_, _) => { });
        for (var i = 0; i < 220; i++) TagSeed.Give(Db, TagSeed.Tag(Db, "many_" + i.ToString("000", CultureInfo.InvariantCulture)), files[i]);
        await OpenTags();

        await AssertFinds("many_*", [.. files.Take(220)]);
        await AssertFinds("-many_*", [.. files.Skip(220)]);
        var plan = await SetPlan.BuildAsync(SearchTestKit.Parse("many_*")!, _index, Db, Ct);
        Assert.Equal(220, Assert.Single(plan.Terms).Set.Count);
        var keys = await SetPlan.BuildAsync(SearchTestKit.Parse("many_00*")!, _index, Db, Ct);
        Assert.Equal(10, Assert.Single(keys.Terms).Set.Count);
    }

    [Theory]
    [InlineData("tags:0", "0")]
    [InlineData("tags:1", "1")]
    [InlineData("tags:<1", "0")]
    [InlineData("tags:<2", "0 1")]
    [InlineData("tags:<=0", "0")]
    [InlineData("tags:<=1", "0 1")]
    [InlineData("tags:>0", "1 2")]
    [InlineData("tags:>1", "2")]
    [InlineData("tags:>=0", "0 1 2")]
    [InlineData("tags:>=1", "1 2")]
    [InlineData("tags:<0", "")]
    [InlineData("-tags:0", "1 2")]
    [InlineData("rating:g", "0")]
    [InlineData("rating:s", "1")]
    [InlineData("rating:q", "")]
    [InlineData("rating:e", "")]
    [InlineData("-rating:g", "1 2")]
    [InlineData("rating:none", "2")]
    [InlineData("-rating:none", "0 1")]
    public async Task Counts_and_ratings(string query, string expected)
    {
        long[] files = [File(), File(), File()];
        var (a, b) = (TagSeed.Tag(Db, "a"), TagSeed.Tag(Db, "b"));
        TagSeed.Give(Db, a, files[1], files[2]);
        TagSeed.Give(Db, b, files[2]);
        Exec("UPDATE files SET rating = 0 WHERE id = $id", ("$id", files[0]));
        Exec("UPDATE files SET rating = 1 WHERE id = $id", ("$id", files[1]));
        await OpenTags();

        await AssertFinds(query, [.. expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(i => files[int.Parse(i, CultureInfo.InvariantCulture)])]);
    }

    // Imports add files without telling the index: a cached count or rating set must still be right.
    [Fact]
    public async Task A_file_imported_after_a_count_search_is_counted_right()
    {
        long old = File(), tagged = File();
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), tagged);
        Exec("UPDATE files SET rating = 0 WHERE id = $id", ("$id", tagged));
        await OpenTags();
        await AssertFinds("tags:0", old);
        await AssertFinds("tags:<5", old, tagged);
        await AssertFinds("tags:>=1", tagged);
        await AssertFinds("rating:none", old);

        var fresh = File();

        await AssertFinds("tags:0", old, fresh);
        await AssertFinds("tags:<5", old, tagged, fresh);
        await AssertFinds("tags:>=1", tagged);
        await AssertFinds("rating:none", old, fresh);
        await AssertFinds("rating:g", tagged);
    }

    [Theory]
    [InlineData(5_000, 50_000)]   // list
    [InlineData(1, 50_000)]       // walk that may give up
    [InlineData(1, 1)]            // walk
    public async Task A_search_keeps_its_sets(int listUpTo, int giveUpUpTo)
    {
        _engine.ListUpTo = listUpTo;
        _engine.GiveUpUpTo = giveUpUpTo;
        var files = SearchSeed.InsertMany(Db, 1_500, (_, _) => { });
        var tag = TagSeed.Tag(Db, "a");
        TagSeed.Give(Db, tag, [.. files.Take(1_200)]);
        var tags = await OpenTags();
        var expected = files.Take(1_200).Reverse().ToList();   // newest first
        var got = new List<long>();
        var chunks = 0;

        await foreach (var chunk in _engine.StreamIdsAsync(new SearchRequest(SearchTestKit.Parse("a"), LibraryView.All, SortOrder.Default), Ct))
        {
            got.AddRange(chunk);
            if (chunks++ > 0) continue;
            var removed = await tags.RemoveAsync([.. files.Take(600)], [tag], null, Ct);
            var added = await tags.AddAsync([.. files.Skip(1_200)], [new TagRequest(new TagRef("", "a"), "a")], null, Ct);
            Assert.Equal((600, 300), (removed.Changed, added.Changed));
        }

        Assert.Equal(expected, got);
        Assert.Equal(files.Skip(600).Reverse(), await Find("a"));   // the next search sees the edits
    }

    [Theory]
    [InlineData(50_000, 50_000)]   // list
    [InlineData(1, 50_000)]        // walk that may give up
    [InlineData(1, 1)]             // walk
    public async Task Chunk_borders_are_as_without_tags(int listUpTo, int giveUpUpTo)
    {
        (_engine.ListUpTo, _engine.GiveUpUpTo) = (listUpTo, giveUpUpTo);
        var files = SearchSeed.InsertMany(Db, 34_000, (_, _) => { });
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), [.. files.Skip(100)]);
        await OpenTags();
        var chunks = new List<long[]>();

        await foreach (var chunk in _engine.StreamIdsAsync(new SearchRequest(SearchTestKit.Parse("a"), LibraryView.All, SortOrder.Default), Ct))
            chunks.Add(chunk);

        Assert.Equal([512, 32_768, 34_000 - 100 - 512 - 32_768], chunks.Select(c => c.Length));
        Assert.Equal(files.Skip(100).Reverse(), chunks.SelectMany(c => c));
    }

    [Fact]
    public async Task The_walk_gives_up_and_the_list_answers()
    {
        var gaveUp = 0;
        (_engine.ListUpTo, _engine.GiveUpUpTo, _engine.GiveUpAfter, _engine.WalkGaveUp) = (5, 2_000, 600, () => gaveUp++);
        var files = SearchSeed.InsertMany(Db, 1_500, (f, i) => f.Width = i % 2 == 0 ? 10 : 20);
        // The oldest files: the far end of the default order.
        TagSeed.Give(Db, TagSeed.Tag(Db, "far"), [.. files.Take(700)]);
        TagSeed.Give(Db, TagSeed.Tag(Db, "near"), [.. files.Skip(800)]);
        await OpenTags();

        Assert.Equal(files.Take(700).Reverse(), await Find("far"));
        Assert.Equal(1, gaveUp);                                            // two chunks, one give-up
        Assert.Equal(files.Take(700).Where((_, i) => i % 2 == 0).Reverse(), await Find("far width:10"));
        Assert.Equal(2, gaveUp);
        Assert.Equal(files.Skip(800).Reverse(), await Find("near"));        // the first page is found at once
        Assert.Equal(2, gaveUp);

        _engine.GiveUpUpTo = 600;                                           // above: it walks to the end
        Assert.Equal(files.Take(700).Reverse(), await Find("far"));
        Assert.Equal(2, gaveUp);
    }

    [Fact]
    public async Task Only_the_first_chunk_may_give_up()
    {
        var gaveUp = 0;
        (_engine.ListUpTo, _engine.GiveUpAfter, _engine.WalkGaveUp) = (5, 600, () => gaveUp++);
        var files = SearchSeed.InsertMany(Db, 3_000, (_, _) => { });
        long[] wanted = [.. files.Take(100), .. files.Skip(2_400)];         // 600 newest, then a long way to the rest
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), wanted);
        await OpenTags();

        Assert.Equal(wanted.OrderDescending(), await Find("a"));
        Assert.Equal(0, gaveUp);
    }

    [Theory]
    [InlineData("a", 5_000, true)]
    [InlineData("a width:>1", 5_000, true)]
    [InlineData("a size:>1", 5_000, true)]
    [InlineData("a inbox", 5_000, true)]
    [InlineData("a rating:g -b", 5_000, true)]
    [InlineData("a", 1, false)]
    [InlineData("a width:>1", 1, false)]
    [InlineData("-a", 5_000, false)]
    [InlineData("(a | width:>1)", 5_000, false)]
    public async Task Plans_use_the_right_index(string query, int listUpTo, bool list)
    {
        var files = SearchSeed.InsertMany(Db, 100, (_, _) => { });
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), [.. files.Take(10)]);
        Exec("UPDATE files SET rating = 0");
        await OpenTags();
        var plan = await SetPlan.BuildAsync(SearchTestKit.Parse(query)!, _index, Db, Ct);
        var asList = plan.ListSlot is { } slot && plan.Terms[slot].Set.Count <= listUpTo;
        Assert.Equal(list, asList);

        using var c = Db.OpenReader();
        using var inSet = new InSet(c, [.. plan.Terms.Select(t => t.Set)]);
        foreach (var view in Enum.GetValues<LibraryView>())
        foreach (var key in Enum.GetValues<SortKey>().Where(k => k != SortKey.FolderOrder))
        foreach (var descending in new[] { true, false })
        foreach (var seek in new[] { false, true })
        {
            var request = new SearchRequest(SearchTestKit.Parse(query), view, new SortOrder(key, descending));
            var (sql, _) = SearchEngine.BuildStatement(request, seek, plan, asList);
            var lines = QueryPlan(c, sql);
            var text = $"{query} {view}/{key}/{(descending ? "desc" : "asc")}/{(seek ? "seek" : "first")}:\n{string.Join("\n", lines)}\n{sql}";
            var reads = lines.Where(l => l.StartsWith("SCAN files", StringComparison.Ordinal) || l.StartsWith("SEARCH files", StringComparison.Ordinal)).ToList();
            Assert.True(reads.Count > 0, text);
            if (list)
            {
                Assert.True(reads.All(l => l.StartsWith("SEARCH files USING INTEGER PRIMARY KEY (rowid=?)", StringComparison.Ordinal)), text);
                Assert.DoesNotContain("in_set", sql, StringComparison.Ordinal);
            }
            else
            {
                Assert.Contains("in_set", sql, StringComparison.Ordinal);
                Assert.True(reads.All(l => l.Contains(" INDEX ix_", StringComparison.Ordinal)), text);
                Assert.False(lines.Any(l => l.Contains("TEMP B-TREE", StringComparison.Ordinal)), text);
            }
        }
    }

    [Theory]
    [InlineData("width:>1 a height:>1")]
    [InlineData("(a | width:>2) height:>1 b")]
    [InlineData("-a type:image (b | -a height:>1)")]
    public async Task Column_conditions_are_written_before_in_set(string query)
    {
        var file = File();
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), file);
        TagSeed.Give(Db, TagSeed.Tag(Db, "b"), file);
        await OpenTags();
        var request = new SearchRequest(SearchTestKit.Parse(query), LibraryView.All, SortOrder.Default);
        var plan = await SetPlan.BuildAsync(request.Query!, _index, Db, Ct);

        var (sql, _) = SearchEngine.BuildStatement(request, seek: false, plan);

        var first = sql.IndexOf("in_set", StringComparison.Ordinal);
        Assert.True(first > 0, sql);
        Assert.True(sql.IndexOf("height", StringComparison.Ordinal) is var h && h >= 0 && h < first, sql);
        Assert.StartsWith("in_set(", sql[sql.LastIndexOf("in_set", StringComparison.Ordinal)..]);
    }

    [Fact]
    public async Task A_hash_or_name_search_walks_the_sets()
    {
        await OpenTags();
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), File(f => f.Names.Add("cats.png")));
        _index.Changed([], SetSource.Tags);
        var plan = await SetPlan.BuildAsync(SearchTestKit.Parse("a name:cats")!, _index, Db, Ct);
        Assert.Null(plan.ListSlot);
        Assert.Single(await Find("a name:cats"));
    }

    // Tag terms fold into as few sets as possible.
    [Theory]
    [InlineData("a b -c", 1)]
    [InlineData("(a | b) -(c rating:g) tags:>1", 1)]
    [InlineData("a width:>1 b (c | width:>2)", 2)]
    public async Task Set_terms_fold(string query, int sets)
    {
        await OpenTags();
        foreach (var name in new[] { "a", "b", "c" }) TagSeed.Give(Db, TagSeed.Tag(Db, name), File());
        Assert.Equal(sets, (await SetPlan.BuildAsync(SearchTestKit.Parse(query)!, _index, Db, Ct)).Terms.Count);
    }

    [Fact]
    public void A_query_without_tag_terms_needs_no_sets()
    {
        Assert.False(SetPlan.Needs(null));
        Assert.False(SetPlan.Needs(SearchTestKit.Parse("")));
        Assert.False(SetPlan.Needs(SearchTestKit.Parse("name:x -(width:>1 | inbox) type:image")));
        foreach (var query in new[] { "a", "-(x | a*)", "width:>1 tags:0", "(inbox | rating:g)" })
            Assert.True(SetPlan.Needs(SearchTestKit.Parse(query)), query);
    }

    [Theory]
    [InlineData(5_000, 50_000)]
    [InlineData(1, 50_000)]
    [InlineData(1, 1)]
    public async Task Cancel_in_every_form(int listUpTo, int giveUpUpTo)
    {
        (_engine.ListUpTo, _engine.GiveUpUpTo) = (listUpTo, giveUpUpTo);
        var files = SearchSeed.InsertMany(Db, 1_000, (_, _) => { });
        TagSeed.Give(Db, TagSeed.Tag(Db, "a"), [.. files]);
        await OpenTags();
        var request = new SearchRequest(SearchTestKit.Parse("a"), LibraryView.All, SortOrder.Default);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in _engine.StreamIdsAsync(request, cts.Token)) cts.Cancel();
        });

        AssertNoSetsOnPooledConnections();
        Assert.Equal(1_000, (await Find("a")).Count);
        AssertNoSetsOnPooledConnections();
    }

    [Fact]
    public async Task Cancel_in_the_middle_of_reading_takes_the_sets_off_the_connection()
    {
        const string Forever = "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r) SELECT n, n FROM r WHERE in_set(0, n) = 1";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        cts.CancelAfter(TimeSpan.FromMilliseconds(200));
        FileSet[] sets = [FileSet.FromSorted([1, 2, 3])];   // three rows, then it looks for more for ever

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Task.Run(() => SearchEngine.ReadChunk(Db, Forever, [], sets, long.MaxValue, cts.Token), Ct));

        AssertNoSetsOnPooledConnections();
    }

    [Fact]
    public void A_failure_in_the_middle_of_reading_takes_the_sets_off_the_connection()
    {
        const string Fails = """
            WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 100)
            SELECT n, n FROM r WHERE in_set(CASE WHEN n < 50 THEN 0 ELSE 9 END, n) = 1
            """;

        var e = Assert.Throws<SqliteException>(() =>
            SearchEngine.ReadChunk(Db, Fails, [], [FileSet.FromSorted([1, 2, 3, 60])], long.MaxValue, Ct));

        Assert.Contains("in_set: no such set", e.Message, StringComparison.Ordinal);
        AssertNoSetsOnPooledConnections();
    }

    [Fact]
    public void Giving_up_returns_no_rows_and_takes_the_sets_off_the_connection()
    {
        const string Sql = "WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 100) SELECT n, n FROM r WHERE in_set(0, n) = 1";

        Assert.Null(SearchEngine.ReadChunk(Db, Sql, [], [FileSet.FromSorted([1, 2, 99])], 20, Ct));

        AssertNoSetsOnPooledConnections();
    }

    // Every connection the pool hands out now refuses in_set, or never had it.
    private void AssertNoSetsOnPooledConnections()
    {
        var held = new List<SqliteConnection>();
        try
        {
            for (var i = 0; i < 4; i++)
            {
                var c = Db.OpenReader();
                held.Add(c);
                using var cmd = c.Cmd("SELECT in_set(0, 1)");
                var e = Assert.Throws<SqliteException>(() => cmd.ExecuteScalar());
                Assert.True(e.Message.Contains("no sets on this connection", StringComparison.Ordinal)
                            || e.Message.Contains("no such function", StringComparison.Ordinal), e.Message);
            }
        }
        finally
        {
            foreach (var c in held) c.Dispose();
        }
    }

    [Fact]
    public async Task A_broken_rule_table_still_opens()
    {
        var (a, b) = (TagSeed.Tag(Db, "a"), TagSeed.Tag(Db, "b"));
        TagSeed.Parent(Db, a, b);
        TagSeed.Parent(Db, b, a);
        var file = File();
        TagSeed.Give(Db, a, file);

        var tags = await OpenTags();

        Assert.True(tags.RulesBroken);
        await AssertFinds("a", file);
        await AssertFinds("b");   // no rule applies
    }

    private static List<string> QueryPlan(SqliteConnection c, string sql)
    {
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + sql);
        foreach (var name in System.Text.RegularExpressions.Regex.Matches(sql, @"\$\w+").Select(m => m.Value).Distinct()) cmd.P(name, 1);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(3));
        return lines;
    }
}
