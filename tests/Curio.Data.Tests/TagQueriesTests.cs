using Curio.Core.Tags;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

public sealed class TagQueriesTests : IAsyncLifetime
{
    private TagServiceFilesTests.Lib _lib = null!;
    private SqliteDatabase _db => _lib.Db;

    public async ValueTask InitializeAsync() => _lib = await TagServiceFilesTests.Lib.NewAsync();

    public async ValueTask DisposeAsync() => await _lib.DisposeAsync();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Given_and_shown_counts()
    {
        // Two synonyms, a parent chain, and files that have random sets of them.
        var tags = Enumerable.Range(0, 8).Select(i => TagSeed.Tag(_db, "t" + i)).ToArray();
        TagSeed.Synonym(_db, tags[1], tags[0]);
        TagSeed.Parent(_db, tags[0], tags[2]);
        TagSeed.Parent(_db, tags[2], tags[3]);
        TagSeed.Parent(_db, tags[4], tags[3]);
        var graph = TagGraph.Build([(tags[1], tags[0])], [(tags[0], tags[2]), (tags[2], tags[3]), (tags[4], tags[3])]);

        var files = _lib.Files(12_000);   // more than two slices
        var random = new Random(16);
        var given = files.ToDictionary(f => f, _ => tags.Where(_ => random.Next(5) == 0).ToArray());
        foreach (var tag in tags)
            TagSeed.Give(_db, tag, [.. files.Where(f => given[f].Contains(tag))]);

        var shown = new Dictionary<long, int>();
        var direct = new Dictionary<long, int>();
        foreach (var file in files)
        {
            foreach (var row in graph.Shown(given[file])) shown[row.Tag] = shown.GetValueOrDefault(row.Tag) + 1;
            foreach (var tag in given[file].Select(graph.Resolve).Distinct()) direct[tag] = direct.GetValueOrDefault(tag) + 1;
        }

        var result = await TagQueries.GivenAsync(_db, files, graph, Ct);

        Assert.Equal(12_000, result.Files);
        Assert.Equal(shown.OrderBy(p => p.Key), result.Shown.OrderBy(p => p.Key));
        Assert.Equal(direct.OrderBy(p => p.Key), result.Given.OrderBy(p => p.Key));
        Assert.Null(result.Rating);
        Assert.False(result.MixedRating);
    }

    [Fact]
    public async Task Rating_is_one_or_mixed()
    {
        var files = _lib.Files(3);
        await Rate(files[..2], 2);
        var mixed = await TagQueries.GivenAsync(_db, files, TagGraph.Empty, Ct);
        Assert.True(mixed.MixedRating);
        Assert.Null(mixed.Rating);

        await Rate(files, 0);
        var one = await TagQueries.GivenAsync(_db, files, TagGraph.Empty, Ct);
        Assert.Equal(FileRating.General, one.Rating);
        Assert.False(one.MixedRating);

        await Rate(files[..1], 3);
        Assert.True((await TagQueries.GivenAsync(_db, files, TagGraph.Empty, Ct)).MixedRating);
    }

    [Fact]
    public async Task A_cancelled_count_throws()
    {
        var files = _lib.Files(3);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TagQueries.GivenAsync(_db, files, TagGraph.Empty, cts.Token));
    }

    [Fact]
    public async Task Get_reads_the_tags_asked_for()
    {
        var sky = TagSeed.Tag(_db, "sky");
        var saber = TagSeed.Tag(_db, "saber", "character");
        TagSeed.Tag(_db, "unasked");
        var files = _lib.Files(2);
        TagSeed.Give(_db, sky, files);

        var tags = await TagQueries.GetAsync(_db, [sky, saber, 9999], Ct);

        Assert.Equal(2, tags.Count);
        Assert.Equal(new TagInfo(sky, new TagRef("", "sky"), "sky", 2, null), tags[sky]);
        Assert.Equal(new TagInfo(saber, new TagRef("character", "saber"), "saber", 0, null), tags[saber]);
    }

    private Task Rate(long[] files, int rating) => _db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd("UPDATE files SET rating = $r WHERE id IN (SELECT value FROM json_each($f))", tx)
            .P("$r", rating).P("$f", "[" + string.Join(',', files) + "]");
        return cmd.ExecuteNonQuery();
    });
}
