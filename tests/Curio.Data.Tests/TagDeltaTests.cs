using Curio.Core.Search;
using Curio.Core.Undo;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;
using Lib = Curio.Data.Tests.TagServiceFilesTests.Lib;

namespace Curio.Data.Tests;

/// <summary>
/// The undo of changes to the tags themselves (names, rules, groups), which <c>TagService</c> makes from Task 10 on: here
/// each change is written by hand and the step filled as its maker has to.
/// </summary>
public class TagDeltaTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<string> Dump(Lib lib) =>
    [
        .. lib.Query("SELECT 'tag', t.id, g.name, t.name, t.display, t.file_count, t.match_count, t.last_used, t.created_at FROM tags t JOIN tag_groups g ON g.id = t.group_id ORDER BY t.id"),
        .. lib.Rows(),
        .. lib.Rejections(),
        .. lib.Query("SELECT 'synonym', tag_id, target_id, source, created_at FROM tag_aliases ORDER BY 2"),
        .. lib.Query("SELECT 'parent', child_id, parent_id, source, created_at FROM tag_parents ORDER BY 2, 3"),
        .. lib.Query("SELECT 'group', name, display, color, position, built_in FROM tag_groups ORDER BY name"),
        .. lib.Query("SELECT 'file', id, rating, status, tag_count FROM files ORDER BY id"),
    ];

    private static Task<int> Change(Lib lib, Action<SqliteConnection, SqliteTransaction> work) => lib.Db.Writer.RunAsync((c, tx) =>
    {
        work(c, tx);
        return 0;
    }, Ct);

    private static void Run(SqliteConnection c, SqliteTransaction tx, string sql)
    {
        using var cmd = c.Cmd(sql, tx);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Deletes tag <c>x</c> (on the files, with a synonym, a parent and a rejection) and fills the step.</summary>
    private static async Task<(TagDelta Step, long X, long W, long Z, long[] Files)> DeletedTag(Lib lib, int count)
    {
        var f = lib.Files(count);
        var (x, w, z) = (TagSeed.Tag(lib.Db, "x"), TagSeed.Tag(lib.Db, "w"), TagSeed.Tag(lib.Db, "z"));
        await lib.Tags.AddAsync(f, [new TagRequest(new("", "x"), "x")], null, Ct);
        TagSeed.Synonym(lib.Db, w, x);
        TagSeed.Parent(lib.Db, x, z);
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[0]}, {x}, 4)");
        await lib.OpenTagsAsync();
        return (await Delete(lib, x, w, z, f), x, w, z, f);
    }

    private static async Task<TagDelta> Delete(Lib lib, long x, long w, long z, long[] f)
    {
        var step = new TagDelta(lib.Tags, UndoKinds.TagDeleted) { Atomic = true };
        await Change(lib, (c, tx) =>
        {
            step.Remember(c, tx, [x, w, z]);
            using (var cmd = c.Cmd("SELECT name, display, match_count, last_used, created_at FROM tags WHERE id = $id", tx).P("$id", x))
            using (var r = cmd.ExecuteReader())
            {
                Assert.True(r.Read());
                step.TagsDeleted.Add(new TagRecord(x, "", r.GetString(0), r.GetString(1), r.GetInt64OrNull(2), r.GetInt64OrNull(3), r.GetInt64(4)));
            }

            step.RowsRemoved.AddRange(TagRows.Remove(c, tx, [.. f.Select(file => new FileTagRow(x, file, 1, 1_000))]));
            step.RejectionsRemoved.Add(new RejectionRow(f[0], x, 4));
            step.SynonymsRemoved.Add(new SynonymRow(w, x, "manual", 0));
            step.ParentsRemoved.Add(new ParentRow(x, z, "manual", 0));
            Run(c, tx, $"DELETE FROM tags WHERE id = {x}");
        });
        step.Seal();
        lib.Index.Graph = Curio.Core.Tags.TagGraph.Empty;
        lib.Events.Clear();
        return step;
    }

    [Fact]
    public async Task A_deleted_tag_comes_back_with_its_id_rows_and_rules()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, w, z) = (TagSeed.Tag(lib.Db, "x"), TagSeed.Tag(lib.Db, "w"), TagSeed.Tag(lib.Db, "z"));
        await lib.Tags.AddAsync(f, [new TagRequest(new("", "x"), "x")], null, Ct);
        TagSeed.Synonym(lib.Db, w, x);
        TagSeed.Parent(lib.Db, x, z);
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[0]}, {x}, 4)");
        var before = Dump(lib);
        var step = await Delete(lib, x, w, z, f);
        Assert.Empty(await lib.Indexed(x));

        var undone = await step.UndoAsync(null, Ct);

        Assert.Equal(new UndoResult(2, 0), undone);
        Assert.Equal(before, Dump(lib));
        Assert.Equal(x, lib.Index.Graph.Resolve(w));
        Assert.Equal(2, (await lib.Indexed(x)).Length);
        var e = Assert.Single(lib.Events);
        Assert.True(e.Rules);
        Assert.Contains(x, e.Tags);
        TagSeed.AssertCounts(lib.Db);
        Assert.Equal(new UndoResult(0, 0), await step.UndoAsync(null, Ct));
        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task A_structure_undo_is_one_transaction()
    {
        await using var lib = await Lib.NewAsync();
        var (step, _, _, _, f) = await DeletedTag(lib, 6_000);
        var deleted = Dump(lib);
        lib.Execute($"CREATE TRIGGER boom BEFORE INSERT ON file_tags WHEN new.file_id = {f[5_500]} BEGIN SELECT RAISE(ABORT, 'boom'); END");

        await Assert.ThrowsAsync<SqliteException>(() => step.UndoAsync(null, Ct));

        Assert.Equal(deleted, Dump(lib));
    }

    [Fact]
    public async Task A_tag_made_since_with_the_name_takes_the_rows_and_rules()
    {
        await using var lib = await Lib.NewAsync();
        var (step, x, w, z, f) = await DeletedTag(lib, 2);
        var made = await lib.Tags.EnsureTagAsync(new TagRequest(new("", "x"), "x"), Ct);

        var undone = await step.UndoAsync(null, Ct);

        Assert.Equal(new UndoResult(2, 0), undone);
        Assert.NotEqual(x, made);
        Assert.Equal([$"{w},{made}"], lib.Query("SELECT tag_id, target_id FROM tag_aliases"));
        Assert.Equal([$"{made},{z}"], lib.Query("SELECT child_id, parent_id FROM tag_parents"));
        Assert.Equal([$"{f[0]},{made},4"], lib.Rejections());
        Assert.Equal(2, lib.Rows().Count);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_rule_that_would_now_make_a_loop_is_counted_as_gone()
    {
        await using var lib = await Lib.NewAsync();
        var (step, x, w, z, _) = await DeletedTag(lib, 1);
        TagSeed.Parent(lib.Db, z, w);   // w is x again after the undo, and x had the parent z

        var undone = await step.UndoAsync(null, Ct);

        Assert.Equal(new UndoResult(1, 1), undone);
        Assert.Equal([$"{z},{w}"], lib.Query("SELECT child_id, parent_id FROM tag_parents"));
        Assert.Equal([$"{w},{x}"], lib.Query("SELECT tag_id, target_id FROM tag_aliases"));
    }

    [Fact]
    public async Task Names_created_tags_and_groups_go_back()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        lib.Execute("INSERT INTO tag_groups(id, name, display, color, position) VALUES (6, 'extra', 'Extra', 'teal', 5)");
        var (x, ann) = (TagSeed.Tag(lib.Db, "x"), TagSeed.Tag(lib.Db, "cast:ann"));
        var moved = TagSeed.Tag(lib.Db, "bob", "extra");
        TagSeed.Give(lib.Db, x, f);
        await lib.OpenTagsAsync();
        var before = Dump(lib);
        var step = new TagDelta(lib.Tags, UndoKinds.TagRenamed) { Atomic = true };
        await Change(lib, (c, tx) =>
        {
            step.Remember(c, tx, [x, ann, moved]);
            // Rename x, keeping the old name as a synonym.
            step.TagsRenamed.Add(new OldTagName(x, "", "x", "x"));
            Run(c, tx, $"UPDATE tags SET name = 'y', display = 'Y' WHERE id = {x}");
            Run(c, tx, "INSERT INTO tags(id, group_id, name, display, created_at) VALUES (100, 1, 'x', 'x', 9)");
            step.TagsCreated.Add(new TagRecord(100, "", "x", "x", null, null, 9));
            Run(c, tx, $"INSERT INTO tag_aliases(tag_id, target_id, created_at) VALUES (100, {x}, 9)");
            step.SynonymsAdded.Add(new SynonymRow(100, x, "manual", 9));
            Run(c, tx, $"INSERT INTO tag_parents(child_id, parent_id, created_at) VALUES ({x}, {ann}, 9)");
            step.ParentsAdded.Add(new ParentRow(x, ann, "manual", 9));
            // A new group takes the tags that start like it.
            Run(c, tx, "INSERT INTO tag_groups(id, name, display, color, position) VALUES (7, 'cast', 'Cast', 'pink', 6)");
            step.GroupsAdded.Add(new GroupRecord(7, "cast", "Cast", "pink", 6, false));
            step.TagsRenamed.Add(new OldTagName(ann, "", "cast:ann", "cast:ann"));
            Run(c, tx, $"UPDATE tags SET group_id = 7, name = 'ann', display = 'ann' WHERE id = {ann}");
            // A group is deleted and its tag moves to general; another changes its colour.
            step.TagsRenamed.Add(new OldTagName(moved, "extra", "bob", "bob"));
            Run(c, tx, $"UPDATE tags SET group_id = 1 WHERE id = {moved}");
            step.GroupsRemoved.Add(new GroupRecord(6, "extra", "Extra", "teal", 5, false));
            Run(c, tx, "DELETE FROM tag_groups WHERE id = 6");
            step.GroupsChanged.Add(new GroupRecord(2, "artist", "artist", "red", 1, true));
            Run(c, tx, "UPDATE tag_groups SET color = 'grey' WHERE id = 2");
        });
        lib.Events.Clear();

        var undone = await step.UndoAsync(null, Ct);

        Assert.Equal(new UndoResult(0, 0), undone);
        Assert.Equal(before, Dump(lib));
        Assert.Equal(["", "artist", "character", "series", "meta", "extra"], lib.Tags.Groups.Select(g => g.Name));
        Assert.Equal("red", lib.Tags.Groups[1].Color);
        var e = Assert.Single(lib.Events);
        Assert.True(e.Rules && e.Groups);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task A_rule_made_again_since_is_not_taken_away()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b, c_) = (TagSeed.Tag(lib.Db, "a"), TagSeed.Tag(lib.Db, "b"), TagSeed.Tag(lib.Db, "c"));
        var step = new TagDelta(lib.Tags, UndoKinds.RuleAdded) { Atomic = true };
        step.SynonymsAdded.Add(new SynonymRow(a, b, "manual", 1));
        step.ParentsAdded.Add(new ParentRow(b, c_, "manual", 1));
        lib.Execute($"INSERT INTO tag_aliases(tag_id, target_id, created_at) VALUES ({a}, {b}, 2)");
        lib.Execute($"INSERT INTO tag_parents(child_id, parent_id, created_at) VALUES ({b}, {c_}, 2)");

        await step.UndoAsync(null, Ct);

        Assert.Equal([$"{a},{b}"], lib.Query("SELECT tag_id, target_id FROM tag_aliases"));
        Assert.Equal([$"{b},{c_}"], lib.Query("SELECT child_id, parent_id FROM tag_parents"));
    }

}
