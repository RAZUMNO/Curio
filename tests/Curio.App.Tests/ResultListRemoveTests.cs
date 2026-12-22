using System.Collections.Specialized;
using Curio.App.ViewModels;

namespace Curio.App.Tests;

public class ResultListRemoveTests
{
    private static ResultList List(int count)
    {
        var list = new ResultList();
        list.Append([.. Enumerable.Range(1, count).Select(i => (long)i)]);
        return list;
    }

    private static long[] Shown(ResultList list) => [.. Enumerable.Range(0, list.Count).Select(list.IdAt)];

    [Fact]
    public void Remove_raises_one_event_per_run_from_the_end()
    {
        var list = List(10);
        var events = new List<(NotifyCollectionChangedAction, int, long[])>();
        list.CollectionChanged += (_, e) =>
            events.Add((e.Action, e.OldStartingIndex, [.. (e.OldItems?.Cast<FileTile>() ?? []).Select(t => t.Id)]));

        list.RemoveIds([2, 3, 7, 99]);
        var removals = events.ToArray();

        Assert.Equal([1L, 4, 5, 6, 8, 9, 10], Shown(list));
        Assert.Equal(2, removals.Length);
        Assert.Equal((NotifyCollectionChangedAction.Remove, 6), (events[0].Item1, events[0].Item2));
        Assert.Equal([7L], events[0].Item3);
        Assert.Equal((NotifyCollectionChangedAction.Remove, 1), (events[1].Item1, events[1].Item2));
        Assert.Equal([2L, 3L], events[1].Item3);
        list.Append([11]);
        Assert.Equal([1L, 4, 5, 6, 8, 9, 10, 11], Shown(list));
    }

    [Fact]
    public void Over_a_thousand_removals_raise_one_reset_that_keeps_the_place()
    {
        var list = List(3_000);
        var actions = new List<(NotifyCollectionChangedAction, bool)>();
        list.CollectionChanged += (_, e) => actions.Add((e.Action, list.IsKeepingPlace));

        list.RemoveIds([.. Enumerable.Range(1, 1_001).Select(i => (long)i * 2)]);

        Assert.Equal([(NotifyCollectionChangedAction.Reset, true)], actions);
        Assert.Equal(1_999, list.Count);
        Assert.False(list.IsKeepingPlace);
        list.Reset();
        Assert.False(actions[^1].Item2);
    }

    [Fact]
    public void Replace_keeps_the_tiles_and_the_place()
    {
        var list = List(5);
        var tile = list[2];
        var keeping = false;
        list.CollectionChanged += (_, _) => keeping = list.IsKeepingPlace;

        list.Replace([9, 3, 1]);

        Assert.True(keeping);
        Assert.Equal([9L, 3, 1], Shown(list));
        Assert.Same(tile, list[1]);
    }

    [Fact]
    public void Tiles_nobody_holds_do_not_stay()
    {
        var list = List(20_000);
        Touch(list);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.True(list.MaterializedCount < 100, $"{list.MaterializedCount} tiles are still alive");

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void Touch(ResultList l)
        {
            foreach (var t in l) _ = t.Id;
        }
    }
}
