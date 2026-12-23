using Curio.Core.Tags;
using Curio.Data.Tags;
using Lib = Curio.Data.Tests.TagServiceFilesTests.Lib;

namespace Curio.Data.Tests;

/// <summary>Tag suggestions (plan M2a, Task 14).</summary>
public class TagSuggestTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TagSuggest Suggest(Lib lib) => new(lib.Db, lib.Tags);

    /// <summary>A tag on <paramref name="files"/> new files.</summary>
    private static long Tag(Lib lib, string name, int files = 1, string group = "")
    {
        var id = TagSeed.Tag(lib.Db, name, group);
        if (files > 0) TagSeed.Give(lib.Db, id, lib.Files(files));
        return id;
    }

    private static async Task<string[]> Names(Lib lib, string typed, int limit = 10) =>
        [.. (await Suggest(lib).SuggestAsync(typed, limit, Ct)).Select(s => s.Ref.ToString())];

    private static async Task<string?> Closest(Lib lib, string typed) =>
        (await Suggest(lib).ClosestAsync(typed, Ct))?.Ref.ToString();

    [Fact]
    public async Task Exact_then_starts_then_contains_each_by_file_count()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "cat", 1);
        Tag(lib, "cat", 2, "character");
        Tag(lib, "catgirl", 3);
        Tag(lib, "cathedral", 5);
        Tag(lib, "bobcat", 4);
        Tag(lib, "tomcat", 6);
        Tag(lib, "dog", 9);

        Assert.Equal(["character:cat", "cat", "cathedral", "catgirl", "tomcat", "bobcat"], await Names(lib, " CAT "));
        Assert.Equal(["character:cat", "cat", "cathedral"], await Names(lib, "cat", 3));
        Assert.Equal(["character:cat"], await Names(lib, "cat", 1));
        Assert.Empty(await Names(lib, "cat", 0));
        Assert.Empty(await Names(lib, "  "));
    }

    [Fact]
    public async Task Tags_of_one_file_count_go_in_the_order_of_their_numbers()
    {
        await using var lib = await Lib.NewAsync();
        foreach (var name in new[] { "zz200", "zz20", "zz3", "zz19", "zz2" }) Tag(lib, name, 1);
        Tag(lib, "zz100", 2);
        lib.Execute("UPDATE tags SET last_used = 1");

        string[] inOrder = ["zz100", "zz2", "zz3", "zz19", "zz20", "zz200"];
        Assert.Equal(inOrder, await Names(lib, "zz"));
        Assert.Equal(inOrder, (await new TagSuggest(lib.Db, lib.Tags) { WalkAbove = 0 }.SuggestAsync("zz", 10, Ct)).Select(s => s.Ref.Name));
        Assert.Equal(["zz2", "zz3", "zz19", "zz20", "zz100", "zz200"], (await Suggest(lib).RecentAsync(10, Ct)).Select(s => s.Ref.Name));
    }

    [Fact]
    public async Task Of_two_names_as_close_and_as_used_the_lower_number_is_meant()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "figure_10", 1);
        Tag(lib, "figure_9", 1);

        Assert.Equal("figure_9", await Closest(lib, "figure_"));
    }

    [Fact]
    public async Task A_suggestion_holds_the_shown_form_and_count()
    {
        await using var lib = await Lib.NewAsync();
        var id = Tag(lib, "wlop", 2, "artist");
        lib.Execute($"UPDATE tags SET display = 'WLOP' WHERE id = {id}");

        var found = Assert.Single(await Suggest(lib).SuggestAsync("wl", 10, Ct));

        Assert.Equal(new TagSuggestion(id, new TagRef("artist", "wlop"), "WLOP", 2, null), found);
    }

    [Fact]
    public async Task A_group_prefix_limits_to_that_group_and_alone_lists_its_most_used()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "wlop", 1, "artist");
        Tag(lib, "wada", 3, "artist");
        Tag(lib, "swlo", 2, "artist");
        Tag(lib, "wlop_style", 9);
        Tag(lib, "re:zero", 1);

        Assert.Equal(["artist:wlop"], await Names(lib, "Artist:wl"));
        Assert.Equal(["artist:wlop", "artist:swlo"], await Names(lib, "artist:wlo"));
        Assert.Equal(["artist:wada", "artist:swlo", "artist:wlop"], await Names(lib, "artist:"));
        Assert.Equal(["artist:wada"], await Names(lib, "artist: ", 1));
        Assert.Equal(["re:zero"], await Names(lib, "re:z"));   // no group "re": the colon belongs to the name
    }

    [Fact]
    public async Task A_synonym_shows_the_end_of_its_chain()
    {
        await using var lib = await Lib.NewAsync();
        var fgo = Tag(lib, "fgo", 0);
        var middle = Tag(lib, "fate_go", 0);
        var full = Tag(lib, "fate/grand_order", 2, "series");
        TagSeed.Synonym(lib.Db, fgo, middle);
        TagSeed.Synonym(lib.Db, middle, full);
        await lib.OpenTagsAsync();

        var found = Assert.Single(await Suggest(lib).SuggestAsync("fgo", 10, Ct));

        Assert.Equal(new TagRef("series", "fate/grand_order"), found.Target);
        Assert.Null(Assert.Single(await Suggest(lib).SuggestAsync("grand", 10, Ct)).Target);
    }

    [Fact]
    public async Task Tags_without_files_need_a_rule_or_the_exact_name()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "lonely", 0);
        var synonym = Tag(lib, "long_synonym", 0);
        var target = Tag(lib, "long_target", 0);
        var child = Tag(lib, "long_child", 0);
        var parent = Tag(lib, "long_parent", 0);
        TagSeed.Synonym(lib.Db, synonym, target);
        TagSeed.Parent(lib.Db, child, parent);
        await lib.OpenTagsAsync();

        Assert.Equal(["long_child", "long_parent", "long_synonym", "long_target"], (await Names(lib, "lo")).Order());
        Assert.Empty(await Names(lib, "lone"));
        Assert.Empty(await Names(lib, "onel"));
        Assert.Equal(["lonely"], await Names(lib, "lonely"));
    }

    [Fact]
    public async Task Short_ascii_text_matches_starts_only()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "ab");
        Tag(lib, "abc");
        Tag(lib, "cab");

        Assert.Equal(["ab", "abc"], await Names(lib, "ab"));
        Assert.Equal(["abc"], await Names(lib, "abc"));
        Assert.Equal(["cab"], await Names(lib, "c"));
    }

    [Fact]
    public async Task Japanese_substrings()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "黒猫", 2);
        Tag(lib, "猫耳", 1);
        Tag(lib, "三毛猫の子", 3);
        Tag(lib, "犬", 5);
        Tag(lib, "𠮷野", 1);
        Tag(lib, "大𠮷", 1);

        Assert.Equal(["猫耳", "三毛猫の子", "黒猫"], await Names(lib, "猫"));
        Assert.Equal(["三毛猫の子"], await Names(lib, "毛猫"));
        Assert.Equal(["三毛猫の子"], await Names(lib, "毛猫の"));
        Assert.Equal(["𠮷野", "大𠮷"], await Names(lib, "𠮷"));   // the upper bound of a surrogate pair
        Assert.Empty(await Names(lib, "鳥"));
    }

    [Fact]
    public async Task Wildcards_are_literal()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "100%_pure");
        Tag(lib, "100percent");
        Tag(lib, "a_b");
        Tag(lib, "axb");
        Tag(lib, "say\"cheese\"");
        Tag(lib, "x*y*z");
        Tag(lib, "猫%");
        Tag(lib, "猫a");
        Tag(lib, "黒猫%", 2);
        Tag(lib, "黒猫a");

        Assert.Equal(["100%_pure"], await Names(lib, "100%"));
        Assert.Equal(["100%_pure"], await Names(lib, "0%_p"));
        Assert.Equal(["a_b"], await Names(lib, "a_b"));
        Assert.Equal(["say\"cheese\""], await Names(lib, "\"chee"));
        Assert.Equal(["x*y*z"], await Names(lib, "*y*"));
        Assert.Equal(["猫%", "黒猫%"], await Names(lib, "猫%"));
        Assert.Empty(await Names(lib, "*"));
    }

    [Theory]
    [InlineData("saberr", "saber")]
    [InlineData("sbaer", "saber")]                       // swapped letters leave no trigram in common
    [InlineData("sabr", "saber")]
    [InlineData("artits:wlop", "artist:wlop")]
    [InlineData("artits:WLOP", "artist:wlop")]
    [InlineData("artits：wlop", "artist:wlop")]
    [InlineData("artist:wlpo", "artist:wlop")]
    [InlineData("wlpo", "artist:wlop")]
    [InlineData("long_hiar_with_ribon", "long_hair_with_ribbon")]
    [InlineData("blu_", "blue")]
    [InlineData("rde", "red")]
    [InlineData("rdee", null)]                           // under 5 characters: distance 1 only
    [InlineData("zzzzzz", null)]
    [InlineData("artits:nobody", null)]
    [InlineData("character:wlop", null)]                 // a typed group is kept
    [InlineData("lonley", null)]                         // a tag without files or rules is not offered
    [InlineData("", null)]
    public async Task Closest_name(string typed, string? expected)
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "saber", 2);
        Tag(lib, "sabertooth", 5);
        Tag(lib, "wlop", 1, "artist");
        Tag(lib, "long_hair_with_ribbon");
        Tag(lib, "blue");
        Tag(lib, "red");
        Tag(lib, "lonely", 0);

        Assert.Equal(expected, await Closest(lib, typed));
    }

    [Fact]
    public async Task Closest_prefers_the_smaller_distance_then_the_more_used()
    {
        await using var lib = await Lib.NewAsync();
        Tag(lib, "maple_syrup_bottle", 1);
        Tag(lib, "maple_syrup_bottles", 9);
        Tag(lib, "maple_syrup_battle", 9);
        Tag(lib, "stone", 1);
        Tag(lib, "store", 3);

        Assert.Equal("maple_syrup_bottle", await Closest(lib, "maple_syrup_bottl"));
        Assert.Equal("store", await Closest(lib, "stome"));
    }

    [Fact]
    public async Task Find_takes_one_group_or_any()
    {
        await using var lib = await Lib.NewAsync();
        var general = Tag(lib, "saber", 0);
        var character = Tag(lib, "saber", 3, "character");
        Tag(lib, "rin", 1, "artist");
        var rin = Tag(lib, "rin", 2, "character");
        var suggest = Suggest(lib);

        Assert.Equal(new TagInfo(general, new TagRef("", "saber"), "saber", 0, null), await suggest.FindAsync("", "Saber", Ct));
        Assert.Equal(character, (await suggest.FindAsync("character", "saber", Ct))?.Id);
        Assert.Equal(general, (await suggest.FindAsync(null, "saber", Ct))?.Id);
        Assert.Equal(rin, (await suggest.FindAsync(null, "rin", Ct))?.Id);
        Assert.Null(await suggest.FindAsync("", "rin", Ct));
        Assert.Null(await suggest.FindAsync(null, "nobody", Ct));
        Assert.Null(await suggest.FindAsync(null, " ", Ct));
    }

    [Fact]
    public async Task Recent_is_newest_first()
    {
        await using var lib = await Lib.NewAsync();
        var old = Tag(lib, "old");
        var fresh = Tag(lib, "fresh");
        var middle = Tag(lib, "middle");
        var gone = Tag(lib, "gone", 0);
        Tag(lib, "never");
        lib.Execute($"UPDATE tags SET last_used = CASE id WHEN {old} THEN 1 WHEN {middle} THEN 2 WHEN {fresh} THEN 3 WHEN {gone} THEN 4 END");

        Assert.Equal(["fresh", "middle", "old"], (await Suggest(lib).RecentAsync(10, Ct)).Select(s => s.Ref.Name));
        Assert.Equal(["fresh", "middle"], (await Suggest(lib).RecentAsync(2, Ct)).Select(s => s.Ref.Name));
        Assert.Empty(await Suggest(lib).RecentAsync(0, Ct));
    }

    // A start or a group that many tags have is walked by file count instead of sorted: the same list either way.
    [Fact]
    public async Task Walking_by_file_count_lists_what_sorting_lists()
    {
        await using var lib = await Lib.NewAsync();
        var random = new Random(14);
        string[] parts = ["a", "b", "ab", "_c", "青", "%", "2", "10"];
        var groups = new[] { "", "artist", "character" };
        var made = new HashSet<(string, string)>();
        for (var i = 0; i < 250; i++)
        {
            var name = "a" + string.Concat(Enumerable.Range(0, random.Next(3)).Select(_ => parts[random.Next(parts.Length)]));
            var group = groups[random.Next(groups.Length)];
            if (!made.Add((group, name))) continue;
            var id = TagSeed.Tag(lib.Db, name, group);
            lib.Execute($"UPDATE tags SET file_count = {random.Next(4)} WHERE id = {id}");   // many ties, some without files
        }

        TagSeed.Parent(lib.Db, 1, 2);
        await lib.OpenTagsAsync();

        foreach (var typed in new[] { "a", "ab", "a青", "a_", "aab", "artist:", "artist:a", "character:ab" })
        foreach (var limit in new[] { 1, 10, 1_000 })
        {
            var sorted = await new TagSuggest(lib.Db, lib.Tags) { WalkAbove = int.MaxValue }.SuggestAsync(typed, limit, Ct);
            var walked = await new TagSuggest(lib.Db, lib.Tags) { WalkAbove = 0 }.SuggestAsync(typed, limit, Ct);
            Assert.NotEmpty(sorted);
            Assert.Equal(sorted, walked);
        }
    }

    // The names that are compared are cut down in SQL: nothing near enough may be cut.
    [Fact]
    public async Task Closest_name_finds_what_comparing_every_name_finds()
    {
        await using var lib = await Lib.NewAsync();
        var random = new Random(15);
        const string Letters = "abcde_青猫";
        string Word() => new([.. Enumerable.Range(0, 1 + random.Next(12)).Select(_ => Letters[random.Next(Letters.Length)])]);
        var names = Enumerable.Range(0, 300).Select(_ => Word()).Where(n => TagName.Canonical(n) == n).Distinct().ToList();
        var counts = new Dictionary<string, int>();
        foreach (var name in names)
        {
            var id = TagSeed.Tag(lib.Db, name);
            counts[name] = 1 + random.Next(3);
            lib.Execute($"UPDATE tags SET file_count = {counts[name]} WHERE id = {id}");
        }

        var found = 0;
        for (var i = 0; i < 400; i++)
        {
            var typed = names[random.Next(names.Count)].ToCharArray().ToList();
            for (var edits = random.Next(4); edits > 0 && typed.Count > 0; edits--)
            {
                var at = random.Next(typed.Count);
                switch (random.Next(4))
                {
                    case 0: typed.RemoveAt(at); break;
                    case 1: typed.Insert(at, Letters[random.Next(Letters.Length)]); break;
                    case 2: typed[at] = Letters[random.Next(Letters.Length)]; break;
                    default:
                        if (at > 0) (typed[at - 1], typed[at]) = (typed[at], typed[at - 1]);
                        break;
                }
            }

            var name = new string([.. typed]);
            if (TagName.Canonical(name) != name || name.Length is < 3 or > 10) continue;
            var allowed = name.Length < 5 ? 1 : 2;
            var expected = names.Select(n => (Name: n, Distance: Distance(name, n))).Where(x => x.Distance <= allowed)
                .OrderBy(x => x.Distance).ThenByDescending(x => counts[x.Name]).ThenBy(x => x.Name, StringComparer.Ordinal)
                .Select(x => x.Name).FirstOrDefault();

            Assert.Equal(expected, await Closest(lib, name));
            if (expected is not null) found++;
        }

        Assert.True(found > 100, $"{found} found");
    }

    // Restricted Damerau-Levenshtein, the whole table (no character here is a surrogate pair).
    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
        {
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
        }

        return d[a.Length, b.Length];
    }

    [Fact]
    public async Task A_cancelled_call_throws()
    {
        await using var lib = await Lib.NewAsync();
        var cancelled = new CancellationToken(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Suggest(lib).SuggestAsync("a", 10, cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Suggest(lib).ClosestAsync("abc", cancelled));
    }
}
