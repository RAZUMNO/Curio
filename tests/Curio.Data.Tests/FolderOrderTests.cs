using Curio.Core.Undo;

namespace Curio.Data.Tests;

/// <summary>A folder's own order (plan M2b, Task 4).</summary>
public class FolderOrderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A folder "a" holding <paramref name="count"/> files in the order of their ids.</summary>
    private static async Task<(FolderLib Lib, long Folder, long[] F)> Filled(int count)
    {
        var lib = await FolderLib.NewAsync();
        var f = lib.Files(count);
        var a = await lib.Create("a");
        await lib.Folders.AddFilesAsync(a, f, null, Ct);
        lib.Events.Clear();
        return (lib, a, f);
    }

    private static string Positions(FolderLib lib, long folder) =>
        string.Join(' ', lib.Query($"SELECT position FROM folder_files WHERE folder_id = {folder} ORDER BY position"));

    private static void AssertDistinctPositions(FolderLib lib) =>
        Assert.Empty(lib.Query("SELECT folder_id, position FROM folder_files GROUP BY 1, 2 HAVING count(*) > 1"));

    [Fact]
    public async Task Moves_to_start_middle_and_end()
    {
        var (lib, a, f) = await Filled(5);
        await using var _ = lib;
        var other = await lib.Create("other");
        await lib.Folders.AddFilesAsync(other, f, null, Ct);
        lib.Events.Clear();

        var moved = await lib.Folders.MoveFilesAsync(a, [f[3]], f[0], Ct);
        Assert.Equal((1, false, UndoKinds.FolderOrder, 1), (moved.Changed, moved.Cancelled, moved.Undo!.Kind, moved.Undo.Files));
        Assert.Equal([f[3], f[0], f[1], f[2], f[4]], lib.In(a));
        Assert.Equal("512 1024 2048 3072 5120", Positions(lib, a));
        var told = Assert.Single(lib.Events);
        Assert.Equal((false, false), (told.Tree, told.Smart));
        Assert.Equal([a], told.Files);

        await lib.Folders.MoveFilesAsync(a, [f[4]], f[1], Ct);
        Assert.Equal([f[3], f[0], f[4], f[1], f[2]], lib.In(a));
        Assert.Equal("512 1024 1536 2048 3072", Positions(lib, a));

        await lib.Folders.MoveFilesAsync(a, [f[3], f[0]], null, Ct);
        Assert.Equal([f[4], f[1], f[2], f[3], f[0]], lib.In(a));
        Assert.Equal("1536 2048 3072 4096 5120", Positions(lib, a));
        Assert.Equal(f, lib.In(other));
    }

    [Fact]
    public async Task Keeps_the_order_among_moved_files()
    {
        var (lib, a, f) = await Filled(6);
        await using var _ = lib;

        var moved = await lib.Folders.MoveFilesAsync(a, [f[4], f[1], 999, f[4]], f[3], Ct);

        Assert.Equal(2, moved.Changed);
        Assert.Equal([f[0], f[2], f[1], f[4], f[3], f[5]], lib.In(a));
        await lib.Folders.MoveFilesAsync(a, [f[2], f[1]], f[2], Ct);   // before one that is moved: the next that is not
        Assert.Equal([f[0], f[2], f[1], f[4], f[3], f[5]], lib.In(a));
        await lib.Folders.MoveFilesAsync(a, [f[0], f[1]], f[1], Ct);
        Assert.Equal([f[2], f[0], f[1], f[4], f[3], f[5]], lib.In(a));
        await lib.Folders.MoveFilesAsync(a, [f[0]], 999, Ct);          // before one that is gone: the end
        Assert.Equal([f[2], f[1], f[4], f[3], f[5], f[0]], lib.In(a));
        await lib.Folders.MoveFilesAsync(a, [f[3], f[0]], f[0], Ct);   // nothing after it that stays: the end
        Assert.Equal([f[2], f[1], f[4], f[5], f[3], f[0]], lib.In(a));
    }

    [Theory]
    [InlineData(new[] { 0 }, 1)]
    [InlineData(new[] { 0 }, 0)]
    [InlineData(new[] { 1, 2 }, 3)]
    [InlineData(new[] { 3 }, null)]
    [InlineData(new[] { 2, 3 }, null)]
    [InlineData(new[] { 0, 1, 2, 3 }, null)]
    [InlineData(new int[0], 2)]
    public async Task Same_place_is_no_change(int[] files, int? before)
    {
        var (lib, a, f) = await Filled(4);
        await using var _ = lib;
        var rows = lib.Memberships();

        var moved = await lib.Folders.MoveFilesAsync(a, [.. files.Select(i => f[i])], before is { } b ? f[b] : null, Ct);

        Assert.Equal((0, false, null), (moved.Changed, moved.Cancelled, moved.Undo));
        Assert.Equal(rows, lib.Memberships());
        Assert.Empty(lib.Events);
    }

    [Fact]
    public async Task Renumbers_when_the_gap_is_used_up()
    {
        var (lib, a, f) = await Filled(60);
        await using var _ = lib;
        var order = f.ToList();

        for (var i = 0; i < 50; i++)
        {
            var file = f[59 - i];
            await lib.Folders.MoveFilesAsync(a, [file], order[1], Ct);   // always right behind the first
            order.Remove(file);
            order.Insert(1, file);
            Assert.Equal(order, lib.In(a));
            AssertDistinctPositions(lib);
        }
    }

    [Fact]
    public async Task More_files_than_a_gap_holds_are_placed()
    {
        var (lib, a, f) = await Filled(3_000);
        await using var _ = lib;

        var moved = await lib.Folders.MoveFilesAsync(a, f[1_000..], f[1], Ct);

        Assert.Equal(2_000, moved.Changed);
        Assert.Equal([f[0], .. f[1_000..], .. f[1..1_000]], lib.In(a));
        AssertDistinctPositions(lib);
        Assert.Equal(2_000, (await FolderLib.Undo(moved.Undo)).Restored);
        Assert.Equal(f, lib.In(a));
    }

    [Fact]
    public async Task Undo_restores_the_order_after_a_renumbering()
    {
        var (lib, a, f) = await Filled(20);
        await using var _ = lib;
        var moved = await lib.Folders.MoveFilesAsync(a, [f[5], f[6], f[9]], f[1], Ct);
        for (var i = 0; i < 15; i++) await lib.Folders.MoveFilesAsync(a, [f[19 - i % 2]], f[2], Ct);
        lib.Events.Clear();
        var beforeUndo = lib.In(a);

        var undone = await FolderLib.Undo(moved.Undo);

        Assert.Equal((3, 0), (undone.Restored, undone.Gone));
        var others = beforeUndo.Where(x => x != f[5] && x != f[6] && x != f[9]).ToList();
        others.InsertRange(others.IndexOf(f[4]) + 1, [f[5], f[6]]);
        others.Insert(others.IndexOf(f[8]) + 1, f[9]);
        Assert.Equal(others, lib.In(a));
        AssertDistinctPositions(lib);
        Assert.Equal([a], Assert.Single(lib.Events).Files);
    }

    [Fact]
    public async Task Undo_puts_files_from_the_start_back_there()
    {
        var (lib, a, f) = await Filled(4);
        await using var _ = lib;
        var moved = await lib.Folders.MoveFilesAsync(a, [f[0], f[1]], null, Ct);

        await FolderLib.Undo(moved.Undo);

        Assert.Equal(f, lib.In(a));
        var again = await FolderLib.Undo(moved.Undo);
        Assert.Equal((0, 0), (again.Restored, again.Gone));
    }

    [Fact]
    public async Task Undo_when_the_neighbour_is_gone()
    {
        var (lib, a, f) = await Filled(6);
        await using var _ = lib;
        var moved = await lib.Folders.MoveFilesAsync(a, [f[3], f[4]], f[0], Ct);
        await lib.Folders.RemoveFilesAsync(a, [f[2], f[4]], null, Ct);

        var undone = await FolderLib.Undo(moved.Undo);

        Assert.Equal((1, 0), (undone.Restored, undone.Gone));
        Assert.Equal([f[0], f[1], f[3], f[5]], lib.In(a));
    }

    [Fact]
    public async Task Undo_counts_what_is_gone()
    {
        var (lib, a, f) = await Filled(3);
        await using var _ = lib;
        var moved = await lib.Folders.MoveFilesAsync(a, [f[2], f[1]], f[0], Ct);
        lib.Execute($"DELETE FROM files WHERE id = {f[1]}");

        var undone = await FolderLib.Undo(moved.Undo);
        Assert.Equal((1, 1), (undone.Restored, undone.Gone));
        Assert.Equal([f[0], f[2]], lib.In(a));

        await lib.Folders.DeleteAsync(a, Ct);
        var after = await FolderLib.Undo(moved.Undo);
        Assert.Equal((0, 1), (after.Restored, after.Gone));
    }

    [Fact]
    public async Task A_closed_service_moves_nothing()
    {
        var (lib, a, f) = await Filled(3);
        await using var _ = lib;
        await lib.Folders.DisposeAsync();

        var moved = await lib.Folders.MoveFilesAsync(a, [f[2]], f[0], Ct);

        Assert.Equal((0, true, null), (moved.Changed, moved.Cancelled, moved.Undo));
        Assert.Equal(f, lib.In(a));
    }

    [Fact]
    public async Task Random_moves_match_a_list()
    {
        var (lib, a, f) = await Filled(12);
        await using var _ = lib;
        var random = new Random(4);
        var order = f.ToList();
        var steps = new Stack<(IUndoStep Step, List<long> Before)>();
        for (var i = 0; i < 1_500; i++)
        {
            if (random.Next(4) == 0 && steps.TryPop(out var last))
            {
                await FolderLib.Undo(last.Step);
                order = last.Before;
            }
            else
            {
                var some = f.Where(_ => random.Next(4) == 0).OrderBy(_ => random.Next()).ToArray();
                long? before = random.Next(6) == 0 ? null : f[random.Next(f.Length)];
                var target = before is { } b ? order.Skip(order.IndexOf(b)).FirstOrDefault(x => !some.Contains(x)) : 0;
                var next = order.Where(x => !some.Contains(x)).ToList();
                next.InsertRange(target == 0 ? next.Count : next.IndexOf(target), order.Where(some.Contains));

                var moved = await lib.Folders.MoveFilesAsync(a, some, before, Ct);

                Assert.Equal(next.SequenceEqual(order), moved.Undo is null);
                if (moved.Undo is not null) steps.Push((moved.Undo, order));
                order = next;
            }

            Assert.Equal(order, lib.In(a));
            AssertDistinctPositions(lib);
        }

        while (steps.TryPop(out var last))
        {
            await FolderLib.Undo(last.Step);
            Assert.Equal(last.Before, lib.In(a));
        }
    }

    // A, 1, 2, 3, P, B
    [Fact]
    public async Task Undoing_a_move_and_then_a_removal_gives_the_order_of_before()
    {
        var (lib, a, f) = await Filled(6);
        await using var _ = lib;
        var rows = lib.Memberships();
        var removed = await lib.Folders.RemoveFilesAsync(a, f[1..4], null, Ct);
        var moved = await lib.Folders.MoveFilesAsync(a, [f[4]], null, Ct);

        await FolderLib.Undo(moved.Undo);
        await FolderLib.Undo(removed.Undo);

        Assert.Equal(f, lib.In(a));
        Assert.Equal(rows, lib.Memberships());
    }

    [Fact]
    public async Task Undoing_a_removal_under_a_newer_move_puts_the_files_behind_their_neighbour()
    {
        var (lib, a, f) = await Filled(6);
        await using var _ = lib;
        var removed = await lib.Folders.RemoveFilesAsync(a, f[1..4], null, Ct);
        var moved = await lib.Folders.MoveFilesAsync(a, [f[4]], null, Ct);

        await FolderLib.Undo(removed.Undo);
        Assert.Equal([f[0], f[1], f[2], f[3], f[5], f[4]], lib.In(a));
        AssertDistinctPositions(lib);

        await FolderLib.Undo(moved.Undo);   // it came after A when it was moved
        Assert.Equal([f[0], f[4], f[1], f[2], f[3], f[5]], lib.In(a));
        AssertDistinctPositions(lib);
    }

    // The removal is undone in two transactions, and both put their files behind the same neighbour.
    [Fact]
    public async Task A_large_removal_keeps_its_order_behind_the_neighbour()
    {
        var (lib, a, f) = await Filled(6_002);
        await using var _ = lib;
        var removed = await lib.Folders.RemoveFilesAsync(a, f[1..6_001], null, Ct);
        await lib.Folders.MoveFilesAsync(a, [f[6_001]], f[0], Ct);

        await FolderLib.Undo(removed.Undo);

        Assert.Equal([f[6_001], .. f[..6_001]], lib.In(a));
        AssertDistinctPositions(lib);
    }

    [Fact]
    public async Task A_removed_tail_comes_back_before_files_added_since()
    {
        var (lib, a, f) = await Filled(3);
        await using var _ = lib;
        await lib.Folders.RemoveFilesAsync(a, [f[2]], null, Ct);
        var removed = await lib.Folders.RemoveFilesAsync(a, [f[0]], null, Ct);
        await lib.Folders.RemoveFilesAsync(a, [f[1]], null, Ct);
        await lib.Folders.AddFilesAsync(a, [f[2]], null, Ct);   // takes the number f[0] had

        await FolderLib.Undo(removed.Undo);

        Assert.Equal([f[0], f[2]], lib.In(a));
        AssertDistinctPositions(lib);
    }

    [Fact]
    public async Task Undo_of_a_move_when_all_neighbours_are_gone_uses_the_old_place()
    {
        var (lib, a, f) = await Filled(12);
        await using var _ = lib;
        var moved = await lib.Folders.MoveFilesAsync(a, [f[10]], f[0], Ct);
        await lib.Folders.RemoveFilesAsync(a, f[2..10], null, Ct);   // all eight it remembers

        await FolderLib.Undo(moved.Undo);

        Assert.Equal([f[0], f[1], f[10], f[11]], lib.In(a));
    }

    [Fact]
    public async Task Random_adds_removals_moves_and_undos_give_back_every_order()
    {
        var (lib, a, f) = await Filled(12);
        await using var _ = lib;
        var random = new Random(7);
        for (var run = 0; run < 100; run++)
        {
            lib.Execute("DELETE FROM folder_files");
            await lib.Folders.AddFilesAsync(a, f[..8], null, Ct);
            lib.Execute($"UPDATE folder_files SET position = file_id - {f[0] - 1}");   // no gaps: moves renumber
            var steps = new Stack<(IUndoStep Step, List<string> Before)>();
            var trace = new List<string>();
            for (var op = 0; op < 16; op++)
            {
                var before = lib.Memberships();
                var some = f.Where(_ => random.Next(4) == 0).OrderBy(_ => random.Next()).ToArray();
                var kind = random.Next(5);
                IUndoStep? step = null;
                if (kind == 0 && steps.TryPop(out var last))
                {
                    await FolderLib.Undo(last.Step);
                    trace.Add("undo");
                    Assert.True(last.Before.SequenceEqual(lib.Memberships()), $"run {run}: {string.Join("; ", trace)}");
                }
                else if (kind == 1) step = (await lib.Folders.AddFilesAsync(a, some, null, Ct)).Undo;
                else if (kind == 2) step = (await lib.Folders.RemoveFilesAsync(a, some, null, Ct)).Undo;
                else
                {
                    long? target = random.Next(5) == 0 ? null : f[random.Next(f.Length)];
                    step = (await lib.Folders.MoveFilesAsync(a, some, target, Ct)).Undo;
                }

                if (step is null) continue;
                steps.Push((step, before));
                trace.Add($"{kind}");
                AssertDistinctPositions(lib);
            }

            while (steps.TryPop(out var last))
            {
                await FolderLib.Undo(last.Step);
                Assert.True(last.Before.SequenceEqual(lib.Memberships()), $"run {run}: {string.Join("; ", trace)}");
            }
        }
    }
}
