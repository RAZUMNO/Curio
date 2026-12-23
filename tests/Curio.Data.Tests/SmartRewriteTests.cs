using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

/// <summary>Tag changes that reach the saved texts, and the tags those texts keep (plan M2b, Task 8).</summary>
public class SmartRewriteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lib(FolderLib folders, TagService tags) : IAsyncDisposable
    {
        public FolderLib F => folders;
        public TagService Tags => tags;

        public static async Task<Lib> NewAsync()
        {
            var lib = await FolderLib.NewAsync();
            var tags = await TagService.OpenAsync(lib.Db, lib.Index, lib.Clock);
            tags.SmartFoldersRewritten = smart => lib.Folders.Committed(false, smart, []);
            return new Lib(lib, tags);
        }

        public Task<long> Tag(string name, string group = "") => tags.EnsureTagAsync(Request(name, group), Ct);

        public async Task<long> Save(string text, string? name = null) => (await folders.Folders.SaveSmartAsync(
            name ?? "S" + folders.Folders.Smart.Count, new SmartSearch(text, LibraryView.All, SortOrder.Default), Ct)).Folder!.Value;

        public List<string> Stored() => folders.Query("SELECT query FROM folders WHERE kind = 'smart' ORDER BY position");

        public async Task<string[]> Shown()
        {
            await folders.Folders.Reloading;
            return [.. folders.Folders.Smart.Select(s => s.Search.Text)];
        }

        public long Group(string name) => tags.Groups.Single(g => g.Name == name).Id;

        public async ValueTask DisposeAsync()
        {
            await tags.DisposeAsync();
            await folders.DisposeAsync();
        }
    }

    private static TagRequest Request(string name, string group = "") => new(new TagRef(group, name), name);

    private static IUndoStep Done(TagChange change)
    {
        Assert.Null(change.Refusal);
        return change.Undo!;
    }

    [Fact]
    public async Task Rename_rewrites_in_the_same_transaction()
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        await lib.Save("Cat  -rating:e");
        lib.Tags.AfterRewrite = () => throw new InvalidOperationException("fault");

        await Assert.ThrowsAsync<InvalidOperationException>(() => lib.Tags.RenameAsync(cat, Request("dog"), false, Ct));

        Assert.Equal(["cat"], lib.F.Query("SELECT name FROM tags"));
        Assert.Equal(["Cat  -rating:e"], lib.Stored());

        lib.Tags.AfterRewrite = null;
        Done(await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct));
        Assert.Equal(["dog  -rating:e"], lib.Stored());
    }

    [Theory]
    [InlineData("rename", "cat z", "dog z")]
    [InlineData("merge", "cat z", "dog z")]
    [InlineData("add group", "studio:x z", "studio:x z")]   // it reads as the moved tag already
    [InlineData("delete group", "studio:x z", "x z")]
    [InlineData("delete group with merge", "studio:x z", "x z")]
    public async Task Every_kind_of_change_rewrites(string kind, string text, string expected)
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        if (kind.StartsWith("delete group", StringComparison.Ordinal))
        {
            Done(await lib.Tags.AddGroupAsync("studio", TagPalette.Names[0], false, Ct));
            await lib.Tag("x", "studio");
            if (kind.EndsWith("merge", StringComparison.Ordinal)) await lib.Tag("x");
        }

        if (kind == "add group") await lib.Tag("studio:x");
        await lib.Save(text);
        await lib.Save("unrelated", "U");

        var step = Done(kind switch
        {
            "rename" => await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct),
            "merge" => await lib.Tags.MergeAsync(cat, await lib.Tag("dog"), false, Ct),
            "add group" => await lib.Tags.AddGroupAsync("studio", TagPalette.Names[0], true, Ct),
            _ => await lib.Tags.DeleteGroupAsync(lib.Group("studio"), true, Ct),
        });

        Assert.Equal([expected, "unrelated"], lib.Stored());
        Assert.Equal([expected, "unrelated"], await lib.Shown());
        await step.UndoAsync(null, Ct);
        Assert.Equal([text, "unrelated"], lib.Stored());
        Assert.Equal([text, "unrelated"], await lib.Shown());
    }

    [Fact]
    public async Task A_bare_name_that_another_group_has_keeps_both()
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        await lib.Tag("cat", "artist");
        await lib.Save("cat");

        Done(await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct));

        Assert.Equal(["(cat|dog)"], lib.Stored());
    }

    [Theory]
    [InlineData("artist", "artist:dog")]
    [InlineData("", "dog")]   // a general tag has no exact form
    public async Task A_new_name_that_another_group_has_is_written_with_its_group(string group, string expected)
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        await lib.Tag("dog", "character");
        await lib.Save("cat z");

        Done(await lib.Tags.RenameAsync(cat, Request("dog", group), false, Ct));

        Assert.Equal([$"{expected} z"], lib.Stored());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Keeping_the_synonym_rewrites_nothing(bool merge)
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        var dog = await lib.Tag("dog");
        await lib.Save("cat");
        var events = lib.F.Events.Count;

        Done(merge
            ? await lib.Tags.MergeAsync(cat, dog, true, Ct)
            : await lib.Tags.RenameAsync(cat, Request("puma"), true, Ct));

        Assert.Equal(["cat"], lib.Stored());
        await lib.F.Folders.Reloading;
        Assert.Equal(events, lib.F.Events.Count);
    }

    [Fact]
    public async Task A_refused_change_leaves_every_text()
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        await lib.Tag("dog");
        await lib.Save("cat");

        Assert.NotNull((await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct)).Refusal);

        Assert.Equal(["cat"], lib.Stored());
    }

    [Fact]
    public async Task Undo_restores_only_untouched_texts()
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        var edited = await lib.Save("cat a");
        await lib.Save("cat b");
        var step = Done(await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct));
        await lib.Shown();
        await lib.F.Folders.UpdateSmartAsync(edited, new SmartSearch("dog mine", LibraryView.All, SortOrder.Default), Ct);

        await step.UndoAsync(null, Ct);

        Assert.Equal(["dog mine", "cat b"], lib.Stored());
        Assert.Equal(["dog mine", "cat b"], await lib.Shown());
    }

    [Fact]
    public async Task Unused_spares_tags_of_smart_folders()
    {
        await using var lib = await Lib.NewAsync();
        var bare = await lib.Tag("bare");
        var bareArtist = await lib.Tag("bare", "artist");
        var grouped = await lib.Tag("grouped", "artist");
        var otherGroup = await lib.Tag("grouped", "character");
        var negated = await lib.Tag("negated");
        var pattern = await lib.Tag("pattern");
        var free = await lib.Tag("free");
        await lib.Save("bare artist:grouped");
        await lib.Save("-(negated|zzz) pat* name:free width:abc");

        var listed = await TagPageQueries.UnusedAsync(lib.F.Db, Ct);

        long[] expected = [otherGroup, pattern, free];
        Assert.Equal(expected.Order(), listed.Select(t => t.Id).Order());
        await lib.Save("free");   // saved between the list and the deletion
        var (change, deleted) = await lib.Tags.DeleteUnusedAsync([bare, bareArtist, grouped, otherGroup, negated, pattern, free], Ct);
        Done(change);
        Assert.Equal(2, deleted);
        Assert.Equal(["bare", "bare", "free", "grouped", "negated"], lib.F.Query("SELECT name FROM tags ORDER BY name"));
    }

    [Fact]
    public async Task Snapshot_and_event_after_a_tag_rename()
    {
        await using var lib = await Lib.NewAsync();
        var cat = await lib.Tag("cat");
        await lib.Save("cat");
        var seen = new List<(bool Smart, bool Tree, string Text)>();
        lib.F.Folders.Changed += e => seen.Add((e.Smart, e.Tree, lib.F.Folders.Smart[0].Search.Text));

        var step = Done(await lib.Tags.RenameAsync(cat, Request("dog"), false, Ct));
        await lib.F.Folders.Reloading;
        Assert.Equal([(true, false, "dog")], seen);

        await step.UndoAsync(null, Ct);
        await lib.F.Folders.Reloading;
        Assert.Equal([(true, false, "dog"), (true, false, "cat")], seen);
    }
}
