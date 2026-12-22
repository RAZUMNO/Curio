using Curio.Core.Undo;
using Curio.Data.Folders;

namespace Curio.Data.Tests;

/// <summary>Undo of folder changes (plan M2b, Task 3).</summary>
public class FolderUndoTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Deleted_tree_comes_back_exactly()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(4);
        var first = await lib.Create("first");
        var a = await lib.Create("a");
        await lib.Create("last");
        var b = await lib.Create("b", a);
        var c = await lib.Create("c", b);
        await lib.Create("d", a);
        await lib.Folders.AddFilesAsync(a, [f[1], f[0]], null, Ct);
        lib.Clock.NowMs = 5_000;
        await lib.Folders.AddFilesAsync(c, [f[2], f[3], f[0]], null, Ct);
        await lib.Folders.AddFilesAsync(first, [f[0]], null, Ct);
        var (folders, members) = (lib.FolderRows(), lib.Memberships());
        Assert.Equal(f.Take(1), await lib.Indexed(first));
        var deleted = await lib.Folders.DeleteAsync(a, Ct);
        Assert.Equal(4, deleted.Undo!.Files);
        Assert.True(deleted.Undo.Bytes >= 40 * 5);
        Assert.Empty(await lib.Indexed(c));
        lib.Events.Clear();

        var undone = await FolderLib.Undo(deleted.Undo);

        Assert.Equal((4, 0, false), (undone.Restored, undone.Gone, undone.Kept));
        Assert.Equal(folders, lib.FolderRows());
        Assert.Equal(members, lib.Memberships());
        Assert.Equal([f[0], f[2], f[3]], await lib.Indexed(c));
        lib.AssertSound();
        Assert.True(Assert.Single(lib.Events).Tree);
    }

    [Fact]
    public async Task Purged_files_are_counted_as_gone()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(3);
        var a = await lib.Create("a");
        var b = await lib.Create("b", a);
        await lib.Folders.AddFilesAsync(a, f, null, Ct);
        await lib.Folders.AddFilesAsync(b, [f[0]], null, Ct);
        var removed = await lib.Folders.RemoveFilesAsync(b, [f[0]], null, Ct);
        var deleted = await lib.Folders.DeleteAsync(a, Ct);
        lib.Execute($"DELETE FROM files WHERE id = {f[0]}");

        var tree = await FolderLib.Undo(deleted.Undo);
        var file = await FolderLib.Undo(removed.Undo);

        Assert.Equal((2, 1), (tree.Restored, tree.Gone));
        Assert.Equal((0, 1), (file.Restored, file.Gone));
        Assert.Equal([f[1], f[2]], lib.In(a));
    }

    [Fact]
    public async Task Undo_of_files_leaves_what_changed_since()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(2);
        var a = await lib.Create("a");
        var added = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        var removed = await lib.Folders.RemoveFilesAsync(a, [f[0]], null, Ct);
        lib.Clock.NowMs = 2_000;
        await lib.Folders.AddFilesAsync(a, [f[0]], null, Ct);

        var back = await FolderLib.Undo(removed.Undo);   // it is there again already
        Assert.Equal((0, 0), (back.Restored, back.Gone));
        var taken = await FolderLib.Undo(added.Undo);    // f[0] was added again since
        Assert.Equal((1, 0), (taken.Restored, taken.Gone));
        Assert.Equal([f[0]], lib.In(a));
        Assert.Equal((0, 0), ((await FolderLib.Undo(added.Undo)).Restored, 0));
    }

    [Fact]
    public async Task Files_of_a_folder_that_is_gone_count_as_gone()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(2);
        var a = await lib.Create("a");
        var added = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        var removed = await lib.Folders.RemoveFilesAsync(a, f, null, Ct);
        await lib.Folders.DeleteAsync(a, Ct);
        lib.Events.Clear();

        foreach (var step in new[] { removed.Undo, added.Undo })
        {
            var undone = await FolderLib.Undo(step);
            Assert.Equal((0, 1, false), (undone.Restored, undone.Gone, undone.Blocked));
        }

        Assert.Empty(lib.Memberships());
        Assert.Empty(lib.Events);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task Undo_of_new_folder_keeps_it_when_files_came_in(bool files, bool subfolder)
    {
        await using var lib = await FolderLib.NewAsync();
        await lib.Create("before");
        var made = await lib.Folders.CreateAsync(null, "new", Ct);
        await lib.Create("after");
        var a = made.Folder!.Value;
        if (files) await lib.Folders.AddFilesAsync(a, lib.Files(1), null, Ct);
        if (subfolder) await lib.Create("sub", a);

        var undone = await FolderLib.Undo(made.Undo);

        Assert.Equal((files || subfolder, 0), (undone.Kept, undone.Gone));
        Assert.Equal(files || subfolder ? ["before", "new", "after"] : ["before", "after"], lib.Names(null));
        lib.AssertSound();
        if (files || subfolder) return;
        var again = await FolderLib.Undo(made.Undo);
        Assert.Equal((0, 1, false), (again.Restored, again.Gone, again.Kept));
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task Undo_when_the_name_is_taken_changes_nothing(string what)
    {
        await using var lib = await FolderLib.NewAsync();
        var p = await lib.Create("p");
        var a = await lib.Create("a", p);
        await lib.Folders.AddFilesAsync(a, lib.Files(1), null, Ct);
        var change = what switch
        {
            "rename" => await lib.Folders.RenameAsync(a, "z", Ct),
            "move" => await lib.Folders.MoveAsync(a, null, 0, Ct),
            _ => await lib.Folders.DeleteAsync(a, Ct),
        };
        await lib.Create("A", p);
        var (folders, members) = (lib.FolderRows(), lib.Memberships());
        lib.Events.Clear();

        var undone = await FolderLib.Undo(change.Undo);

        Assert.True(undone.NameTaken);
        Assert.Equal((0, 0), (undone.Restored, undone.Gone));
        Assert.Equal(folders, lib.FolderRows());
        Assert.Equal(members, lib.Memberships());
        Assert.Empty(lib.Events);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("delete")]
    public async Task Undo_when_the_parent_is_gone_goes_to_the_top(string what)
    {
        await using var lib = await FolderLib.NewAsync();
        var p = await lib.Create("p");
        var a = await lib.Create("a", p);
        await lib.Create("top");
        var f = lib.Files(1);
        await lib.Folders.AddFilesAsync(a, f, null, Ct);
        var change = what == "move" ? await lib.Folders.MoveAsync(a, null, 1, Ct) : await lib.Folders.DeleteAsync(a, Ct);
        await lib.Folders.DeleteAsync(p, Ct);

        var undone = await FolderLib.Undo(change.Undo);

        Assert.Equal((0, false, false), (undone.Gone, undone.NameTaken, undone.Blocked));
        Assert.Null(lib.Folders.Tree.Get(a)!.Parent);
        Assert.Equal(f, lib.In(a));
        lib.AssertSound();
    }

    [Theory]
    [InlineData("rename")]
    [InlineData("move")]
    public async Task Undo_of_a_folder_that_is_gone_counts_it(string what)
    {
        await using var lib = await FolderLib.NewAsync();
        var p = await lib.Create("p");
        var a = await lib.Create("a");
        var change = what == "move" ? await lib.Folders.MoveAsync(a, p, 0, Ct) : await lib.Folders.RenameAsync(a, "z", Ct);
        await lib.Folders.DeleteAsync(a, Ct);

        var undone = await FolderLib.Undo(change.Undo);

        Assert.Equal((0, 1), (undone.Restored, undone.Gone));
    }

    [Fact]
    public async Task Undo_leaves_a_folder_that_was_changed_since()
    {
        await using var lib = await FolderLib.NewAsync();
        var p = await lib.Create("p");
        var q = await lib.Create("q");
        var a = await lib.Create("a");
        var renamed = await lib.Folders.RenameAsync(a, "b", Ct);
        var moved = await lib.Folders.MoveAsync(a, p, 0, Ct);
        await lib.Folders.RenameAsync(a, "c", Ct);
        await lib.Folders.MoveAsync(a, q, 0, Ct);
        lib.Events.Clear();

        foreach (var step in new[] { moved.Undo, renamed.Undo })
        {
            var undone = await FolderLib.Undo(step);
            Assert.Equal((0, 0, false, false), (undone.Restored, undone.Gone, undone.Blocked, undone.NameTaken));
        }

        Assert.Equal(["q", "c"], lib.Folders.Tree.PathOf(a));
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Undo_of_a_reorder_puts_the_folder_back_in_its_place()
    {
        await using var lib = await FolderLib.NewAsync();
        var a = await lib.Create("a");
        await lib.Create("b");
        await lib.Create("c");
        var moved = await lib.Folders.MoveAsync(a, null, 2, Ct);

        await FolderLib.Undo(moved.Undo);

        Assert.Equal(["a", "b", "c"], lib.Names(null));
        lib.AssertSound();
    }

    [Fact]
    public async Task Undo_that_would_put_a_folder_into_itself_is_blocked_until_the_newer_move_is_undone()
    {
        await using var lib = await FolderLib.NewAsync();
        var p = await lib.Create("p");
        var a = await lib.Create("a", p);
        var first = await lib.Folders.MoveAsync(a, null, 1, Ct);
        var second = await lib.Folders.MoveAsync(p, a, 0, Ct);

        var blocked = await FolderLib.Undo(first.Undo);
        Assert.True(blocked.Blocked);
        Assert.Equal(["a", "p"], lib.Folders.Tree.PathOf(p));
        await FolderLib.Undo(second.Undo);
        await FolderLib.Undo(first.Undo);
        Assert.Equal(["p", "a"], lib.Folders.Tree.PathOf(a));
        lib.AssertSound();
    }

    [Fact]
    public async Task Random_edits_and_undos_match_a_model()
    {
        await using var lib = await FolderLib.NewAsync();
        var files = lib.Files(8);
        var random = new Random(1);
        string[] names = ["a", "b", "c", "A", "d"];
        for (var run = 0; run < 300; run++)
        {
            lib.Execute("DELETE FROM folders");
            await lib.Folders.DisposeAsync();
            await lib.OpenAsync();
            var model = new Model();
            // Steps with the state before them: undone newest first, each must give exactly that state back.
            var steps = new Stack<(IUndoStep Step, List<string> Folders, List<string> Members, Model Model)>();
            var trace = new List<string>();
            for (var op = 0; op < 12; op++)
            {
                var (folders, members, before) = (lib.FolderRows(), lib.Memberships(), model.Copy());
                long? Pick() => model.Folders.Count == 0 || random.Next(4) == 0 ? null : model.Folders[random.Next(model.Folders.Count)].Id;
                var name = names[random.Next(names.Length)];
                var some = files.Where(_ => random.Next(3) == 0).OrderBy(_ => random.Next()).ToArray();
                IUndoStep? step = null;
                var kind = random.Next(7);
                if (kind == 6)
                {
                    if (!steps.TryPop(out var last)) continue;
                    var undone = await FolderLib.Undo(last.Step);
                    Assert.Equal((0, false, false, false), (undone.Gone, undone.Blocked, undone.NameTaken, undone.Kept));
                    model = last.Model;
                    Assert.Equal(last.Folders, lib.FolderRows());
                    Assert.Equal(last.Members, lib.Memberships());
                }
                else if (kind == 0 || model.Folders.Count == 0)
                {
                    var parent = Pick();
                    var change = await lib.Folders.CreateAsync(parent, name, Ct);
                    Assert.Equal(model.Taken(parent, name, null), change.Refusal == FolderRefusal.NameTaken);
                    if (change.Folder is { } made) model.Add(made, parent, name);
                    step = change.Undo;
                    trace.Add($"create {name} in {parent}");
                }
                else
                {
                    var folder = model.Folders[random.Next(model.Folders.Count)].Id;
                    switch (kind)
                    {
                        case 1:
                            var renamed = await lib.Folders.RenameAsync(folder, name, Ct);
                            var taken = model.Taken(model.Get(folder).Parent, name, folder);
                            Assert.Equal(taken, renamed.Refusal == FolderRefusal.NameTaken);
                            if (!taken) model.Get(folder).Name = name;
                            step = renamed.Undo;
                            break;
                        case 2:
                            var parent = Pick();
                            var index = random.Next(4);
                            var moved = await lib.Folders.MoveAsync(folder, parent, index, Ct);
                            var expected = parent is { } p && model.Inside(p, folder) ? FolderRefusal.IntoItself
                                : model.Taken(parent, model.Get(folder).Name, folder) ? FolderRefusal.NameTaken : (FolderRefusal?)null;
                            Assert.Equal(expected, moved.Refusal);
                            if (expected is null) model.Move(folder, parent, index);
                            step = moved.Undo;
                            break;
                        case 3:
                            step = (await lib.Folders.DeleteAsync(folder, Ct)).Undo;
                            model.Delete(folder);
                            break;
                        case 4:
                            step = (await lib.Folders.AddFilesAsync(folder, some, null, Ct)).Undo;
                            var list = model.Get(folder).Files;
                            list.AddRange(some.Where(f => !list.Contains(f)));
                            break;
                        default:
                            step = (await lib.Folders.RemoveFilesAsync(folder, some, null, Ct)).Undo;
                            model.Get(folder).Files.RemoveAll(some.Contains);
                            break;
                    }

                    trace.Add($"{kind} on {folder}");
                }

                if (step is not null) steps.Push((step, folders, members, before));
                lib.AssertSound();
                foreach (var folder in model.Folders)
                {
                    Assert.Equal(model.Children(folder.Parent), lib.Folders.Tree.Children(folder.Parent).Select(n => n.Id));
                    Assert.Equal(folder.Name, lib.Folders.Tree.Get(folder.Id)!.Name);
                    Assert.Equal(folder.Files, lib.In(folder.Id));
                    Assert.Equal(folder.Files.Order(), await lib.Indexed(folder.Id));
                }

                Assert.Equal(model.Folders.Count, lib.Folders.Tree.Count);
            }

            while (steps.TryPop(out var last))
            {
                await FolderLib.Undo(last.Step);
                Assert.True(last.Folders.SequenceEqual(lib.FolderRows()), $"run {run}: {string.Join("; ", trace)}");
                Assert.Equal(last.Members, lib.Memberships());
            }

            lib.AssertSound();
        }
    }

    /// <summary>The folders as a list in which siblings stand in their order.</summary>
    private sealed class Model
    {
        public sealed class Folder
        {
            public long Id;
            public long? Parent;
            public string Name = "";
            public List<long> Files = [];
        }

        public List<Folder> Folders { get; private set; } = [];

        public Model Copy() => new()
        {
            Folders = [.. Folders.Select(f => new Folder { Id = f.Id, Parent = f.Parent, Name = f.Name, Files = [.. f.Files] })],
        };

        public Folder Get(long id) => Folders.Single(f => f.Id == id);
        public IEnumerable<long> Children(long? parent) => Folders.Where(f => f.Parent == parent).Select(f => f.Id);
        public void Add(long id, long? parent, string name) => Folders.Add(new Folder { Id = id, Parent = parent, Name = name });

        public bool Taken(long? parent, string name, long? except) =>
            Folders.Any(f => f.Parent == parent && f.Id != except && string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase));

        public bool Inside(long id, long ancestor) => id == ancestor || (Get(id).Parent is { } p && Inside(p, ancestor));

        public void Move(long id, long? parent, int index)
        {
            var folder = Get(id);
            var siblings = Folders.Where(f => f.Parent == parent && f.Id != id).ToList();
            if (folder.Parent == parent && Children(parent).ToList().IndexOf(id) == Math.Min(index, siblings.Count)) return;
            Folders.Remove(folder);
            folder.Parent = parent;
            if (index < siblings.Count) Folders.Insert(Folders.IndexOf(siblings[index]), folder);
            else Folders.Add(folder);
        }

        public void Delete(long id)
        {
            var gone = Folders.Where(f => Inside(f.Id, id)).ToList();
            Folders.RemoveAll(gone.Contains);
        }
    }
}
