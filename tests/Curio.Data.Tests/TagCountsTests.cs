using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Tags;
using Lib = Curio.Data.Tests.TagServiceFilesTests.Lib;

namespace Curio.Data.Tests;

/// <summary>Match counts and the recount of the stored counts (plan M2a, Task 20).</summary>
public class TagCountsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Func<CancellationToken, Task> Go = static _ => Task.CompletedTask;

    private static Task Recompute(Lib lib, params long[] tags) =>
        TagCounts.RecomputeMatchesAsync(lib.Db, lib.Index, tags.Length == 0 ? null : tags, Go, Ct);

    private static List<string> Matches(Lib lib) => lib.Query("SELECT id, match_count FROM tags ORDER BY id");

    // What each tag with rules should say: the files outside the Trash that show it, one by one.
    private static List<string> Naive(Lib lib)
    {
        var graph = lib.Index.Graph;
        var given = lib.Query("SELECT f.id, t.tag_id FROM file_tags t JOIN files f ON f.id = t.file_id WHERE f.status <> 'trashed'")
            .Select(l => l.Split(',').Select(long.Parse).ToArray()).GroupBy(p => p[0], p => p[1]).ToList();
        return [.. lib.Query("SELECT id FROM tags ORDER BY id").Select(long.Parse).Select(tag =>
        {
            if (!graph.HasRules(tag)) return $"{tag},-";
            var all = graph.Expand(tag).ToHashSet();
            return $"{tag},{given.Count(f => f.Any(all.Contains))}";
        })];
    }

    [Fact]
    public async Task Match_counts_equal_a_naive_count()
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(60);
        var random = new Random(20);
        var tags = Enumerable.Range(0, 30).Select(i => TagSeed.Tag(lib.Db, "t" + i)).ToArray();
        foreach (var tag in tags) TagSeed.Give(lib.Db, tag, [.. files.Where(_ => random.Next(8) == 0)]);
        for (var i = 0; i < 6; i++) TagSeed.Synonym(lib.Db, tags[i], tags[6 + i]);
        for (var i = 8; i < 24; i += 2) TagSeed.Parent(lib.Db, tags[i], tags[i + 3]);
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id % 7 = 0");
        lib.Execute($"UPDATE tags SET match_count = 99 WHERE id = {tags[29]}");   // no rule touches it: cleared
        await lib.OpenTagsAsync();

        await Recompute(lib);

        Assert.Equal(Naive(lib), Matches(lib));
        Assert.Contains(Matches(lib), l => !l.EndsWith(",-", StringComparison.Ordinal) && !l.EndsWith(",0", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_recount_of_changed_tags_reaches_their_preferred_forms_and_parents()
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(3);
        var (old, name, parent, top, other) = (TagSeed.Tag(lib.Db, "old"), TagSeed.Tag(lib.Db, "name"), TagSeed.Tag(lib.Db, "parent"),
            TagSeed.Tag(lib.Db, "top"), TagSeed.Tag(lib.Db, "other"));
        TagSeed.Synonym(lib.Db, old, name);
        TagSeed.Parent(lib.Db, name, parent);
        TagSeed.Parent(lib.Db, parent, top);
        TagSeed.Synonym(lib.Db, other, TagSeed.Tag(lib.Db, "elsewhere"));
        await lib.OpenTagsAsync();
        TagSeed.Give(lib.Db, old, files[0], files[1]);

        await Recompute(lib, old);

        Assert.Equal([$"{old},2", $"{name},2", $"{parent},2", $"{top},2", $"{other},-", $"{other + 1},-"], Matches(lib));
    }

    [Fact]
    public async Task Many_affected_tags_recount_every_tag_with_rules()
    {
        await using var lib = await Lib.NewAsync();
        var tags = Enumerable.Range(0, 1_001).Select(i => TagSeed.Tag(lib.Db, "t" + i)).ToArray();
        var (child, parent) = (TagSeed.Tag(lib.Db, "child"), TagSeed.Tag(lib.Db, "parent"));
        TagSeed.Parent(lib.Db, child, parent);
        await lib.OpenTagsAsync();

        await Recompute(lib, tags);

        Assert.Equal(["0", "0"], lib.Query("SELECT match_count FROM tags WHERE match_count IS NOT NULL"));
    }

    [Fact]
    public async Task A_recount_yields_between_batches_and_stops_when_asked()
    {
        await using var lib = await Lib.NewAsync();
        var parent = TagSeed.Tag(lib.Db, "parent");
        for (var i = 0; i < 450; i++) TagSeed.Parent(lib.Db, TagSeed.Tag(lib.Db, "t" + i), parent);
        await lib.OpenTagsAsync();
        using var stop = new CancellationTokenSource();
        var batches = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TagCounts.RecomputeMatchesAsync(lib.Db, lib.Index, null, _ =>
        {
            if (++batches == 2) stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token));

        Assert.Equal(2, batches);
        Assert.Equal("200", Assert.Single(lib.Query("SELECT count(*) FROM tags WHERE match_count IS NOT NULL")));
    }

    // The stored count of every tag against the naive one, after recounting only what the changes named.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Recounts_of_changed_tags_keep_every_count_equal_to_a_naive_one(int seed)
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(40);
        var random = new Random(seed);
        var tags = Enumerable.Range(0, 14).Select(i => TagSeed.Tag(lib.Db, "t" + i)).ToList();
        foreach (var tag in tags) TagSeed.Give(lib.Db, tag, [.. files.Where(_ => random.Next(8) == 0)]);
        for (var i = 0; i < 3; i++) TagSeed.Synonym(lib.Db, tags[i], tags[3 + i]);
        for (var i = 6; i < 10; i++) TagSeed.Parent(lib.Db, tags[i], tags[i + 1]);
        await lib.OpenTagsAsync();
        await Recompute(lib);
        var changed = new HashSet<long>();
        lib.Tags.Changed += e => changed.UnionWith(e.Tags);

        for (var step = 0; step < 150; step++)
        {
            var alive = lib.Query("SELECT id FROM tags ORDER BY id").Select(long.Parse).ToArray();
            long Any() => alive[random.Next(alive.Length)];
            long[] some = [.. files.Where(_ => random.Next(10) == 0)];
            var what = random.Next(8);
            switch (what)
            {
                case 0:
                    var name = lib.Query($"SELECT name FROM tags WHERE id = {Any()}")[0];
                    await lib.Tags.AddAsync(some, [new TagRequest(new TagRef("", name), name)], null, Ct);
                    break;
                case 1: await lib.Tags.RemoveAsync(some, [Any()], null, Ct); break;
                case 2: await lib.Tags.AddSynonymAsync(Any(), Any(), Ct); break;
                case 3: await lib.Tags.AddParentAsync(Any(), Any(), Ct); break;
                case 4:
                    foreach (var tag in alive.Where(_ => random.Next(2) == 0)) await lib.Tags.RemoveSynonymAsync(tag, Ct);
                    break;
                case 5:
                    var rule = lib.Query("SELECT child_id, parent_id FROM tag_parents ORDER BY random() LIMIT 1");
                    if (rule.Count > 0)
                    {
                        var ends = rule[0].Split(',').Select(long.Parse).ToArray();
                        await lib.Tags.RemoveParentAsync(ends[0], ends[1], Ct);
                    }

                    break;
                case 6:
                    // The Trash, as the App tells it: the tags given to the files.
                    var file = files[random.Next(files.Length)];
                    lib.Execute($"UPDATE files SET status = iif(status = 'trashed', 'archived', 'trashed') WHERE id = {file}");
                    lib.Index.Changed([], SetSource.Status);
                    changed.UnionWith(lib.Query($"SELECT tag_id FROM file_tags WHERE file_id = {file}").Select(long.Parse));
                    break;
                default:
                    if (alive.Length > 8 && random.Next(3) == 0) await lib.Tags.MergeAsync(Any(), Any(), random.Next(2) == 0, Ct);
                    break;
            }

            if (changed.Count == 0) continue;
            await Recompute(lib, [.. changed]);
            changed.Clear();

            var (expected, actual) = (Naive(lib), Matches(lib));
            Assert.True(expected.SequenceEqual(actual),
                $"step {step} (change {what}): expected {string.Join(" ", expected)}; got {string.Join(" ", actual)}");
        }
    }

    [Fact]
    public async Task Synonyms_of_an_affected_tag_are_recounted_too()
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(3);
        var (old, name, older, child) = (TagSeed.Tag(lib.Db, "old"), TagSeed.Tag(lib.Db, "name"), TagSeed.Tag(lib.Db, "older"),
            TagSeed.Tag(lib.Db, "child"));
        TagSeed.Synonym(lib.Db, old, name);
        TagSeed.Synonym(lib.Db, older, old);
        TagSeed.Parent(lib.Db, child, name);
        await lib.OpenTagsAsync();
        await Recompute(lib);

        TagSeed.Give(lib.Db, name, files[0], files[1]);
        lib.Index.Changed([name]);
        await Recompute(lib, name);
        Assert.Equal([$"{old},2", $"{name},2", $"{older},2", $"{child},0"], Matches(lib));

        TagSeed.Give(lib.Db, child, files[2]);   // shows the parent, and so its synonyms
        lib.Index.Changed([child]);
        await Recompute(lib, child);
        Assert.Equal([$"{old},3", $"{name},3", $"{older},3", $"{child},1"], Matches(lib));
    }

    [Fact]
    public async Task A_recount_neither_fills_nor_reorders_the_set_cache()
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(10);
        var tags = Enumerable.Range(0, 3).Select(i => TagSeed.Tag(lib.Db, "t" + i)).ToArray();
        foreach (var tag in tags) TagSeed.Give(lib.Db, tag, [.. files.Take(4)]);
        TagSeed.Parent(lib.Db, tags[0], tags[1]);
        await lib.OpenTagsAsync();
        var keys = tags.Select(t => (SetKey)new SetKey.Tag(t)).ToArray();
        var size = (await new TagIndex(lib.Db).GetAsync([keys[0]], Ct))[keys[0]].Bytes;
        var index = new TagIndex(lib.Db, 2 * size) { Graph = lib.Index.Graph };
        await index.GetAsync([keys[0]], Ct);
        await index.GetAsync([keys[1]], Ct);

        await TagCounts.RecomputeMatchesAsync(lib.Db, index, null, Go, Ct);

        Assert.Equal(["4", "4"], lib.Query("SELECT match_count FROM tags WHERE match_count IS NOT NULL"));
        Assert.Equal(2 * size, index.Bytes);
        await index.GetAsync([keys[2]], Ct);   // the one used longest ago goes
        Assert.False(index.IsCached(keys[0]), "the recount made the first set the most recently used one");
        Assert.True(index.IsCached(keys[1]));
    }

    [Fact]
    public async Task A_recount_reads_its_sets_in_small_groups()
    {
        await using var lib = await Lib.NewAsync();
        var parent = TagSeed.Tag(lib.Db, "parent");
        for (var i = 0; i < 99; i++) TagSeed.Parent(lib.Db, TagSeed.Tag(lib.Db, "t" + i), parent);
        await lib.OpenTagsAsync();
        var loads = 0;
        lib.Index.Loaded = () => loads++;

        await Recompute(lib);

        Assert.True(loads >= 5, $"100 sets in {loads} loads");
    }

    [Fact]
    public async Task Check_repairs_wrong_counts()
    {
        await using var lib = await Lib.NewAsync();
        var files = lib.Files(2_500);   // more than one slice
        var (a, b, none) = (TagSeed.Tag(lib.Db, "a"), TagSeed.Tag(lib.Db, "b"), TagSeed.Tag(lib.Db, "none"));
        TagSeed.Give(lib.Db, a, files[0], files[1], files[2_400]);
        TagSeed.Give(lib.Db, b, files[1]);
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {files[2]}");
        lib.Execute($"UPDATE files SET tag_count = 9 WHERE id IN ({files[0]}, {files[1]}, {files[2_499]})");
        lib.Execute($"UPDATE tags SET file_count = 7 WHERE id IN ({a}, {none})");
        var slices = 0;
        Task Between(CancellationToken _)
        {
            slices++;
            return Task.CompletedTask;
        }

        Assert.Equal((3, 2), await TagCounts.CheckAsync(lib.Db, repair: false, Between, Ct));
        Assert.Equal("9", Assert.Single(lib.Query($"SELECT tag_count FROM files WHERE id = {files[0]}")));
        Assert.True(slices >= 3, $"{slices} slices");

        Assert.Equal((3, 2), await TagCounts.CheckAsync(lib.Db, repair: true, Between, Ct));

        TagSeed.AssertCounts(lib.Db);
        Assert.Equal((0, 0), await TagCounts.CheckAsync(lib.Db, repair: true, Between, Ct));
    }

    [Fact]
    public async Task Check_can_be_stopped_between_slices()
    {
        await using var lib = await Lib.NewAsync();
        lib.Files(5_000);
        lib.Execute("UPDATE files SET tag_count = 1");
        using var stop = new CancellationTokenSource();
        var slices = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TagCounts.CheckAsync(lib.Db, true, _ =>
        {
            if (++slices == 2) stop.Cancel();
            return Task.CompletedTask;
        }, stop.Token));

        Assert.Equal("3000", Assert.Single(lib.Query("SELECT count(*) FROM files WHERE tag_count = 1")));
    }
}
