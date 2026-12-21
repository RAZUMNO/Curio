using System.Collections;
using System.Collections.Specialized;
using Avalonia.Headless.XUnit;
using Curio.App.ViewModels;

namespace Curio.App.Tests;

public class ResultListTests
{
    private static long[] Ids(long from, int count) => [.. Enumerable.Range(0, count).Select(i => from + i)];

    private static List<NotifyCollectionChangedEventArgs> Events(ResultList list)
    {
        var events = new List<NotifyCollectionChangedEventArgs>();
        list.CollectionChanged += (_, e) => events.Add(e);
        return events;
    }

    [Fact]
    public void Reset_then_append_raises_events_in_order()
    {
        var list = new ResultList();
        list.Append(Ids(1, 3));
        var events = Events(list);

        list.Reset();
        list.Append(Ids(10, 2));
        list.Append([]);

        Assert.Equal([NotifyCollectionChangedAction.Reset, NotifyCollectionChangedAction.Add], events.Select(e => e.Action));
        Assert.Equal(2, list.Count);
        Assert.Equal([10L, 11L], list.Select(t => t.Id));
    }

    [Fact]
    public void Same_tile_instance_for_same_id()
    {
        var list = new ResultList();
        list.Append(Ids(5, 3));

        var tile = list[1];

        Assert.Equal(6, tile.Id);
        Assert.Same(tile, list[1]);
        Assert.Same(tile, ((IList)list)[1]);
        Assert.Equal(1, ((IList)list).IndexOf(tile));
        Assert.True(((IList)list).Contains(tile));
        Assert.Equal(1, list.MaterializedCount);
        list.Reset();
        list.Append(Ids(5, 3));
        Assert.NotSame(tile, list[1]);
        Assert.Throws<ArgumentOutOfRangeException>(() => list[3]);
    }

    [Fact]
    public void Append_event_has_start_index()
    {
        var list = new ResultList();
        var events = Events(list);

        list.Append(Ids(1, 700));
        list.Append(Ids(701, 5_000));

        Assert.Equal(700, events[1].NewStartingIndex);
        Assert.Equal(5_000, events[1].NewItems!.Count);
        Assert.Equal(701, ((FileTile)events[1].NewItems![0]!).Id);
        Assert.Equal(5_700, list.Count);
        Assert.Equal(5_700, list.IdAt(5_699));
        Assert.Equal(1, list.IdAt(0));
    }

    [AvaloniaFact]
    public void A_bound_grid_does_not_materialize_every_appended_tile()
    {
        var list = new ResultList();
        var grid = FileGrid.Show(list);
        try
        {
            list.Append(Ids(1, 512));
            list.Append(Ids(513, 100_000));
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();

            Assert.True(grid.Panel.RealizedCount is > 0 and < 500);
            Assert.True(list.MaterializedCount < 500, $"{list.MaterializedCount} tiles were made");
        }
        finally
        {
            grid.Window.Close();
        }
    }
}
