using System.Globalization;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Tags;
using Lib = Curio.Data.Tests.TagServiceFilesTests.Lib;

namespace Curio.Data.Tests;

/// <summary>Names, rules and groups of tags, and their undo (plan M2a, Task 10).</summary>
public class TagServiceStructureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<string> Dump(Lib lib) =>
    [
        .. lib.Query("SELECT 'tag', t.id, g.name, t.name, t.display, t.file_count, t.match_count, t.last_used, t.created_at FROM tags t JOIN tag_groups g ON g.id = t.group_id ORDER BY t.id"),
        .. lib.Rows(),
        .. lib.Rejections(),
        .. lib.Query("SELECT 'synonym', tag_id, target_id, source, created_at FROM tag_aliases ORDER BY 2"),
        .. lib.Query("SELECT 'parent', child_id, parent_id, source, created_at FROM tag_parents ORDER BY 2, 3"),
        .. lib.Query("SELECT 'group', id, name, display, color, position, built_in FROM tag_groups ORDER BY name"),
        .. lib.Query("SELECT 'file', id, rating, status, tag_count FROM files ORDER BY id"),
    ];

    private static TagRequest Req(string name, string group = "", string? display = null) => new(new TagRef(group, name), display ?? name);

    private static Task<long> Tag(Lib lib, string name, string group = "") => lib.Tags.EnsureTagAsync(Req(name, group), Ct);

    private static async Task Give(Lib lib, long[] files, params string[] names) =>
        await lib.Tags.AddAsync(files, [.. names.Select(n => Req(n))], null, Ct);

    private static IUndoStep Done(TagChange change)
    {
        Assert.Null(change.Refusal);
        return Assert.IsAssignableFrom<IUndoStep>(change.Undo);
    }

    private static void Refused(TagChange change, TagRefusalKind kind, params long[] tags)
    {
        Assert.Null(change.Undo);
        Assert.Equal(kind, change.Refusal?.Kind);
        Assert.Equal(tags, change.Refusal!.Tags);
    }

    private static Task<UndoResult> Undo(IUndoStep step) => step.UndoAsync(null, Ct);

    private static List<string> Names(Lib lib) => lib.Query(
        "SELECT g.name, t.name, t.display, t.file_count FROM tags t JOIN tag_groups g ON g.id = t.group_id ORDER BY 1, 2");

    private static List<string> Synonyms(Lib lib) => lib.Query("SELECT tag_id, target_id FROM tag_aliases ORDER BY 1, 2");

    private static List<string> Parents(Lib lib) => lib.Query("SELECT child_id, parent_id FROM tag_parents ORDER BY 1, 2");

    private static string S(params long[] values) => string.Join(',', values.Select(v => v.ToString(CultureInfo.InvariantCulture)));

    private static long Group(Lib lib, string name) => lib.Tags.Groups.Single(g => g.Name == name).Id;

    [Fact]
    public async Task A_group_does_not_come_back_over_a_general_tag_that_could_then_not_be_typed()
    {
        await using var lib = await Lib.NewAsync();
        Done(await lib.Tags.AddGroupAsync("re", TagPalette.Names[0], false, Ct));
        var step = Done(await lib.Tags.DeleteGroupAsync(Group(lib, "re"), false, Ct));
        await Tag(lib, "re:zero");
        var before = Dump(lib);

        Assert.Equal(new UndoResult(0, 0, Blocked: true), await Undo(step));

        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task A_group_comes_back_over_tags_the_same_undo_moves_into_it_again()
    {
        await using var lib = await Lib.NewAsync();
        Done(await lib.Tags.AddGroupAsync("re", TagPalette.Names[0], false, Ct));
        await Tag(lib, "re:zero", "re");   // shown general as "re:zero" once the group is gone
        var before = Dump(lib);
        var step = Done(await lib.Tags.DeleteGroupAsync(Group(lib, "re"), false, Ct));

        Assert.Equal(new UndoResult(0, 0), await Undo(step));

        Assert.Equal(before, Dump(lib));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tag_made_for_a_rule_goes_with_its_undo(bool synonym)
    {
        await using var lib = await Lib.NewAsync();
        var saber = await Tag(lib, "saber");
        var before = Dump(lib);
        lib.Events.Clear();

        var change = synonym
            ? await lib.Tags.AddSynonymAsync(Req("sabre"), saber, Ct)
            : await lib.Tags.AddParentAsync(saber, Req("sabre"), Ct);

        var step = Done(change);
        var made = lib.Id("sabre");
        Assert.Equal([S(synonym ? [made, saber] : [saber, made])], synonym ? Synonyms(lib) : Parents(lib));
        Assert.Contains(made, Assert.Single(lib.Events).Tags);
        Assert.Equal(new UndoResult(0, 0), await Undo(step));
        Assert.Equal(before, Dump(lib));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_tag_made_for_a_rule_stays_at_its_undo_once_a_file_or_rule_uses_it(bool file)
    {
        await using var lib = await Lib.NewAsync();
        var saber = await Tag(lib, "saber");
        var step = Done(await lib.Tags.AddParentAsync(saber, Req("fate"), Ct));
        var fate = lib.Id("fate");
        if (file) await Give(lib, lib.Files(1), "fate");
        else Done(await lib.Tags.AddParentAsync(fate, await Tag(lib, "anime"), Ct));

        await Undo(step);

        Assert.Equal(fate, lib.Id("fate"));
    }

    [Fact]
    public async Task A_refused_rule_makes_no_tag()
    {
        await using var lib = await Lib.NewAsync();
        var saber = await Tag(lib, "saber");
        await Tag(lib, "gone");
        var gone = lib.Id("gone");
        Done(await lib.Tags.DeleteAsync([gone], Ct));
        var before = Dump(lib);

        Refused(await lib.Tags.AddParentAsync(gone, Req("fate"), Ct), TagRefusalKind.Gone, gone);
        Refused(await lib.Tags.AddSynonymAsync(Req("sabre"), gone, Ct), TagRefusalKind.Gone, gone);
        Refused(await lib.Tags.AddSynonymAsync(Req("saber"), saber, Ct), TagRefusalKind.Loop, saber, saber);   // the typed tag is the one there

        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Rename_keeps_files_and_undoes()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        await Give(lib, f, "saber");
        var tag = lib.Id("saber");
        var before = Dump(lib);
        lib.Events.Clear();

        var step = Done(await lib.Tags.RenameAsync(tag, Req("artoria", "character", "Artoria"), false, Ct));

        Assert.Equal("tag_renamed", step.Kind);
        Assert.Equal(["character,artoria,Artoria,2"], Names(lib));
        Assert.Equal(tag, lib.Id("artoria"));
        Assert.Equal([tag], Assert.Single(lib.Events).Tags);
        Assert.Equal(new UndoResult(0, 0), await Undo(step));
        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Rename_can_change_the_shown_form_alone_and_refuses_bad_names()
    {
        await using var lib = await Lib.NewAsync();
        var tag = await Tag(lib, "wlop", "artist");

        var same = await lib.Tags.RenameAsync(tag, Req("wlop", "artist"), true, Ct);
        Assert.Equal(new TagChange(null, null), same);
        Done(await lib.Tags.RenameAsync(tag, Req("wlop", "artist", "WLOP"), true, Ct));
        Assert.Equal(["artist,wlop,WLOP,0"], Names(lib));

        Refused(await lib.Tags.RenameAsync(tag, Req("Not Canonical"), false, Ct), TagRefusalKind.NameInvalid);
        Refused(await lib.Tags.RenameAsync(tag, Req("x", "nosuchgroup"), false, Ct), TagRefusalKind.NameInvalid);
        Refused(await lib.Tags.RenameAsync(tag, Req("artist:x"), false, Ct), TagRefusalKind.NameInvalid);
        Refused(await lib.Tags.RenameAsync(999, Req("x"), false, Ct), TagRefusalKind.Gone, 999);
    }

    [Fact]
    public async Task Rename_to_a_taken_name_changes_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b) = (await Tag(lib, "a"), await Tag(lib, "b"));
        var before = Dump(lib);
        lib.Events.Clear();

        Refused(await lib.Tags.RenameAsync(a, Req("b"), true, Ct), TagRefusalKind.NameTaken, b);

        Assert.Equal(before, Dump(lib));
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Keep_the_old_name_as_a_synonym()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "fgo");
        var tag = lib.Id("fgo");
        var before = Dump(lib);

        var step = Done(await lib.Tags.RenameAsync(tag, Req("grand_order"), true, Ct));

        var old = lib.Id("fgo");
        Assert.NotEqual(tag, old);
        Assert.Equal([S(old, tag)], Synonyms(lib));
        Assert.Equal(tag, lib.Index.Graph.Resolve(old));
        await Undo(step);
        Assert.Equal(before, Dump(lib));
        Assert.Equal(old, lib.Index.Graph.Resolve(old));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_of_a_rename_changes_nothing_when_the_old_name_is_used(bool keepSynonym)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var tag = await Tag(lib, "old");
        var step = Done(await lib.Tags.RenameAsync(tag, Req("new"), keepSynonym, Ct));
        await Give(lib, f, "old");
        var before = Dump(lib);
        lib.Events.Clear();

        Assert.Equal(new UndoResult(0, 0, true), await Undo(step));

        Assert.Equal(before, Dump(lib));
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Undo_of_a_delete_changes_nothing_when_the_name_is_in_use()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        await Give(lib, [f[0]], "a", "b");
        var step = Done(await lib.Tags.DeleteAsync([lib.Id("a"), lib.Id("b")], Ct));
        await Give(lib, [f[1]], "b");
        var before = Dump(lib);

        Assert.Equal(new UndoResult(0, 0, true), await Undo(step));

        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Merge_moves_rows_rules_and_rejections()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(4);
        var (x, y) = (await Tag(lib, "x"), await Tag(lib, "y"));
        var (syn, up, down) = (await Tag(lib, "syn"), await Tag(lib, "up"), await Tag(lib, "down"));
        await Give(lib, [f[0], f[1], f[2]], "x");
        await Give(lib, [f[1]], "y");
        lib.Execute($"UPDATE file_tags SET origin_id = 2, added_at = 77 WHERE tag_id = {x} AND file_id = {f[2]}");
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {f[2]}");
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[3]}, {x}, 5), ({f[0]}, {x}, 6), ({f[0]}, {y}, 8)");
        Done(await lib.Tags.AddSynonymAsync(syn, x, Ct));
        Done(await lib.Tags.AddSynonymAsync(x, y, Ct));   // from the tag to itself after the merge
        Done(await lib.Tags.AddParentAsync(x, up, Ct));
        Done(await lib.Tags.AddParentAsync(y, up, Ct));   // a duplicate after the merge
        Done(await lib.Tags.AddParentAsync(down, x, Ct));
        var before = Dump(lib);
        lib.Events.Clear();

        var step = Done(await lib.Tags.MergeAsync(x, y, false, Ct));

        Assert.Equal("tag_merged", step.Kind);
        Assert.Empty(lib.Query($"SELECT id FROM tags WHERE id = {x}"));
        Assert.Equal(["2"], lib.Query($"SELECT file_count FROM tags WHERE id = {y}"));
        Assert.Equal(
            [S(y, f[0], 1, 1000), S(y, f[1], 1, 1000), S(y, f[2], 2, 77)], lib.Rows());
        Assert.Equal([S(f[0], y, 8), S(f[3], y, 5)], lib.Rejections());
        Assert.Equal([S(syn, y)], Synonyms(lib));
        Assert.Equal([S(y, up), S(down, y)], Parents(lib));
        Assert.Equal(y, lib.Index.Graph.Resolve(syn));
        Assert.Equal(3, (await lib.Indexed(y)).Length);
        Assert.Empty(await lib.Indexed(x));
        Assert.Contains(y, Assert.Single(lib.Events).Tags);
        TagSeed.AssertCounts(lib.Db);

        await Undo(step);
        Assert.Equal(before, Dump(lib));
        Assert.Equal(y, lib.Index.Graph.Resolve(syn));
        Assert.Equal(3, (await lib.Indexed(x)).Length);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Merge_can_keep_the_tag_as_a_synonym()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, y, up) = (await Tag(lib, "x"), await Tag(lib, "y"), await Tag(lib, "up"));
        await Give(lib, f, "x");
        Done(await lib.Tags.AddSynonymAsync(x, up, Ct));   // x's own target moves to y
        var before = Dump(lib);

        var step = Done(await lib.Tags.MergeAsync(x, y, true, Ct));

        Assert.Equal([S(x, y), S(y, up)], Synonyms(lib));
        Assert.Equal(["0"], lib.Query($"SELECT file_count FROM tags WHERE id = {x}"));
        TagSeed.AssertCounts(lib.Db);
        await Undo(step);
        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Merge_that_makes_a_loop_changes_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var (x, mid, y) = (await Tag(lib, "x"), await Tag(lib, "mid"), await Tag(lib, "y"));
        await Give(lib, f, "x");
        Done(await lib.Tags.AddParentAsync(x, mid, Ct));
        Done(await lib.Tags.AddParentAsync(mid, y, Ct));
        var before = Dump(lib);
        lib.Events.Clear();

        Refused(await lib.Tags.MergeAsync(x, y, false, Ct), TagRefusalKind.Loop, y, mid, y);
        Refused(await lib.Tags.MergeAsync(x, x, false, Ct), TagRefusalKind.Loop, x, x);
        Refused(await lib.Tags.MergeAsync(x, 999, false, Ct), TagRefusalKind.Gone, 999);

        Assert.Equal(before, Dump(lib));
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Merge_and_delete_undo_exactly()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        var (a, b, c, d) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "c"), await Tag(lib, "d"));
        await Give(lib, f, "a", "b");
        await Give(lib, [f[0]], "c");
        lib.Execute($"UPDATE tags SET match_count = 12 WHERE id = {a}");
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[1]}, {c}, 5)");
        Done(await lib.Tags.AddParentAsync(a, c, Ct));
        Done(await lib.Tags.AddSynonymAsync(d, a, Ct));
        var before = Dump(lib);

        var merged = Done(await lib.Tags.MergeAsync(a, b, false, Ct));
        var between = Dump(lib);
        var deleted = Done(await lib.Tags.DeleteAsync([b, c, c], Ct));

        Assert.Equal("tag_deleted", deleted.Kind);
        Assert.Equal(["d"], lib.Query("SELECT name FROM tags"));
        Assert.Empty(lib.Rows());
        Assert.Empty(Parents(lib));
        Assert.Empty(Synonyms(lib));
        TagSeed.AssertCounts(lib.Db);
        Assert.Equal(new UndoResult(3, 0), await Undo(deleted));
        Assert.Equal(between, Dump(lib));
        Assert.Equal(new UndoResult(3, 0), await Undo(merged));
        Assert.Equal(before, Dump(lib));
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Delete_of_a_tag_that_is_gone_deletes_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var a = await Tag(lib, "a");

        Refused(await lib.Tags.DeleteAsync([a, 999], Ct), TagRefusalKind.Gone, 999);

        Assert.Equal(["a"], lib.Query("SELECT name FROM tags"));
        Assert.Equal(new TagChange(null, null), await lib.Tags.DeleteAsync([], Ct));
    }

    [Fact]
    public async Task Merge_and_delete_of_a_large_tag_are_all_or_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(12_000);
        await Give(lib, f, "x");
        var (x, y) = (lib.Id("x"), await Tag(lib, "y"));
        var before = Dump(lib);
        // The last thing either does is delete the tag.
        lib.Execute($"CREATE TRIGGER boom BEFORE DELETE ON tags WHEN old.id = {x} BEGIN SELECT RAISE(ABORT, 'boom'); END");

        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => lib.Tags.MergeAsync(x, y, false, Ct));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() => lib.Tags.DeleteAsync([x], Ct));

        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Estimate_counts_the_rows_of_the_step()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(3);
        await Give(lib, f, "a", "b");
        var (a, b) = (lib.Id("a"), lib.Id("b"));

        Assert.Equal(6 * 32, await lib.Tags.EstimateAsync([a, b], ct: Ct));
        Assert.Equal(3 * 64, await lib.Tags.EstimateAsync([a], merge: true, ct: Ct));
    }

    [Fact]
    public async Task Synonym_and_parent_loops_are_refused()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b, c) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "c"));
        Done(await lib.Tags.AddParentAsync(a, b, Ct));
        Done(await lib.Tags.AddSynonymAsync(b, c, Ct));
        var before = Dump(lib);

        Refused(await lib.Tags.AddParentAsync(c, a, Ct), TagRefusalKind.Loop, c, a, c);
        Refused(await lib.Tags.AddSynonymAsync(c, b, Ct), TagRefusalKind.Loop, c, b, c);
        Refused(await lib.Tags.AddSynonymAsync(a, a, Ct), TagRefusalKind.Loop, a, a);
        Refused(await lib.Tags.AddParentAsync(a, a, Ct), TagRefusalKind.Loop, a, a);
        Refused(await lib.Tags.AddParentAsync(a, 999, Ct), TagRefusalKind.Gone, 999);
        Refused(await lib.Tags.AddSynonymAsync(999, a, Ct), TagRefusalKind.Gone, 999);
        Assert.Equal(new TagChange(null, null), await lib.Tags.AddParentAsync(a, b, Ct));

        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Second_synonym_target_is_refused()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b, c) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "c"));
        Done(await lib.Tags.AddSynonymAsync(a, b, Ct));

        Refused(await lib.Tags.AddSynonymAsync(a, c, Ct), TagRefusalKind.HasSynonymAlready, b);
        Assert.Equal(new TagChange(null, null), await lib.Tags.AddSynonymAsync(a, b, Ct));

        Assert.Equal([S(a, b)], Synonyms(lib));
    }

    [Fact]
    public async Task Removing_a_rule_leaves_no_trace()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "saber");
        var (saber, fate, fgo) = (lib.Id("saber"), await Tag(lib, "fate"), await Tag(lib, "fgo"));
        var rows = lib.Rows();
        long[] Shown() => [.. lib.Index.Graph.Shown([saber]).Select(t => t.Tag)];
        var parent = Done(await lib.Tags.AddParentAsync(saber, fate, Ct));
        var synonym = Done(await lib.Tags.AddSynonymAsync(fgo, fate, Ct));
        Assert.Equal(("rule_added", "rule_added"), (parent.Kind, synonym.Kind));
        Assert.Equal([saber, fate], Shown());
        var before = Dump(lib);

        var noParent = Done(await lib.Tags.RemoveParentAsync(saber, fate, Ct));
        var noSynonym = Done(await lib.Tags.RemoveSynonymAsync(fgo, Ct));

        Assert.Equal("rule_removed", noParent.Kind);
        Assert.Equal([saber], Shown());
        Assert.Equal(rows, lib.Rows());
        Assert.Empty(Parents(lib));
        Assert.Empty(Synonyms(lib));
        Assert.Equal(new TagChange(null, null), await lib.Tags.RemoveParentAsync(saber, fate, Ct));
        Assert.Equal(new TagChange(null, null), await lib.Tags.RemoveSynonymAsync(fgo, Ct));
        await Undo(noSynonym);
        await Undo(noParent);
        Assert.Equal(before, Dump(lib));
        Assert.Equal([saber, fate], Shown());
        await Undo(synonym);
        await Undo(parent);
        Assert.Equal([saber], Shown());
        Assert.Empty(Parents(lib));
    }

    [Fact]
    public async Task A_library_with_a_loop_opens_and_removing_the_rule_turns_rules_on()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var (a, b, c, d) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "c"), await Tag(lib, "d"));
        await Give(lib, f, "a");
        TagSeed.Parent(lib.Db, a, b);
        TagSeed.Parent(lib.Db, b, a);

        await lib.OpenTagsAsync();

        Assert.True(lib.Tags.RulesBroken);
        Assert.Empty(lib.Index.Graph.Ancestors(a));
        // Edits still work, and a new rule is still checked.
        Done(await lib.Tags.RenameAsync(c, Req("c2"), true, Ct));
        Done(await lib.Tags.AddParentAsync(c, d, Ct));
        Refused(await lib.Tags.AddParentAsync(d, c, Ct), TagRefusalKind.Loop, d, c, d);
        var deleted = Done(await lib.Tags.DeleteAsync([c], Ct));
        await Undo(deleted);
        var merged = Done(await lib.Tags.MergeAsync(d, c, false, Ct));
        await Undo(merged);
        Assert.True(lib.Tags.RulesBroken);

        var removed = Done(await lib.Tags.RemoveParentAsync(b, a, Ct));

        Assert.False(lib.Tags.RulesBroken);
        Assert.Equal([b], lib.Index.Graph.Ancestors(a));
        Assert.Equal(new UndoResult(0, 1), await Undo(removed));   // the loop is not put back
        Assert.False(lib.Tags.RulesBroken);
    }

    [Fact]
    public async Task Group_with_lookalikes_asks_first()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "re:zero", "re_start");
        var zero = lib.Id("re:zero");
        lib.Execute($"UPDATE tags SET display = 'Re:Zero' WHERE id = {zero}");
        var before = Dump(lib);
        lib.Events.Clear();

        Refused(await lib.Tags.AddGroupAsync("Re", "teal", false, Ct), TagRefusalKind.GroupHasLookalikes, zero);
        Assert.Equal(before, Dump(lib));

        var step = Done(await lib.Tags.AddGroupAsync("Re", "teal", true, Ct));

        Assert.Equal("group_changed", step.Kind);
        Assert.Equal([",re_start,re_start,1", "re,zero,Zero,1"], Names(lib));
        Assert.Equal(new TagGroup(Group(lib, "re"), "re", "Re", "teal", 5, false), lib.Tags.Groups[^1]);
        Assert.True(Assert.Single(lib.Events).Groups);
        await Undo(step);
        Assert.Equal(before, Dump(lib));
        Assert.Equal(5, lib.Tags.Groups.Count);
    }

    [Fact]
    public async Task Group_lookalikes_that_cannot_move_add_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b) = (await Tag(lib, "re:x"), await Tag(lib, "re:_x"));
        var before = Dump(lib);

        Refused(await lib.Tags.AddGroupAsync("re", "teal", true, Ct), TagRefusalKind.NameTaken, a, b);
        lib.Execute($"UPDATE tags SET name = 're:' WHERE id = {b}");
        Refused(await lib.Tags.AddGroupAsync("re", "teal", true, Ct), TagRefusalKind.NameInvalid, b);

        Assert.Equal(5, lib.Tags.Groups.Count);
        Assert.Equal(before.Count, Dump(lib).Count);
    }

    [Fact]
    public async Task A_group_is_added_only_when_no_more_tags_would_move_than_agreed()
    {
        await using var lib = await Lib.NewAsync();
        var a = await Tag(lib, "re:a");
        var b = await Tag(lib, "re:b");
        var before = Dump(lib);

        Refused(await lib.Tags.AddGroupAsync("re", "teal", [a], Ct), TagRefusalKind.GroupHasLookalikes, a, b);
        Assert.Equal(before, Dump(lib));

        // Fewer than agreed is no reason to stop.
        Done(await lib.Tags.AddGroupAsync("re", "teal", [a, b, 999], Ct));
        Assert.Equal(["re,a,a,0", "re,b,b,0"], Names(lib));
    }

    [Fact]
    public async Task A_group_is_deleted_only_when_no_more_tags_would_merge_than_agreed()
    {
        await using var lib = await Lib.NewAsync();
        Done(await lib.Tags.AddGroupAsync("cast", "pink", false, Ct));
        var group = Group(lib, "cast");
        var (ann, bob) = (await Tag(lib, "ann", "cast"), await Tag(lib, "bob", "cast"));
        await Tag(lib, "ann");
        await Tag(lib, "bob");
        var before = Dump(lib);

        Refused(await lib.Tags.DeleteGroupAsync(group, [ann], Ct), TagRefusalKind.NameTaken, ann, bob);
        Assert.Equal(before, Dump(lib));

        Done(await lib.Tags.DeleteGroupAsync(group, [ann, bob, 999], Ct));
        Assert.Equal([",ann,ann,0", ",bob,bob,0"], Names(lib));
    }

    [Fact]
    public async Task A_synonym_rule_is_removed_only_while_it_points_where_expected()
    {
        await using var lib = await Lib.NewAsync();
        var (a, b, c) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "c"));
        Done(await lib.Tags.AddSynonymAsync(a, c, Ct));
        var before = Dump(lib);

        Assert.Equal(new TagChange(null, null), await lib.Tags.RemoveSynonymAsync(a, b, Ct));
        Assert.Equal(before, Dump(lib));

        Done(await lib.Tags.RemoveSynonymAsync(a, c, Ct));
        Assert.Empty(Synonyms(lib));
    }

    [Fact]
    public async Task Deleting_a_group_merges_only_when_told()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        Done(await lib.Tags.AddGroupAsync("cast", "pink", false, Ct));
        var group = Group(lib, "cast");
        var (ann, bob, cy) = (await Tag(lib, "ann", "cast"), await Tag(lib, "bob", "cast"), await Tag(lib, "cy", "cast"));
        var (generalAnn, generalBob) = (await Tag(lib, "ann"), await Tag(lib, "bob"));
        await lib.Tags.AddAsync([f[0]], [Req("ann", "cast"), Req("bob", "cast"), Req("cy", "cast")], null, Ct);
        await lib.Tags.AddAsync([f[1]], [Req("ann")], null, Ct);
        // A rule between the two tags that merge must come back as it was, not by way of the states between.
        Done(await lib.Tags.AddParentAsync(ann, bob, Ct));
        var before = Dump(lib);

        Refused(await lib.Tags.DeleteGroupAsync(group, false, Ct), TagRefusalKind.NameTaken, ann, bob);
        Assert.Equal(before, Dump(lib));

        var step = Done(await lib.Tags.DeleteGroupAsync(group, true, Ct));

        Assert.Equal([",ann,ann,2", ",bob,bob,1", ",cy,cy,1"], Names(lib));
        Assert.Equal([S(generalAnn, generalBob)], Parents(lib));
        Assert.Equal(cy, lib.Id("cy"));
        Assert.DoesNotContain(lib.Tags.Groups, g => g.Name == "cast");
        TagSeed.AssertCounts(lib.Db);
        await Undo(step);
        Assert.Equal(before, Dump(lib));
        Assert.Contains(lib.Tags.Groups, g => g.Name == "cast" && g.Id == group);
        TagSeed.AssertCounts(lib.Db);
    }

    [Fact]
    public async Task Reserved_and_built_in_groups()
    {
        await using var lib = await Lib.NewAsync();
        var before = Dump(lib);

        Refused(await lib.Tags.AddGroupAsync("  ", "teal", false, Ct), TagRefusalKind.NameInvalid);
        Refused(await lib.Tags.AddGroupAsync("rating", "teal", false, Ct), TagRefusalKind.GroupReserved);
        Refused(await lib.Tags.AddGroupAsync("General", "teal", false, Ct), TagRefusalKind.GroupReserved);
        Refused(await lib.Tags.AddGroupAsync("a:b", "teal", false, Ct), TagRefusalKind.GroupReserved);
        Refused(await lib.Tags.AddGroupAsync("Artist", "teal", false, Ct), TagRefusalKind.GroupTaken);
        foreach (var group in lib.Tags.Groups)
            Refused(await lib.Tags.DeleteGroupAsync(group.Id, true, Ct), TagRefusalKind.GroupBuiltIn);
        Refused(await lib.Tags.DeleteGroupAsync(99, true, Ct), TagRefusalKind.Gone);
        Refused(await lib.Tags.ChangeGroupAsync(99, "x", "red", Ct), TagRefusalKind.Gone);
        Refused(await lib.Tags.ChangeGroupAsync(2, " ", "red", Ct), TagRefusalKind.NameInvalid);
        await Assert.ThrowsAsync<ArgumentException>(() => lib.Tags.ChangeGroupAsync(2, "x", "#ff0000", Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => lib.Tags.AddGroupAsync("x", "beige", false, Ct));
        Assert.Equal(before, Dump(lib));

        var step = Done(await lib.Tags.ChangeGroupAsync(2, "Artists", "grey", Ct));
        Assert.Equal(new TagGroup(2, "artist", "Artists", "grey", 1, true), lib.Tags.Groups[1]);
        Assert.Equal(new TagChange(null, null), await lib.Tags.ChangeGroupAsync(2, "Artists", "grey", Ct));
        await Undo(step);
        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Random_structure_edits_undo_to_the_start()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(12);
        var random = new Random(20261222);
        string[] names = ["a", "b", "c", "d", "e", "f", "g", "h", "cast:a", "cast:b", "crew:c"];
        string[] groups = ["cast", "crew"];
        for (var i = 0; i < 8; i++) await Give(lib, [f[i], f[(i + 3) % 12], f[(i * 5) % 12]], names[i]);
        for (var i = 8; i < names.Length; i++) await Give(lib, [f[i]], names[i]);
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[11]}, {lib.Id("a")}, 3), ({f[11]}, {lib.Id("b")}, 4)");
        var start = Dump(lib);
        var steps = new List<IUndoStep>();
        var kinds = new HashSet<string>();
        var refusals = new HashSet<TagRefusalKind>();

        for (var n = 0; n < 300; n++)
        {
            var ids = lib.Query("SELECT id FROM tags ORDER BY id").Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToList();
            long Any() => ids.Count == 0 ? 999 : ids[random.Next(ids.Count)];
            var added = lib.Tags.Groups.Where(g => !g.BuiltIn).ToList();
            var live = lib.Tags.Groups.Select(g => g.Name).ToList();
            var op = random.Next(12);
            if (ids.Count < 4) op = 11;
            var synonyms = Synonyms(lib);
            var parents = Parents(lib);
            var change = op switch
            {
                0 => await lib.Tags.RenameAsync(Any(), Req(names[random.Next(8)], live[random.Next(live.Count)]), random.Next(2) == 0, Ct),
                1 => await lib.Tags.MergeAsync(Any(), Any(), random.Next(3) == 0, Ct),
                2 => await lib.Tags.DeleteAsync(random.Next(8) == 0 ? [Any(), Any()] : [], Ct),
                3 => await lib.Tags.AddSynonymAsync(Any(), Any(), Ct),
                4 => await lib.Tags.AddParentAsync(Any(), Any(), Ct),
                5 => synonyms.Count == 0 ? null : await lib.Tags.RemoveSynonymAsync(First(synonyms), Ct),
                6 => parents.Count == 0 ? null : await lib.Tags.RemoveParentAsync(First(parents), Second(parents[0]), Ct),
                7 => await lib.Tags.AddGroupAsync(groups[random.Next(groups.Length)], "pink", random.Next(4) != 0, Ct),
                8 => added.Count == 0 ? null : await lib.Tags.ChangeGroupAsync(added[0].Id, "G" + random.Next(3), "teal", Ct),
                9 => added.Count == 0 ? null : await lib.Tags.DeleteGroupAsync(added[random.Next(added.Count)].Id, random.Next(3) != 0, Ct),
                10 => await lib.Tags.RenameAsync(Any(), Req("re" + random.Next(20)), random.Next(2) == 0, Ct),
                _ => null,
            };
            if (op == 11) await lib.Tags.EnsureTagAsync(Req("n" + n), Ct);
            if (change?.Refusal is { } refusal) refusals.Add(refusal.Kind);
            if (change?.Undo is { } step)
            {
                // Tags made by EnsureTagAsync are no part of any step and stay.
                steps.Add(step);
                kinds.Add(step.Kind);
            }

            TagSeed.AssertCounts(lib.Db);
            Assert.False(lib.Tags.RulesBroken);
        }

        Assert.Equal(["group_changed", "rule_added", "rule_removed", "tag_deleted", "tag_merged", "tag_renamed"], kinds.Order(StringComparer.Ordinal));
        Assert.Contains(TagRefusalKind.Loop, refusals);
        for (var i = steps.Count - 1; i >= 0; i--)
        {
            var result = await Undo(steps[i]);
            Assert.Equal((0, false), (result.Gone, result.NameTaken));
        }

        var end = Dump(lib);
        var made = end.Except(start).ToList();
        Assert.All(made, line => Assert.Matches("^tag,[0-9]+,,n[0-9]+,", line));
        Assert.Equal(start, end.Except(made));

        long First(List<string> rules) => long.Parse(rules[0].Split(',')[0], CultureInfo.InvariantCulture);
        static long Second(string rule) => long.Parse(rule.Split(',')[1], CultureInfo.InvariantCulture);
    }

    private static async Task AssertBlocked(Lib lib, IUndoStep step)
    {
        var before = Dump(lib);
        lib.Events.Clear();
        Assert.Equal(new UndoResult(0, 0, Blocked: true), await Undo(step));
        Assert.Equal(before, Dump(lib));
        Assert.Empty(lib.Events);
    }

    // The older step is refused until the newer one is undone; then both restore everything.
    private static async Task AssertUndoInOrder(Lib lib, List<string> start, IUndoStep older, IUndoStep newer)
    {
        await AssertBlocked(lib, older);
        var result = await Undo(newer);
        Assert.Equal((0, false, false), (result.Gone, result.NameTaken, result.Blocked));
        result = await Undo(older);
        Assert.Equal((0, false, false), (result.Gone, result.NameTaken, result.Blocked));
        Assert.Equal(start, Dump(lib));
        TagSeed.AssertCounts(lib.Db);
    }

    private static async Task<long> AddCast(Lib lib)
    {
        Done(await lib.Tags.AddGroupAsync("cast", "pink", false, Ct));
        return Group(lib, "cast");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_of_a_merge_waits_for_the_delete_of_the_kept_tag(bool rejectionsOnly)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, y) = (await Tag(lib, "x"), await Tag(lib, "y"));
        if (rejectionsOnly) lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[0]}, {x}, 5)");
        else await Give(lib, f, "x");
        var start = Dump(lib);
        var merged = Done(await lib.Tags.MergeAsync(x, y, true, Ct));
        var deleted = Done(await lib.Tags.DeleteAsync([x], Ct));

        await AssertUndoInOrder(lib, start, merged, deleted);
    }

    [Fact]
    public async Task Undo_of_a_merge_waits_for_a_second_merge_that_deleted_the_tag()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, y, z) = (await Tag(lib, "x"), await Tag(lib, "y"), await Tag(lib, "z"));
        await Give(lib, f, "x");
        var start = Dump(lib);
        var first = Done(await lib.Tags.MergeAsync(x, y, true, Ct));
        var second = Done(await lib.Tags.MergeAsync(x, z, false, Ct));

        await AssertUndoInOrder(lib, start, first, second);
    }

    [Fact]
    public async Task Undo_of_a_merge_waits_for_the_delete_of_its_group()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var group = await AddCast(lib);
        var (x, y) = (await Tag(lib, "x", "cast"), await Tag(lib, "y"));
        await lib.Tags.AddAsync(f, [Req("x", "cast")], null, Ct);
        var start = Dump(lib);
        var merged = Done(await lib.Tags.MergeAsync(x, y, false, Ct));
        var deleted = Done(await lib.Tags.DeleteGroupAsync(group, false, Ct));

        await AssertUndoInOrder(lib, start, merged, deleted);
    }

    [Fact]
    public async Task Undo_of_a_delete_waits_for_the_delete_of_its_group()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var group = await AddCast(lib);
        var x = await Tag(lib, "x", "cast");
        await lib.Tags.AddAsync(f, [Req("x", "cast")], null, Ct);
        var start = Dump(lib);
        var deletedTag = Done(await lib.Tags.DeleteAsync([x], Ct));
        var deletedGroup = Done(await lib.Tags.DeleteGroupAsync(group, false, Ct));

        await AssertUndoInOrder(lib, start, deletedTag, deletedGroup);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Undo_of_a_rename_waits_for_the_delete_of_its_old_group(bool keepSynonym)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var group = await AddCast(lib);
        var x = await Tag(lib, "a", "cast");
        await lib.Tags.AddAsync(f, [Req("a", "cast")], null, Ct);
        var start = Dump(lib);
        var renamed = Done(await lib.Tags.RenameAsync(x, Req("b"), keepSynonym, Ct));
        var deleted = Done(await lib.Tags.DeleteGroupAsync(group, false, Ct));

        await AssertUndoInOrder(lib, start, renamed, deleted);
    }

    [Fact]
    public async Task Undo_of_a_rename_waits_for_the_delete_of_the_tag()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "a");
        var x = lib.Id("a");
        var start = Dump(lib);
        var renamed = Done(await lib.Tags.RenameAsync(x, Req("b"), false, Ct));
        var deleted = Done(await lib.Tags.DeleteAsync([x], Ct));

        await AssertUndoInOrder(lib, start, renamed, deleted);
    }

    [Fact]
    public async Task Undo_of_a_group_change_waits_for_the_delete_of_the_group()
    {
        await using var lib = await Lib.NewAsync();
        var group = await AddCast(lib);
        var start = Dump(lib);
        var changed = Done(await lib.Tags.ChangeGroupAsync(group, "Actors", "teal", Ct));
        var deleted = Done(await lib.Tags.DeleteGroupAsync(group, false, Ct));

        await AssertUndoInOrder(lib, start, changed, deleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Merge_in_a_library_with_a_synonym_loop(bool intoSecond)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        var (a, b, w, x) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "w"), await Tag(lib, "x"));
        await Give(lib, f, "x");
        TagSeed.Synonym(lib.Db, a, b);
        TagSeed.Synonym(lib.Db, b, a);
        TagSeed.Synonym(lib.Db, x, w);
        await lib.OpenTagsAsync();
        var before = Dump(lib);
        var into = intoSecond ? b : a;

        var step = Done(await lib.Tags.MergeAsync(x, into, false, Ct));

        Assert.Equal([S(a, b), S(b, a)], Synonyms(lib));   // the target keeps its own rule
        Assert.Equal([S(into, f[0], 1, 1000)], lib.Rows());
        await Undo(step);
        Assert.Equal(before, Dump(lib));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Merge_in_a_library_with_a_parent_loop(bool intoSecond)
    {
        await using var lib = await Lib.NewAsync();
        var (a, b, x) = (await Tag(lib, "a"), await Tag(lib, "b"), await Tag(lib, "x"));
        var (into, other) = intoSecond ? (b, a) : (a, b);
        TagSeed.Parent(lib.Db, a, b);
        TagSeed.Parent(lib.Db, b, a);
        TagSeed.Parent(lib.Db, x, other);   // after the merge: a rule that is stored already
        await lib.OpenTagsAsync();
        var before = Dump(lib);

        var step = Done(await lib.Tags.MergeAsync(x, into, false, Ct));

        Assert.Equal([S(a, b), S(b, a)], Parents(lib));
        await Undo(step);
        Assert.Equal(before, Dump(lib));
    }

    [Fact]
    public async Task Deleting_a_group_refuses_names_that_could_not_be_typed()
    {
        await using var lib = await Lib.NewAsync();
        var group = await AddCast(lib);
        var bad = await Tag(lib, "artist:x", "cast");
        await Tag(lib, "cast:y", "cast");   // fine: "cast" is no prefix once the group is gone
        var before = Dump(lib);

        Refused(await lib.Tags.DeleteGroupAsync(group, false, Ct), TagRefusalKind.NameInvalid, bad);
        Refused(await lib.Tags.DeleteGroupAsync(group, true, Ct), TagRefusalKind.NameInvalid, bad);
        Assert.Equal(before, Dump(lib));

        Done(await lib.Tags.DeleteAsync([bad], Ct));
        Done(await lib.Tags.DeleteGroupAsync(group, false, Ct));
        Assert.Equal([",cast:y,cast:y,0"], Names(lib));
    }

    [Fact]
    public async Task Merge_moves_no_rejection_to_a_file_that_has_the_target()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, y) = (await Tag(lib, "x"), await Tag(lib, "y"));
        await Give(lib, [f[0]], "y");
        lib.Execute($"INSERT INTO tag_rejections(file_id, tag_id, rejected_at) VALUES ({f[0]}, {x}, 5), ({f[1]}, {x}, 6)");
        var before = Dump(lib);

        var step = Done(await lib.Tags.MergeAsync(x, y, false, Ct));

        Assert.Equal([S(f[1], y, 6)], lib.Rejections());
        await Undo(step);
        Assert.Equal(before, Dump(lib));
    }

    [Theory]
    [InlineData("merge")]
    [InlineData("delete")]
    [InlineData("merge, keeping a synonym at the rename")]
    public async Task Undo_waits_for_a_rename_that_reuses_the_name(string form)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "x");
        var (x, y) = (lib.Id("x"), await Tag(lib, "y"));
        var start = Dump(lib);
        var older = Done(form == "delete" ? await lib.Tags.DeleteAsync([x], Ct) : await lib.Tags.MergeAsync(x, y, false, Ct));
        var renamed = Done(await lib.Tags.RenameAsync(y, Req("x"), form.EndsWith("rename", StringComparison.Ordinal), Ct));

        await AssertUndoInOrder(lib, start, older, renamed);
    }

    [Fact]
    public async Task Undo_of_a_merge_waits_for_the_merge_back()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "x");
        var (x, y) = (lib.Id("x"), await Tag(lib, "y"));
        var start = Dump(lib);
        var there = Done(await lib.Tags.MergeAsync(x, y, true, Ct));
        var back = Done(await lib.Tags.MergeAsync(y, x, false, Ct));

        await AssertUndoInOrder(lib, start, there, back);
    }

    [Fact]
    public async Task Undo_of_a_merge_waits_for_a_second_merge_into_the_same_tag()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(1);
        await Give(lib, f, "x", "z");
        var (x, y, z) = (lib.Id("x"), await Tag(lib, "y"), lib.Id("z"));
        var start = Dump(lib);
        var first = Done(await lib.Tags.MergeAsync(x, y, false, Ct));
        var second = Done(await lib.Tags.MergeAsync(z, y, false, Ct));

        await AssertUndoInOrder(lib, start, first, second);
    }

    [Theory]
    [InlineData("synonym")]
    [InlineData("parent")]
    [InlineData("group")]
    public async Task A_newer_rule_or_group_blocks_an_older_change_until_it_is_undone(string newer)
    {
        await using var lib = await Lib.NewAsync();
        var (x, y, z) = (await Tag(lib, "x"), await Tag(lib, "y"), await Tag(lib, "z"));
        var start = Dump(lib);
        var renamed = Done(await lib.Tags.RenameAsync(x, Req("w"), false, Ct));
        var added = Done(newer switch
        {
            "synonym" => await lib.Tags.AddSynonymAsync(y, z, Ct),
            "parent" => await lib.Tags.AddParentAsync(y, z, Ct),
            _ => await lib.Tags.AddGroupAsync("cast", "pink", false, Ct),
        });

        await AssertUndoInOrder(lib, start, renamed, added);
    }

    [Fact]
    public async Task A_rule_or_group_that_a_newer_change_builds_on_waits_for_it()
    {
        await using var lib = await Lib.NewAsync();
        var (x, y, z) = (await Tag(lib, "x"), await Tag(lib, "y"), await Tag(lib, "z"));
        var start = Dump(lib);
        var rule = Done(await lib.Tags.AddParentAsync(x, z, Ct));
        var merged = Done(await lib.Tags.MergeAsync(x, y, false, Ct));   // moves the rule to y
        await AssertUndoInOrder(lib, start, rule, merged);

        var added = Done(await lib.Tags.AddGroupAsync("cast", "pink", false, Ct));
        var deletedGroup = Done(await lib.Tags.DeleteGroupAsync(Group(lib, "cast"), false, Ct));
        await AssertUndoInOrder(lib, start, added, deletedGroup);

        added = Done(await lib.Tags.AddGroupAsync("cast", "pink", false, Ct));
        var member = await Tag(lib, "member", "cast");
        var deletedTag = Done(await lib.Tags.DeleteAsync([member], Ct));
        await AssertBlocked(lib, added);   // the deleted tag needs the group to come back to
        await Undo(deletedTag);
    }

    [Fact]
    public async Task Rules_are_undone_at_any_time_and_file_edits_block_nothing()
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.Files(2);
        var (x, y, z) = (await Tag(lib, "x"), await Tag(lib, "y"), await Tag(lib, "z"));
        await Give(lib, f, "x");
        var rule = Done(await lib.Tags.AddParentAsync(y, z, Ct));
        var merged = Done(await lib.Tags.MergeAsync(x, y, false, Ct));
        await Give(lib, f, "other");

        Assert.Equal(new UndoResult(0, 0), await Undo(rule));   // older than the merge, and it only added a rule
        Assert.Empty(Parents(lib));
        Assert.Equal(new UndoResult(2, 0), await Undo(merged));   // the newer file edit is no structure change
        Assert.Equal(2, lib.Query($"SELECT file_id FROM file_tags WHERE tag_id = {x}").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Random_structure_edits_undone_in_random_order_lose_no_tags(bool withFileEdits)
    {
        var blocked = 0;
        var mergesUndone = 0;
        for (var seed = 1; seed <= 8; seed++)
        {
            await using var lib = await Lib.NewAsync();
            var f = lib.Files(8);
            var random = new Random(seed);
            string[] names = ["a", "b", "c", "d", "e", "f"];
            for (var i = 0; i < names.Length; i++) await Give(lib, [f[i], f[(i + 3) % 8]], names[i]);
            var start = Dump(lib);
            var steps = new List<IUndoStep>();

            for (var n = 0; n < (withFileEdits ? 60 : 20); n++)
            {
                lib.Clock.NowMs++;
                var ids = lib.Query("SELECT id FROM tags ORDER BY id").Select(s => long.Parse(s, CultureInfo.InvariantCulture)).ToList();
                long Any() => ids.Count == 0 ? 999 : ids[random.Next(ids.Count)];
                var added = lib.Tags.Groups.Where(g => !g.BuiltIn).ToList();
                var live = lib.Tags.Groups.Select(g => g.Name).ToList();
                var change = random.Next(9) switch
                {
                    0 => await lib.Tags.RenameAsync(Any(), Req("r" + random.Next(12), live[random.Next(live.Count)]), random.Next(2) == 0, Ct),
                    1 or 2 => await lib.Tags.MergeAsync(Any(), Any(), random.Next(2) == 0, Ct),
                    3 => await lib.Tags.DeleteAsync([Any()], Ct),
                    4 => await lib.Tags.AddSynonymAsync(Any(), Any(), Ct),
                    5 => await lib.Tags.AddParentAsync(Any(), Any(), Ct),
                    6 => await lib.Tags.AddGroupAsync("cast", "pink", true, Ct),
                    7 => added.Count == 0 ? null : await lib.Tags.DeleteGroupAsync(added[0].Id, true, Ct),
                    _ => added.Count == 0 ? null : await lib.Tags.ChangeGroupAsync(added[0].Id, "G" + random.Next(3), "teal", Ct),
                };
                if (change?.Undo is { } step) steps.Add(step);
                if (withFileEdits && (ids.Count < 5 || random.Next(6) == 0))
                    await lib.Tags.AddAsync([f[random.Next(8)]], [Req("n" + random.Next(6), lib.Tags.Groups.Any(g => g.Name == "cast") && random.Next(2) == 0 ? "cast" : "")], null, Ct);
            }

            // Again and again: undoing one step can unblock another.
            for (var progress = true; progress;)
            {
                progress = false;
                foreach (var step in steps.OrderBy(_ => random.Next()).ToList())
                {
                    var before = Dump(lib);
                    lib.Events.Clear();
                    var tagged = lib.Query("SELECT id FROM files WHERE tag_count > 0 ORDER BY id");

                    var result = await Undo(step);

                    TagSeed.AssertCounts(lib.Db);
                    Assert.Empty(tagged.Except(lib.Query("SELECT id FROM files WHERE tag_count > 0")));
                    if (result.Blocked || result.NameTaken)
                    {
                        if (result.Blocked) blocked++;
                        Assert.Equal(before, Dump(lib));
                        Assert.Empty(lib.Events);
                        continue;
                    }

                    if (step.Kind == "tag_merged") mergesUndone++;
                    steps.Remove(step);
                    progress = true;
                }
            }

            if (withFileEdits) continue;
            Assert.Empty(steps);
            Assert.Equal(start, Dump(lib));
        }

        Assert.True(blocked > 0 && mergesUndone > 0, $"{blocked} blocked, {mergesUndone} merges undone");
    }

    // Tags are ordered by sort_key: every way a name gets written has to write it.
    private static void AssertSortKeys(Lib lib, params string[] names)
    {
        var rows = lib.Query("SELECT name, sort_key FROM tags ORDER BY name");
        Assert.Equal(names.Order(StringComparer.Ordinal).Select(n => $"{n},{TagName.SortKey(n)}"), rows);
    }

    [Fact]
    public async Task The_sort_key_follows_the_name_through_every_change_and_undo()
    {
        await using var lib = await Lib.NewAsync();
        var tag = await Tag(lib, "page_2");
        AssertSortKeys(lib, "page_2");

        var renamed = Done(await lib.Tags.RenameAsync(tag, Req("page_10"), false, Ct));
        AssertSortKeys(lib, "page_10");
        await Undo(renamed);
        AssertSortKeys(lib, "page_2");

        var deleted = Done(await lib.Tags.DeleteAsync([tag], Ct));
        await Undo(deleted);
        AssertSortKeys(lib, "page_2");

        var other = await Tag(lib, "page_30");
        var merged = Done(await lib.Tags.MergeAsync(tag, other, keepSynonym: false, Ct));
        await Undo(merged);
        AssertSortKeys(lib, "page_2", "page_30");
    }
}
