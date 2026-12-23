using Curio.Core.Search;
using Curio.Core.Undo;
using Curio.Data.Folders;

namespace Curio.Data.Tests;

/// <summary>Saved searches: the edits of them and their undo (plan M2b, Task 8).</summary>
public class SmartFolderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SmartSearch Search(string text, LibraryView view = LibraryView.All, SortKey key = SortKey.Imported, bool descending = true) =>
        new(text, view, new SortOrder(key, descending));

    private static List<string> Rows(FolderLib lib) => lib.Query(
        "SELECT id, name, name_key, position, query, view, sort_key, descending, created_at FROM folders WHERE kind = 'smart' ORDER BY position, id");

    private static async Task<long> Save(FolderLib lib, string name, SmartSearch? search = null)
    {
        var change = await lib.Folders.SaveSmartAsync(name, search ?? Search("cat"), Ct);
        Assert.Null(change.Refusal);
        return change.Folder!.Value;
    }

    private static IUndoStep Done(FolderChange change, string kind)
    {
        Assert.Null(change.Refusal);
        Assert.Equal(kind, change.Undo?.Kind);
        return change.Undo!;
    }

    private static string[] Names(FolderLib lib) => [.. lib.Folders.Smart.Select(s => s.Name)];

    [Fact]
    public async Task Save_update_rename_move_delete_and_undo()
    {
        await using var lib = await FolderLib.NewAsync();
        var first = Search("  Cat  rating:e ", LibraryView.Inbox, SortKey.Size, false);
        var saved = Done(await lib.Folders.SaveSmartAsync(" One ", first, Ct), UndoKinds.SmartSaved);
        var one = Assert.Single(lib.Folders.Smart);
        Assert.Equal(new SmartFolder(one.Id, "One", first, 0), one);
        Assert.Equal([$"{one.Id},One,one,0,  Cat  rating:e ,inbox,size,0,1000"], Rows(lib));
        var two = await Save(lib, "Two", Search("", LibraryView.Trash, SortKey.Resolution));
        var three = await Save(lib, "Three", Search("x", LibraryView.All, SortKey.Duration));
        Assert.Equal(["inbox,size,0", "trash,resolution,1", "all,duration,1"],
            lib.Query("SELECT view, sort_key, descending FROM folders ORDER BY position"));
        var events = lib.Events.Count;

        var start = Rows(lib);
        var updated = Done(await lib.Folders.UpdateSmartAsync(two, Search("dog"), Ct), UndoKinds.SmartUpdated);
        Assert.Equal(Search("dog"), lib.Folders.Smart[1].Search);
        Assert.Equal(new FoldersChanged(false, true, []).Smart, lib.Events[^1].Smart);
        Assert.False(lib.Events[^1].Tree);
        Assert.Equal(events + 1, lib.Events.Count);
        var renamed = Done(await lib.Folders.RenameSmartAsync(two, "Deux", Ct), UndoKinds.SmartRenamed);
        Assert.Equal(["One", "Deux", "Three"], Names(lib));
        var moved = Done(await lib.Folders.MoveSmartAsync(three, 0, Ct), UndoKinds.SmartMoved);
        Assert.Equal(["Three", "One", "Deux"], Names(lib));
        Assert.Equal([0, 1, 2], lib.Folders.Smart.Select(s => s.Position));
        var deleted = Done(await lib.Folders.DeleteSmartAsync(one.Id, Ct), UndoKinds.SmartDeleted);
        Assert.Equal(["Three", "Deux"], Names(lib));
        Assert.Equal([0, 1], lib.Folders.Smart.Select(s => s.Position));

        foreach (var step in new[] { deleted, moved, renamed, updated })
            Assert.Equal(new UndoResult(0, 0), await FolderLib.Undo(step));
        Assert.Equal(start, Rows(lib));
        Assert.Equal(["One", "Two", "Three"], Names(lib));
        await FolderLib.Undo(saved);
        Assert.Equal(["Two", "Three"], Names(lib));
    }

    [Fact]
    public async Task Refusals_and_nothing_to_do()
    {
        await using var lib = await FolderLib.NewAsync();
        await lib.Create("Art");
        var art = await Save(lib, "Art");   // smart folders have names of their own
        var two = await Save(lib, "Two");
        var before = Rows(lib);
        var events = lib.Events.Count;

        async Task Refused(FolderRefusal refusal, Task<FolderChange> change) =>
            Assert.Equal(new FolderChange(refusal, null, null), await change);

        await Refused(FolderRefusal.NameInvalid, lib.Folders.SaveSmartAsync("a/b", Search("x"), Ct));
        await Refused(FolderRefusal.NameInvalid, lib.Folders.SaveSmartAsync("  ", Search("x"), Ct));
        await Refused(FolderRefusal.NameTaken, lib.Folders.SaveSmartAsync("ART", Search("x"), Ct));
        await Refused(FolderRefusal.NameTaken, lib.Folders.RenameSmartAsync(two, "art", Ct));
        await Refused(FolderRefusal.NameInvalid, lib.Folders.RenameSmartAsync(two, "", Ct));
        await Refused(FolderRefusal.Gone, lib.Folders.RenameSmartAsync(999, "x", Ct));
        await Refused(FolderRefusal.Gone, lib.Folders.UpdateSmartAsync(999, Search("x"), Ct));
        await Refused(FolderRefusal.Gone, lib.Folders.MoveSmartAsync(999, 0, Ct));
        await Refused(FolderRefusal.Gone, lib.Folders.DeleteSmartAsync(999, Ct));
        Assert.Equal(new FolderChange(null, art, null), await lib.Folders.RenameSmartAsync(art, "Art", Ct));
        Assert.Equal(new FolderChange(null, art, null), await lib.Folders.UpdateSmartAsync(art, Search("cat"), Ct));
        Assert.Equal(new FolderChange(null, art, null), await lib.Folders.MoveSmartAsync(art, -5, Ct));
        Assert.Equal(before, Rows(lib));
        Assert.Equal(events, lib.Events.Count);
        Done(await lib.Folders.RenameSmartAsync(art, "ART", Ct), UndoKinds.SmartRenamed);   // its own key is no clash
    }

    [Fact]
    public async Task Undo_leaves_what_was_changed_since()
    {
        await using var lib = await FolderLib.NewAsync();
        var one = await Save(lib, "One");
        var updated = Done(await lib.Folders.UpdateSmartAsync(one, Search("a"), Ct), UndoKinds.SmartUpdated);
        var renamed = Done(await lib.Folders.RenameSmartAsync(one, "Uno", Ct), UndoKinds.SmartRenamed);
        await lib.Folders.UpdateSmartAsync(one, Search("b"), Ct);
        await lib.Folders.RenameSmartAsync(one, "Eins", Ct);
        Assert.Equal(new UndoResult(0, 0), await FolderLib.Undo(updated));
        Assert.Equal(new UndoResult(0, 0), await FolderLib.Undo(renamed));
        Assert.Equal(new SmartFolder(one, "Eins", Search("b"), 0), Assert.Single(lib.Folders.Smart));

        var gone = Done(await lib.Folders.DeleteSmartAsync(one, Ct), UndoKinds.SmartDeleted);
        Assert.Equal(new UndoResult(0, 1), await FolderLib.Undo(updated));
        Assert.Equal(new UndoResult(0, 1), await FolderLib.Undo(renamed));
        await Save(lib, "eins");
        Assert.Equal(new UndoResult(0, 0, NameTaken: true), await FolderLib.Undo(gone));
        Assert.Equal(["eins"], Names(lib));
    }

    [Fact]
    public async Task Unknown_words_read_as_defaults()
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Execute("""
            INSERT INTO folders(kind, name, name_key, position, query, view, sort_key, descending, created_at) VALUES
            ('smart', 'a', 'a', 0, 'x', 'starred', 'size', 0, 0),
            ('smart', 'b', 'b', 1, 'y', 'inbox', 'colour', 0, 0),
            ('smart', 'c', 'c', 2, 'z', NULL, NULL, NULL, 0)
            """);
        await lib.Folders.DisposeAsync();
        await lib.OpenAsync();

        Assert.Equal(
            [Search("x", LibraryView.All, SortKey.Size, false), Search("y", LibraryView.Inbox), Search("z")],
            lib.Folders.Smart.Select(s => s.Search));
    }

    [Fact]
    public async Task My_order_is_stored_as_imported()
    {
        await using var lib = await FolderLib.NewAsync();
        await Save(lib, "Mine", Search("x", LibraryView.All, SortKey.FolderOrder, false));

        Assert.Equal(["imported,1"], lib.Query("SELECT sort_key, descending FROM folders"));
        Assert.Equal(SortOrder.Default, lib.Folders.Smart[0].Search.Sort);
    }

    [Theory]
    [InlineData(false, "folder:Art/Sketches", "folder:Pictures/Sketches")]
    [InlineData(true, "folder:Art/Sketches", "folder:Old/Art/Sketches")]
    public async Task Folder_rename_and_move_rewrite_and_their_undo_restores(bool move, string written, string expected)
    {
        await using var lib = await FolderLib.NewAsync();
        var art = await lib.Create("Art");
        await lib.Create("Sketches", art);
        var old = await lib.Create("Old");
        var smart = await Save(lib, "S", Search($"cat {written}"));
        var other = await Save(lib, "T", Search("folder:Old"));
        var events = lib.Events.Count;

        var change = move ? await lib.Folders.MoveAsync(art, old, 0, Ct) : await lib.Folders.RenameAsync(art, "Pictures", Ct);

        Assert.Equal([$"cat {expected}", "folder:Old"], lib.Folders.Smart.Select(s => s.Search.Text));
        Assert.Equal(events + 1, lib.Events.Count);
        Assert.True(lib.Events[^1] is { Tree: true, Smart: true });
        Assert.Equal(new UndoResult(0, 0), await FolderLib.Undo(change.Undo));
        Assert.Equal([$"cat {written}", "folder:Old"], lib.Folders.Smart.Select(s => s.Search.Text));
        Assert.True(lib.Events[^1] is { Tree: true, Smart: true });
    }

    [Fact]
    public async Task Undo_of_a_folder_rename_leaves_edited_texts_and_refused_undos_leave_all()
    {
        await using var lib = await FolderLib.NewAsync();
        var art = await lib.Create("Art");
        var edited = await Save(lib, "S", Search("folder:Art"));
        await Save(lib, "T", Search("folder:Art cat"));
        var change = await lib.Folders.RenameAsync(art, "Pictures", Ct);
        await lib.Folders.UpdateSmartAsync(edited, Search("folder:Pictures dog"), Ct);
        var blocker = await lib.Create("Art");

        Assert.Equal(new UndoResult(0, 0, NameTaken: true), await FolderLib.Undo(change.Undo));
        Assert.Equal(["folder:Pictures dog", "folder:Pictures cat"], lib.Folders.Smart.Select(s => s.Search.Text));

        await lib.Folders.DeleteAsync(blocker, Ct);
        await FolderLib.Undo(change.Undo);
        Assert.Equal(["folder:Pictures dog", "folder:Art cat"], lib.Folders.Smart.Select(s => s.Search.Text));
    }

    [Fact]
    public async Task Undo_of_a_move_whose_old_parent_is_gone_writes_the_new_path()
    {
        await using var lib = await FolderLib.NewAsync();
        var old = await lib.Create("Old");
        var art = await lib.Create("Art", old);
        var shelf = await lib.Create("Shelf");
        await Save(lib, "S", Search("folder:Old/Art cat"));
        var change = await lib.Folders.MoveAsync(art, shelf, 0, Ct);
        await Save(lib, "Later", Search("folder:Shelf/Art dog"));
        await lib.Folders.DeleteAsync(old, Ct);

        await FolderLib.Undo(change.Undo);   // the folder lands at the top: "folder:Old/Art" would find nothing

        Assert.Equal(["folder:Art cat", "folder:Art dog"], lib.Folders.Smart.Select(s => s.Search.Text));
    }

    [Fact]
    public async Task A_move_within_its_parent_rewrites_nothing()
    {
        await using var lib = await FolderLib.NewAsync();
        await lib.Create("A");
        var b = await lib.Create("B");
        var rewrites = 0;
        lib.Folders.AfterRewrite = () => rewrites++;

        var change = await lib.Folders.MoveAsync(b, null, 0, Ct);

        Assert.Equal(0, rewrites);
        Assert.Equal(new UndoResult(0, 0), await FolderLib.Undo(change.Undo));
    }

    [Theory]
    [InlineData("edited")]
    [InlineData("renamed")]
    public async Task Undo_of_a_save_keeps_a_smart_folder_changed_since(string how)
    {
        await using var lib = await FolderLib.NewAsync();
        var saved = await lib.Folders.SaveSmartAsync("One", Search("a"), Ct);
        var id = saved.Folder!.Value;
        if (how == "edited") await lib.Folders.UpdateSmartAsync(id, Search("b"), Ct);
        else await lib.Folders.RenameSmartAsync(id, "Uno", Ct);
        var before = Rows(lib);

        Assert.Equal(new UndoResult(0, 0, Kept: true), await FolderLib.Undo(saved.Undo));

        Assert.Equal(before, Rows(lib));
    }

    [Fact]
    public async Task A_folder_rename_that_fails_after_the_rewrite_changes_nothing()
    {
        await using var lib = await FolderLib.NewAsync();
        var art = await lib.Create("Art");
        await Save(lib, "S", Search("folder:Art"));
        var (folders, texts) = (lib.FolderRows(), Rows(lib));
        lib.Folders.AfterRewrite = () => throw new InvalidOperationException("fault");

        await Assert.ThrowsAsync<InvalidOperationException>(() => lib.Folders.RenameAsync(art, "Pictures", Ct));

        Assert.Equal(folders, lib.FolderRows());
        Assert.Equal(texts, Rows(lib));
        Assert.Equal("folder:Art", lib.Folders.Smart[0].Search.Text);
    }

    [Fact]
    public async Task A_refused_folder_change_leaves_every_text()
    {
        await using var lib = await FolderLib.NewAsync();
        var art = await lib.Create("Art");
        await lib.Create("Pictures");
        await Save(lib, "S", Search("folder:Art"));

        Assert.Equal(FolderRefusal.NameTaken, (await lib.Folders.RenameAsync(art, "Pictures", Ct)).Refusal);

        Assert.Equal("folder:Art", lib.Folders.Smart[0].Search.Text);
    }
}
