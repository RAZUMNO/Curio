using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;

namespace TagSystem.App.Controls;

/// <summary>
/// Virtualizing panel that lays out equally sized cells left-to-right, top-to-bottom.
/// Only rows that intersect the effective viewport (plus <see cref="BufferRows"/> above
/// and below) own a container; containers that scroll out are recycled.
/// Uniform cells make the maths exact: row = index / Columns. Cells stretch so each row
/// fills the available width exactly, keeping the ItemWidth:ItemHeight aspect ratio.
/// </summary>
public sealed class VirtualizingUniformGrid : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemWidth), 160d);

    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemHeight), 160d);

    public static readonly StyledProperty<int> BufferRowsProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, int>(nameof(BufferRows), 2);

    private static readonly object s_noRecycleKey = new();

    private readonly Dictionary<int, Control> _realized = new();
    private readonly Dictionary<Control, int> _indexOf = new();
    private readonly Dictionary<Control, object> _recycleKeyOf = new();
    private readonly Dictionary<object, Stack<Control>> _pools = new();
    private readonly List<int> _scratch = new();
    private Rect _viewport;
    private int _columns = 1;
    private double _cellWidth;
    private double _cellHeight;

    static VirtualizingUniformGrid()
    {
        AffectsMeasure<VirtualizingUniformGrid>(ItemWidthProperty, ItemHeightProperty, BufferRowsProperty);
    }

    public VirtualizingUniformGrid()
    {
        EffectiveViewportChanged += OnEffectiveViewportChanged;
    }

    public double ItemWidth
    {
        get => GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    public int BufferRows
    {
        get => GetValue(BufferRowsProperty);
        set => SetValue(BufferRowsProperty, value);
    }

    /// <summary>Number of columns computed by the last measure pass.</summary>
    public int Columns => _columns;

    /// <summary>Actual cell size after stretching, from the last measure pass.</summary>
    public Size CellSize => new(_cellWidth, _cellHeight);

    /// <summary>Number of items that currently own a visible container.</summary>
    public int RealizedCount => _realized.Count;

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var count = items.Count;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : ItemWidth * 4;
        _columns = Math.Max(1, (int)(width / ItemWidth));
        _cellWidth = width / _columns;
        _cellHeight = ItemHeight * (_cellWidth / ItemWidth);
        var rows = (count + _columns - 1) / _columns;

        var (first, last) = ComputeRange(count, availableSize);

        _scratch.Clear();
        foreach (var index in _realized.Keys)
        {
            if (index < first || index > last)
            {
                _scratch.Add(index);
            }
        }

        foreach (var index in _scratch)
        {
            Recycle(index);
        }

        var cell = new Size(_cellWidth, _cellHeight);
        for (var i = first; i <= last; i++)
        {
            GetOrRealize(items[i], i).Measure(cell);
        }

        return new Size(_columns * _cellWidth, rows * _cellHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (index, container) in _realized)
        {
            container.Arrange(CellRect(index));
        }

        return finalSize;
    }

    protected override Control? ContainerFromIndex(int index) =>
        _realized.TryGetValue(index, out var container) ? container : null;

    protected override int IndexFromContainer(Control container) =>
        _indexOf.TryGetValue(container, out var index) ? index : -1;

    protected override IEnumerable<Control>? GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count)
        {
            return null;
        }

        var container = GetOrRealize(items[index], index);
        container.Measure(new Size(_cellWidth, _cellHeight));
        container.Arrange(CellRect(index));
        container.BringIntoView();
        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        if (count == 0)
        {
            return null;
        }

        var current = from is Control c ? IndexFromContainer(c) : -1;
        var pageItems = Math.Max(1, (int)(_viewport.Height / _cellHeight)) * _columns;
        var target = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Left => current - 1,
            NavigationDirection.Right or NavigationDirection.Next => current + 1,
            NavigationDirection.Previous => current - 1,
            NavigationDirection.Up => current - _columns,
            NavigationDirection.Down => current + _columns,
            NavigationDirection.PageUp => current - pageItems,
            NavigationDirection.PageDown => current + pageItems,
            _ => -1,
        };

        if (current < 0)
        {
            target = 0;
        }

        target = wrap ? ((target % count) + count) % count : Math.Clamp(target, 0, count - 1);
        return ScrollIntoView(target);
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);

        // Indices shift on insert/remove/move/reset; recycling everything keeps the
        // index maps correct. Measure re-realizes only the visible range.
        _scratch.Clear();
        _scratch.AddRange(_realized.Keys);
        foreach (var index in _scratch)
        {
            Recycle(index);
        }

        InvalidateMeasure();
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport != _viewport)
        {
            _viewport = e.EffectiveViewport;
            InvalidateMeasure();
        }
    }

    private (int First, int Last) ComputeRange(int count, Size availableSize)
    {
        if (count == 0)
        {
            return (0, -1);
        }

        var viewport = _viewport;
        if (viewport.Width <= 0 || viewport.Height <= 0)
        {
            // Before the first viewport notification, assume one screen from the top.
            var height = double.IsFinite(availableSize.Height) ? availableSize.Height : _cellHeight * 4;
            viewport = new Rect(0, 0, _columns * _cellWidth, height);
        }

        var rows = (count + _columns - 1) / _columns;
        var firstRow = Math.Max(0, (int)Math.Floor(viewport.Top / _cellHeight) - BufferRows);
        var lastRow = Math.Min(rows - 1, (int)Math.Ceiling(viewport.Bottom / _cellHeight) - 1 + BufferRows);
        if (lastRow < firstRow)
        {
            return (0, -1);
        }

        return (firstRow * _columns, Math.Min(count - 1, ((lastRow + 1) * _columns) - 1));
    }

    private Rect CellRect(int index) =>
        new((index % _columns) * _cellWidth, (index / _columns) * _cellHeight, _cellWidth, _cellHeight);

    private Control GetOrRealize(object? item, int index)
    {
        if (_realized.TryGetValue(index, out var existing))
        {
            return existing;
        }

        var generator = ItemContainerGenerator!;
        Control container;
        object key;

        if (generator.NeedsContainer(item, index, out var recycleKey))
        {
            key = recycleKey ?? s_noRecycleKey;
            if (_pools.TryGetValue(key, out var pool) && pool.Count > 0)
            {
                container = pool.Pop();
                container.IsVisible = true;
            }
            else
            {
                container = generator.CreateContainer(item, index, recycleKey);
                AddInternalChild(container);
            }

            _recycleKeyOf[container] = key;
            generator.PrepareItemContainer(container, item, index);
        }
        else
        {
            // The item is its own container (e.g. a Control placed in Items).
            container = (Control)item!;
            key = s_noRecycleKey;
            generator.PrepareItemContainer(container, item, index);
            AddInternalChild(container);
        }

        _realized[index] = container;
        _indexOf[container] = index;
        generator.ItemContainerPrepared(container, item, index);
        return container;
    }

    private void Recycle(int index)
    {
        var container = _realized[index];
        _realized.Remove(index);
        _indexOf.Remove(container);
        ItemContainerGenerator!.ClearItemContainer(container);

        if (_recycleKeyOf.Remove(container, out var key))
        {
            if (!_pools.TryGetValue(key, out var pool))
            {
                _pools[key] = pool = new Stack<Control>();
            }

            container.IsVisible = false;
            pool.Push(container);
        }
        else
        {
            RemoveInternalChild(container);
        }
    }
}
