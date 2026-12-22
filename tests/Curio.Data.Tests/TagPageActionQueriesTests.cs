using Curio.Core.Undo;
using Curio.Data.Library;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;
using Curio.Core.Tags;
using Xunit;

namespace Curio.Data.Tests;

/// <summary>What the Tags page's dialogs read, and the delete of unused tags.</summary>
public sealed class TagPageActionQueriesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly LibrarySession _session;
    private readonly SqliteDatabase _db;

    public TagPageActionQueriesTests()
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

    private long[] Files(int count) => [.. SearchSeed.InsertMany(_db, count, (_, _) => { })];

    private void Sql(string sql) => _db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        return cmd.ExecuteNonQuery();
    }, Ct).GetAwaiter().GetResult();

    private Task<TagService> Service() => TagService.OpenAsync(_db, new TagIndex(_db), new FakeClock(1_000));

    [Fact]
    public async Task Use_counts_each_file_and_rule_once()
    {
        var files = Files(4);
        var (a, b, c) = (TagSeed.Tag(_db, "a"), TagSeed.Tag(_db, "b"), TagSeed.Tag(_db, "c"));
        TagSeed.Give(_db, a, files[0], files[1]);
        TagSeed.Give(_db, b, files[1], files[2]);
        Sql($"UPDATE files SET status = 'trashed' WHERE id = {files[2]}");
        TagSeed.Parent(_db, a, b);    // between the two: one rule
        TagSeed.Synonym(_db, c, a);

        Assert.Equal(new TagUse(2, 3, 1, 2), await TagPageQueries.UseAsync(_db, [a, b], Ct));
        Assert.Equal(new TagUse(1, 2, 1, 1), await TagPageQueries.UseAsync(_db, [b, 9_999], Ct));
        Assert.Equal(new TagUse(0, 0, 0, 0), await TagPageQueries.UseAsync(_db, [9_999], Ct));
    }

    [Fact]
    public async Task Rules_of_a_tag_are_the_stored_ones_a_loop_included()
    {
        var (saber, fate, sabre, alter) = (TagSeed.Tag(_db, "saber", "character"), TagSeed.Tag(_db, "fate", "series"),
            TagSeed.Tag(_db, "sabre"), TagSeed.Tag(_db, "alter"));
        TagSeed.Parent(_db, saber, fate);
        TagSeed.Synonym(_db, sabre, saber);
        TagSeed.Parent(_db, alter, saber);
        TagSeed.Parent(_db, fate, saber);   // closes a loop: stored all the same
        TagSeed.Synonym(_db, saber, alter);

        var rules = await TagPageQueries.RulesAsync(_db, saber, Ct);

        Assert.Equal(
            [
                (TagRuleKind.SynonymOf, "alter"), (TagRuleKind.Synonym, "sabre"), (TagRuleKind.Parent, "series:fate"),
                (TagRuleKind.Child, "alter"), (TagRuleKind.Child, "series:fate"),
            ],
            rules.Select(r => (r.Kind, r.OtherRef.ToString())));
        Assert.All(rules, r => Assert.Equal(saber, r.Tag));
    }

    [Fact]
    public async Task Unused_tags_have_no_file_and_no_rule()
    {
        var files = Files(1);
        var (used, trashed, child, parent, synonym, target) = (TagSeed.Tag(_db, "used"), TagSeed.Tag(_db, "trashed"),
            TagSeed.Tag(_db, "child"), TagSeed.Tag(_db, "parent"), TagSeed.Tag(_db, "synonym"), TagSeed.Tag(_db, "target"));
        var (lone, grouped) = (TagSeed.Tag(_db, "zz_lone"), TagSeed.Tag(_db, "lone", "artist"));
        TagSeed.Give(_db, used, files[0]);
        TagSeed.Give(_db, trashed, files[0]);
        Sql($"UPDATE files SET status = 'trashed' WHERE id = {files[0]}");
        TagSeed.Parent(_db, child, parent);
        TagSeed.Synonym(_db, synonym, target);

        var unused = await TagPageQueries.UnusedAsync(_db, Ct);

        Assert.Equal([lone, grouped], unused.Select(t => t.Id));   // by group order, then name
        Assert.Equal(["zz_lone", "artist:lone"], unused.Select(t => t.Ref.ToString()));
    }

    [Fact]
    public async Task Deleting_unused_tags_leaves_those_that_are_in_use_by_now_and_undoes_in_one_step()
    {
        var files = Files(1);
        var (a, b, used, ruled) = (TagSeed.Tag(_db, "a"), TagSeed.Tag(_db, "b"), TagSeed.Tag(_db, "used"), TagSeed.Tag(_db, "ruled"));
        TagSeed.Give(_db, used, files[0]);
        TagSeed.Parent(_db, ruled, used);
        await using var tags = await Service();

        var (change, deleted) = await tags.DeleteUnusedAsync([a, b, used, ruled, 9_999], Ct);

        Assert.Null(change.Refusal);
        Assert.Equal(2, deleted);
        Assert.Equal(UndoKinds.TagsCleared, change.Undo!.Kind);
        Assert.Equal([ruled, used], (await TagPageQueries.IdsAsync(_db, "", null, TagSort.Name, false, Ct)));

        await change.Undo.UndoAsync(null, Ct);
        Assert.Equal([a, b, ruled, used], await TagPageQueries.IdsAsync(_db, "", null, TagSort.Name, false, Ct));

        var (nothing, none) = await tags.DeleteUnusedAsync([used], Ct);
        Assert.Equal((null, 0), (nothing.Undo, none));
    }
}
