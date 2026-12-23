using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

/// <summary>The writer of folders (plan M2b, Task 3).</summary>
public class FolderServiceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Progress(Action<int>? then = null) : IProgress<int>
    {
        public List<int> Reports { get; } = [];

        public void Report(int value)
        {
            Reports.Add(value);
            then?.Invoke(value);
        }
    }

    [Fact]
    public async Task Create_rename_move_delete()
    {
        await using var lib = await FolderLib.NewAsync();
        var file = lib.Files(1)[0];
        var fate = await lib.Create(" fate ");
        var saber = await lib.Create("Saber", fate);
        var other = await lib.Create("Other");
        Assert.Equal(["fate", "Other"], lib.Names(null));
        Assert.Equal(["Saber"], lib.Names(fate));

        var renamed = await lib.Folders.RenameAsync(fate, "Fate", Ct);
        Assert.Equal((null, fate, UndoKinds.FolderRenamed), (renamed.Refusal, renamed.Folder, renamed.Undo!.Kind));
        Assert.Equal(["Fate", "Other"], lib.Names(null));

        var moved = await lib.Folders.MoveAsync(fate, other, 0, Ct);
        Assert.Equal((null, UndoKinds.FolderMoved), (moved.Refusal, moved.Undo!.Kind));
        Assert.Equal(["Other"], lib.Names(null));
        Assert.Equal(["Other", "Fate", "Saber"], lib.Folders.Tree.PathOf(saber));
        lib.AssertSound();

        await lib.Folders.AddFilesAsync(saber, [file], null, Ct);
        var deleted = await lib.Folders.DeleteAsync(other, Ct);
        Assert.Equal((null, UndoKinds.FolderDeleted, 1), (deleted.Refusal, deleted.Undo!.Kind, deleted.Undo.Files));
        Assert.Equal(0, lib.Folders.Tree.Count);
        Assert.Empty(lib.Memberships());
        Assert.Single(lib.Query("SELECT id FROM files"));
        lib.AssertSound();
    }

    [Fact]
    public async Task Nothing_to_do_gives_no_step_and_no_event()
    {
        await using var lib = await FolderLib.NewAsync();
        var a = await lib.Create("A");
        var b = await lib.Create("B");
        lib.Events.Clear();

        foreach (var change in new[]
        {
            await lib.Folders.RenameAsync(a, "A", Ct), await lib.Folders.MoveAsync(a, null, 0, Ct),
            await lib.Folders.MoveAsync(b, null, 99, Ct),
        })
        {
            Assert.Equal((null, null), (change.Refusal, change.Undo));
        }

        Assert.Empty(lib.Events);
    }

    public static TheoryData<string, FolderRefusal> Refused => new()
    {
        { "create empty", FolderRefusal.NameInvalid },
        { "create slash", FolderRefusal.NameInvalid },
        { "create taken", FolderRefusal.NameTaken },
        { "create under gone", FolderRefusal.Gone },
        { "rename invalid", FolderRefusal.NameInvalid },
        { "rename taken", FolderRefusal.NameTaken },
        { "rename gone", FolderRefusal.Gone },
        { "move into itself", FolderRefusal.IntoItself },
        { "move below itself", FolderRefusal.IntoItself },
        { "move onto a namesake", FolderRefusal.NameTaken },
        { "move gone", FolderRefusal.Gone },
        { "move to a gone parent", FolderRefusal.Gone },
        { "delete gone", FolderRefusal.Gone },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task Refusals(string what, FolderRefusal expected)
    {
        await using var lib = await FolderLib.NewAsync();
        var a = await lib.Create("A");
        var inside = await lib.Create("Inside", a);
        var deep = await lib.Create("Deep", inside);
        await lib.Create("Inside");
        await lib.Create("B");
        var before = lib.FolderRows();
        lib.Events.Clear();
        var folders = lib.Folders;

        var change = await (what switch
        {
            "create empty" => folders.CreateAsync(null, "  ", Ct),
            "create slash" => folders.CreateAsync(null, "a/b", Ct),
            "create taken" => folders.CreateAsync(a, "INSIDE", Ct),
            "create under gone" => folders.CreateAsync(999, "New", Ct),
            "rename invalid" => folders.RenameAsync(a, "a/b", Ct),
            "rename taken" => folders.RenameAsync(a, "b", Ct),
            "rename gone" => folders.RenameAsync(999, "New", Ct),
            "move into itself" => folders.MoveAsync(a, a, 0, Ct),
            "move below itself" => folders.MoveAsync(a, deep, 0, Ct),
            "move onto a namesake" => folders.MoveAsync(inside, null, 0, Ct),
            "move gone" => folders.MoveAsync(999, null, 0, Ct),
            "move to a gone parent" => folders.MoveAsync(a, 999, 0, Ct),
            _ => folders.DeleteAsync(999, Ct),
        });

        Assert.Equal((expected, null, null), (change.Refusal, change.Folder, change.Undo));
        Assert.Equal(before, lib.FolderRows());
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Moving_keeps_siblings_in_order()
    {
        await using var lib = await FolderLib.NewAsync();
        var ids = new Dictionary<string, long>();
        foreach (var name in "abcd") ids[$"{name}"] = await lib.Create($"{name}");
        var p = await lib.Create("p");
        await lib.Create("x", p);
        await lib.Create("y", p);

        await lib.Folders.MoveAsync(ids["a"], null, 2, Ct);   // the place among the others: b c a d p
        Assert.Equal(["b", "c", "a", "d", "p"], lib.Names(null));
        lib.AssertSound();
        await lib.Folders.MoveAsync(ids["d"], null, -5, Ct);
        Assert.Equal(["d", "b", "c", "a", "p"], lib.Names(null));
        await lib.Folders.MoveAsync(ids["c"], p, 1, Ct);
        Assert.Equal(["x", "c", "y"], lib.Names(p));
        Assert.Equal(["d", "b", "a", "p"], lib.Names(null));
        lib.AssertSound();
        await lib.Folders.MoveAsync(ids["b"], p, 99, Ct);
        Assert.Equal(["x", "c", "y", "b"], lib.Names(p));
        await lib.Folders.DeleteAsync(ids["c"], Ct);
        lib.AssertSound();
    }

    [Fact]
    public async Task Adding_appends_in_order_and_skips_known_files()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(5);
        lib.Execute($"UPDATE files SET status = 'trashed' WHERE id = {f[3]}");
        var a = await lib.Create("A");
        var b = await lib.Create("B");
        await lib.Folders.AddFilesAsync(b, [f[0]], null, Ct);

        var first = await lib.Folders.AddFilesAsync(a, [f[2], f[0]], null, Ct);
        lib.Events.Clear();
        var second = await lib.Folders.AddFilesAsync(a, [f[3], f[0], 999, f[1], f[3]], null, Ct);

        Assert.Equal((2, 2), (first.Changed, second.Changed));
        Assert.Equal((UndoKinds.FolderFilesAdded, 2), (second.Undo!.Kind, second.Undo.Files));
        Assert.Equal([f[2], f[0], f[3], f[1]], lib.In(a));
        Assert.Equal(["1024", "2048", "3072", "4096"], lib.Query($"SELECT position FROM folder_files WHERE folder_id = {a} ORDER BY position"));
        var told = Assert.Single(lib.Events);
        Assert.Equal((false, false), (told.Tree, told.Smart));
        Assert.Equal([a], told.Files);

        lib.Events.Clear();
        var again = await lib.Folders.AddFilesAsync(a, [f[0]], null, Ct);
        var gone = await lib.Folders.AddFilesAsync(999, [f[0]], null, Ct);
        Assert.Equal((0, null, 0, null), (again.Changed, again.Undo, gone.Changed, gone.Undo));
        Assert.Empty(lib.Events);

        var removed = await lib.Folders.RemoveFilesAsync(a, [f[0], f[3], f[4]], null, Ct);
        Assert.Equal((2, UndoKinds.FolderFilesRemoved), (removed.Changed, removed.Undo!.Kind));
        Assert.Equal([f[2], f[1]], lib.In(a));
        Assert.Equal([f[0]], lib.In(b));
    }

    [Fact]
    public async Task Large_edits_run_in_chunks_and_can_be_cancelled()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(12_000);
        var a = await lib.Create("A");
        using var cancel = new CancellationTokenSource();
        var progress = new Progress(done => { if (done == 10_000) cancel.Cancel(); });
        lib.Events.Clear();

        var added = await lib.Folders.AddFilesAsync(a, f, progress, cancel.Token);

        Assert.Equal([5_000, 10_000], progress.Reports);
        Assert.Equal((10_000, true, 10_000), (added.Changed, added.Cancelled, added.Undo!.Files));
        Assert.Equal(f.Take(10_000), lib.In(a));
        Assert.Single(lib.Events);

        using var again = new CancellationTokenSource();
        var undoing = new Progress(_ => again.Cancel());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => added.Undo.UndoAsync(undoing, again.Token));
        Assert.Equal([5_000], undoing.Reports);
        Assert.Equal(5_000, lib.In(a).Length);
        var finished = await added.Undo.UndoAsync(null, Ct);   // running it again does the rest
        Assert.Equal((5_000, 0), (finished.Restored, finished.Gone));
        Assert.Empty(lib.In(a));

        var rest = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        var removing = new Progress();
        var removed = await lib.Folders.RemoveFilesAsync(a, f, removing, Ct);
        Assert.Equal((12_000, 12_000), (rest.Changed, removed.Changed));
        Assert.Equal([5_000, 10_000, 12_000], removing.Reports);
        Assert.Equal(12_000, (await FolderLib.Undo(removed.Undo)).Restored);
        Assert.Equal(f, lib.In(a));
    }

    [Fact]
    public async Task A_failed_read_is_made_up_for_and_the_files_are_still_told()
    {
        await using var lib = await FolderLib.NewAsync();
        var a = await lib.Create("A");
        lib.Execute("UPDATE folders SET name = 'B', name_key = 'b'");
        lib.Events.Clear();
        lib.Folders.ReloadRead = () => throw new IOException("The disk is gone");

        lib.Folders.Committed(tree: true, smart: false, [a]);
        await lib.Folders.Reloading;

        var told = Assert.Single(lib.Events);
        Assert.Equal((false, false), (told.Tree, told.Smart));
        Assert.Equal([a], told.Files);

        lib.Folders.ReloadRead = null;
        lib.Folders.Committed(tree: false, smart: false, []);   // any later news reads what was not read
        await lib.Folders.Reloading;

        Assert.True(lib.Events[^1].Tree);
        Assert.Equal(["B"], lib.Names(null));
    }

    [Fact]
    public async Task Index_then_tree_then_event()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(1);
        var a = await lib.Create("A");
        Assert.Empty(await lib.Indexed(a));   // cached: only the service can drop it
        var seen = new List<(int Folders, long[] Files)>();
        lib.Folders.Changed += _ =>
        {
            Assert.Same(lib.Folders.Tree, lib.Index.Folders);
            seen.Add((lib.Folders.Tree.Count, lib.Indexed(a).GetAwaiter().GetResult()));
        };
        lib.Folders.Changed += _ => throw new InvalidOperationException("A listener's fault");
        var later = 0;
        lib.Folders.Changed += _ => later++;

        var added = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        await lib.Create("B");

        Assert.NotNull(added.Undo);
        Assert.Equal(2, later);
        Assert.Equal([1, 2], seen.Select(x => x.Folders));
        Assert.All(seen, x => Assert.Equal(f, x.Files));

        await lib.Folders.DeleteAsync(a, Ct);
        Assert.Empty(await lib.Indexed(a));
    }

    [Fact]
    public async Task Late_snapshot_never_wins()
    {
        await using var lib = await FolderLib.NewAsync();
        using var read = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        var reloads = 0;
        lib.Folders.ReloadRead = () =>
        {
            if (Interlocked.Increment(ref reloads) != 1) return;
            read.Release();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
        };

        FolderSeed.Folder(lib.Db, "outside");
        lib.Folders.Committed(tree: true, smart: false, []);
        Assert.True(await read.WaitAsync(TimeSpan.FromSeconds(30), Ct));   // read, not yet published
        await lib.Create("newer");
        release.Set();
        await lib.Folders.Reloading.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(["outside", "newer"], lib.Names(null));
        lib.AssertSound();
    }

    [Fact]
    public async Task Committed_reads_again_and_tells_once_for_calls_made_meanwhile()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(2);
        var a = FolderSeed.Folder(lib.Db, "a");
        lib.Folders.Committed(tree: true, smart: false, []);
        await lib.Folders.Reloading.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(["a"], lib.Names(null));
        Assert.Empty(await lib.Indexed(a));
        lib.Events.Clear();
        using var read = new SemaphoreSlim(0);
        using var release = new ManualResetEventSlim();
        var reloads = 0;
        lib.Folders.ReloadRead = () =>
        {
            if (Interlocked.Increment(ref reloads) != 1) return;
            read.Release();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
        };

        lib.Folders.Committed(true, false, []);
        Assert.True(await read.WaitAsync(TimeSpan.FromSeconds(30), Ct));
        for (var i = 0; i < 5; i++) FolderSeed.Folder(lib.Db, $"n{i}");
        FolderSeed.Put(lib.Db, a, f);
        for (var i = 0; i < 5; i++) lib.Folders.Committed(true, false, []);
        lib.Folders.Committed(false, true, [a]);
        Assert.Equal(f, await lib.Indexed(a));   // the index was told before the call returned
        release.Set();
        await lib.Folders.Reloading.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(2, reloads);
        Assert.Equal(6, lib.Folders.Tree.Count);
        Assert.Equal(2, lib.Events.Count);
        Assert.Equal((true, true), (lib.Events[1].Tree, lib.Events[1].Smart));
        Assert.Equal([a], lib.Events[1].Files);
    }

    [Fact]
    public async Task Edits_of_tags_and_folders_do_not_wait_for_each_other()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(2);
        var a = await lib.Create("A");
        await using var tags = await TagService.OpenAsync(lib.Db, lib.Index, lib.Clock);
        EditResult? tagged = null;
        var progress = new Progress(_ => tagged = tags
            .AddAsync(f, [new TagRequest(new TagRef("", "t"), "t")], null, Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct).GetAwaiter().GetResult());

        await lib.Folders.AddFilesAsync(a, f, progress, Ct);

        Assert.Equal(2, tagged!.Changed);
    }

    [Fact]
    public async Task Closing_finishes_an_undo_and_cancels_edits()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(12_000);
        var a = await lib.Create("A");
        var b = await lib.Create("B");
        var added = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        Task? closing = null;
        Task<EditResult>? waiting = null;
        var closedDuring = false;

        var undone = await added.Undo!.UndoAsync(new Progress(_ =>
        {
            waiting ??= lib.Folders.AddFilesAsync(b, f, null, Ct);
            closing ??= lib.Folders.DisposeAsync().AsTask();
            closedDuring |= closing.IsCompleted;
        }), Ct);
        await closing!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.False(closedDuring);
        Assert.Equal(12_000, undone.Restored);
        Assert.Empty(lib.In(a));
        Assert.True((await waiting!).Cancelled);
        Assert.Empty(lib.In(b));
        var after = await lib.Folders.AddFilesAsync(a, f, null, Ct);
        Assert.Equal((0, true), (after.Changed, after.Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => lib.Folders.CreateAsync(null, "C", Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => added.Undo.UndoAsync(null, Ct));
        lib.Events.Clear();
        lib.Folders.Committed(true, false, []);
        await lib.Folders.Reloading.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task A_running_edit_keeps_what_it_committed_when_the_library_closes()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(12_000);
        var a = await lib.Create("A");
        Task? closing = null;

        var added = await lib.Folders.AddFilesAsync(a, f, new Progress(_ => closing ??= lib.Folders.DisposeAsync().AsTask()), Ct);
        await closing!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal((5_000, true), (added.Changed, added.Cancelled));
        Assert.Equal(5_000, lib.In(a).Length);
    }

    [Fact]
    public async Task Ensure_makes_only_what_is_missing()
    {
        await using var lib = await FolderLib.NewAsync();
        var f = lib.Files(2);
        var fate = await lib.Create("Fate");
        var smart = FolderSeed.Smart(lib.Db, "Saved", "x");

        var (first, created, again, unchanged, top, gone, underSmart) = await lib.Db.Writer.RunAsync((c, tx) =>
        {
            var one = Folders.FolderRows.Ensure(c, tx, new FolderTarget(fate, ["Saber", "a/b"]), 7, out var made);
            var two = Folders.FolderRows.Ensure(c, tx, new FolderTarget(null, ["FATE", "saber", "a_b"]), 8, out var madeAgain);
            var three = Folders.FolderRows.Ensure(c, tx, new FolderTarget(999, ["Fate"]), 8, out _);
            var four = Folders.FolderRows.Ensure(c, tx, new FolderTarget(999, []), 8, out _);
            var five = Folders.FolderRows.Ensure(c, tx, new FolderTarget(smart, ["Fate"]), 8, out _);
            foreach (var file in new[] { f[1], f[0], f[1] }) Folders.FolderRows.Append(c, tx, one, file, 9);
            Folders.FolderRows.Append(c, tx, four, f[0], 9);
            return (one, made, two, !madeAgain, three, four, five);
        }, Ct);

        Assert.True(created);
        Assert.True(unchanged);
        Assert.Equal((first, fate, 0L, fate), (again, top, gone, underSmart));
        lib.Folders.Committed(true, false, [first]);
        await lib.Folders.Reloading.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(["Fate", "Saber", "a_b"], lib.Folders.Tree.PathOf(first));
        Assert.Equal([f[1], f[0]], lib.In(first));
        lib.AssertSound();
    }
}
