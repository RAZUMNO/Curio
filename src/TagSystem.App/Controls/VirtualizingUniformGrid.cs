using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace TagSystem.App.Controls;

/// <summary>
/// Virtualizing panel that lays out equally sized cells left-to-right, top-to-bottom.
/// Only rows that intersect the effective viewport (plus <see cref="BufferRows"/> above
/// and below) own a container; containers that scroll out are recycled.
/// Uniform cells make the maths exact: row = index / Columns. Cells stretch so each row
/// fills the available width exactly, keeping the ItemWidth:ItemHeight aspect ratio.
/// As in Avalonia's VirtualizingStackPanel, the focused tile (and the ItemsControl's
/// TabOnceActiveElement) keeps its container while it is outside that range, and a
/// ScrollIntoView target stays realized until the viewport it scrolls to arrives, so
/// keyboard focus and navigation survive scrolling and collection changes.
/// A width change re-flows the rows, so the same scroll offset would show other items; the
/// panel keeps the first item of the top visible row where it was instead.
/// </summary>
public sealed class VirtualizingUniformGrid : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemWidth), 160d, validate: IsPositiveFinite);

    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemHeight), 160d, validate: IsPositiveFinite);

    public static readonly StyledProperty<int> BufferRowsProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, int>(nameof(BufferRows), 2, validate: rows => rows >= 0);

    private readonly Dictionary<int, Control> _realized = new();
    private readonly Dictionary<Control, int> _indexOf = new();
    private readonly Dictionary<Control, object> _recycleKeyOf = new();
    private readonly Dictionary<object, Stack<Control>> _pools = new();
    private readonly List<int> _scratch = new();
    private readonly List<(int OldIndex, int NewIndex, Control Container)> _moved = new();
    private Rect _viewport;
    private int _columns = 1;
    private double _cellWidth;
    private double _cellHeight;
    private int _firstIndex;
    private int _lastIndex = -1;
    private int _scrollToIndex = -1;
    private double _layoutWidth = double.NaN;
    private (int Index, double Fraction)? _anchor;
    private (int Index, double Fraction, double Top)? _settled;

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

    /// <summary>
    /// Number of items that currently own a container: the visible rows plus the buffer, and
    /// the focused tile or a pending ScrollIntoView target when they lie outside those rows.
    /// </summary>
    public int RealizedCount => _realized.Count;

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var count = items.Count;
        var width = double.IsFinite(availableSize.Width) ? availableSize.Width : ItemWidth * 4;
        if (width != _layoutWidth)
        {
            if (!double.IsNaN(_layoutWidth))
            {
                AnchorTopRow(count);                                // still the old layout here
            }

            _layoutWidth = width;
        }

        _columns = Math.Max(1, (int)(width / ItemWidth));
        _cellWidth = width / _columns;
        _cellHeight = ItemHeight * (_cellWidth / ItemWidth);
        var rows = (count + _columns - 1) / _columns;

        var (first, last) = ComputeRange(count, availableSize);
        _firstIndex = first;
        _lastIndex = last;

        // Containers outside the range are recycled, except the focused tile, the tile where
        // Tab re-enters the ItemsControl (its TabOnceActiveElement) and a pending ScrollIntoView
        // target: recycling those would drop keyboard focus or hand it to a reused container.
        var focused = IndexOfTileContaining(FocusManager?.GetFocusedElement());
        var tabOnce = IndexOfTileContaining(ItemsControl is { } owner ? KeyboardNavigation.GetTabOnceActiveElement(owner) : null);
        _scratch.Clear();
        foreach (var index in _realized.Keys)
        {
            if ((index < first || index > last) && index != focused && index != tabOnce && index != _scrollToIndex)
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

        ClearAnchor();                                              // an explicit scroll wins over keeping the top row
        _settled = null;
        var container = GetOrRealize(items[index], index);
        if (index < _firstIndex || index > _lastIndex)
        {
            // A measure pass with the old viewport would recycle the target before the
            // scroll lands; keep it until OnEffectiveViewportChanged reports the new viewport.
            _scrollToIndex = index;
        }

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

    protected override void OnItemsControlChanged(ItemsControl? oldValue)
    {
        base.OnItemsControlChanged(oldValue);

        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnItemsControlPropertyChanged;
        }

        if (ItemsControl is { } owner)
        {
            owner.PropertyChanged += OnItemsControlPropertyChanged;
        }
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);

        // Containers follow their items: shift the indices of realized containers and recycle
        // only those whose item was removed or replaced, so the focused tile keeps its
        // container. Measure then realizes or recycles to match the visible range.
        _moved.Clear();
        foreach (var (index, container) in _realized)
        {
            var newIndex = IndexAfter(e, index);
            if (newIndex != index)
            {
                _moved.Add((index, newIndex, container));
            }
        }

        foreach (var (oldIndex, _, container) in _moved)
        {
            _realized.Remove(oldIndex);
            _indexOf.Remove(container);
        }

        var generator = ItemContainerGenerator!;
        foreach (var (oldIndex, newIndex, container) in _moved)
        {
            if (newIndex < 0)
            {
                RecycleContainer(container);
            }
            else
            {
                _realized[newIndex] = container;
                _indexOf[container] = newIndex;
                generator.ItemContainerIndexChanged(container, oldIndex, newIndex);
            }
        }

        if (_scrollToIndex >= 0)
        {
            _scrollToIndex = IndexAfter(e, _scrollToIndex);
        }

        _settled = null;                                            // the top row changed: anchor afresh on the next resize
        if (_anchor is { } anchor)
        {
            var index = Math.Min(AnchorIndexAfter(e, anchor.Index), items.Count - 1);
            if (index < 0)
            {
                ClearAnchor();
            }
            else
            {
                _anchor = (index, anchor.Fraction);
            }
        }

        InvalidateMeasure();
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;

    /// <summary>Where the item at <paramref name="index"/> sits after the change; -1 if it is gone.</summary>
    private static int IndexAfter(NotifyCollectionChangedEventArgs e, int index)
    {
        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                return index >= e.NewStartingIndex ? index + e.NewItems!.Count : index;
            case NotifyCollectionChangedAction.Remove:
                return RemovedIndex(index, e.OldStartingIndex, e.OldItems!.Count);
            case NotifyCollectionChangedAction.Replace:
                return index >= e.OldStartingIndex && index < e.OldStartingIndex + e.OldItems!.Count ? -1 : index;
            case NotifyCollectionChangedAction.Move when e.OldStartingIndex >= 0:
                var count = e.OldItems!.Count;
                if (index >= e.OldStartingIndex && index < e.OldStartingIndex + count)
                {
                    return e.NewStartingIndex + (index - e.OldStartingIndex);
                }

                var remaining = RemovedIndex(index, e.OldStartingIndex, count);
                return remaining >= e.NewStartingIndex ? remaining + count : remaining;
            default:
                return -1;                                          // Reset (or a Move without indices)
        }
    }

    /// <summary>
    /// Where an anchor on <paramref name="index"/> goes after the change: with its item, or to
    /// the item that takes the place of a removed or replaced one; -1 on Reset.
    /// </summary>
    private static int AnchorIndexAfter(NotifyCollectionChangedEventArgs e, int index) => e.Action switch
    {
        NotifyCollectionChangedAction.Replace => index,
        NotifyCollectionChangedAction.Remove when index >= e.OldStartingIndex && index < e.OldStartingIndex + e.OldItems!.Count => e.OldStartingIndex,
        _ => IndexAfter(e, index),
    };

    private static int RemovedIndex(int index, int start, int count) =>
        index < start ? index : index < start + count ? -1 : index - count;

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        if (e.EffectiveViewport != _viewport)
        {
            _viewport = e.EffectiveViewport;
            _scrollToIndex = -1;
            InvalidateMeasure();
        }

        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) > 1)
        {
            _settled = null;                                        // scrolled since: anchor afresh on the next resize
        }
    }

    /// <summary>
    /// Called from measure when the width changed, before the new layout is computed: remember
    /// the first item of the top visible row and the fraction of that row scrolled past, for
    /// <see cref="ScrollToAnchor"/>. While the view has not moved since the last correction,
    /// keep that correction's anchor: re-anchoring on the first item of whichever row the
    /// anchor landed in would drift up to a row per column change during a drag. A sliver of
    /// at most a pixel of the row above (layout rounding) does not count as visible.
    /// </summary>
    private void AnchorTopRow(int count)
    {
        if (_anchor is not null || count == 0 || _cellHeight <= 0 || _viewport.Height <= 0)
        {
            return;                                                 // already anchored (repeated measure)
        }

        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) <= 1)
        {
            _anchor = (Math.Min(settled.Index, count - 1), settled.Fraction);
        }
        else if (_viewport.Top > 0)
        {
            var row = Math.Floor((_viewport.Top + 1) / _cellHeight);
            _anchor = ((int)Math.Min(count - 1, row * _columns), (_viewport.Top / _cellHeight) - row);
        }
        else
        {
            return;                                                 // at the top: stays at the top
        }

        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Top of the viewport that puts the anchored row where it was, in the current layout.</summary>
    private double AnchorTop(int index, double fraction) => ((index / _columns) + fraction) * _cellHeight;

    /// <summary>
    /// Scrolls the anchored row back into place once a layout pass has arranged this panel at
    /// the width it was measured with (within a pixel, for layout rounding). Until then the
    /// ScrollViewer's extent, and so the largest offset it accepts, is the old one: the
    /// effective viewport changes mid-pass, and when the window size is set from code, arrange
    /// still uses the old size until the platform resize arrives. The offset moves relative to
    /// the current viewport, so an offset the ScrollViewer clamped meanwhile is accounted for.
    /// </summary>
    private void ScrollToAnchor()
    {
        if (_anchor is not { } anchor || Math.Abs(Bounds.Width - _layoutWidth) > 1)
        {
            return;
        }

        ClearAnchor();
        var top = AnchorTop(anchor.Index, anchor.Fraction);
        if (Math.Abs(top - _viewport.Top) > 0.5 && this.FindAncestorOfType<ScrollViewer>() is { } scroll)
        {
            // Clamp to the scrollable range here: the ScrollViewer coerces an offset beyond it
            // but keeps the requested value, and re-applies that when the extent grows later.
            // Record the top the scroll reached right away, so a width change measured before
            // the next arrange anchors from there.
            var before = scroll.Offset.Y;
            var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
            scroll.SetCurrentValue(ScrollViewer.OffsetProperty, scroll.Offset.WithY(Math.Clamp(before + top - _viewport.Top, 0, max)));
            _viewport = _viewport.WithY(_viewport.Top + scroll.Offset.Y - before);
            InvalidateMeasure();
        }

        // Keep the anchor for the next width change only if it is really at the top: when the
        // ScrollViewer clamped the scroll (the list now fits, or the anchor's row cannot reach
        // the top near the end), the top row is another one, and the next resize anchors on it.
        _settled = Math.Abs(_viewport.Top - top) <= 1 ? (anchor.Index, anchor.Fraction, _viewport.Top) : null;
    }

    private void ClearAnchor()
    {
        _anchor = null;
        LayoutUpdated -= OnLayoutUpdated;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => ScrollToAnchor();

    private void OnItemsControlPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // The TabOnceActiveElement moved away from a container kept outside the visible
        // range: let the next measure recycle it unless keyboard focus is still on it.
        if (e.Property == KeyboardNavigation.TabOnceActiveElementProperty &&
            IndexOfTileContaining(e.OldValue) is var index and >= 0 &&
            (index < _firstIndex || index > _lastIndex))
        {
            InvalidateMeasure();
        }
    }

    private IFocusManager? FocusManager => TopLevel.GetTopLevel(this)?.FocusManager;

    /// <summary>Index of the realized container that is or contains <paramref name="element"/>; -1 if none.</summary>
    private int IndexOfTileContaining(object? element)
    {
        var visual = element as Visual;
        while (visual is not null && visual.GetVisualParent() != this)
        {
            visual = visual.GetVisualParent();
        }

        return visual is Control container && _indexOf.TryGetValue(container, out var index) ? index : -1;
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

        if (generator.NeedsContainer(item, index, out var recycleKey))
        {
            if (recycleKey is not null && _pools.TryGetValue(recycleKey, out var pool) && pool.Count > 0)
            {
                container = pool.Pop();
                container.SetCurrentValue(Visual.IsVisibleProperty, true);
            }
            else
            {
                container = generator.CreateContainer(item, index, recycleKey);
                AddInternalChild(container);
            }

            // A null recycle key means the container cannot be recycled: Recycle removes it.
            if (recycleKey is not null)
            {
                _recycleKeyOf[container] = recycleKey;
            }

            generator.PrepareItemContainer(container, item, index);
        }
        else
        {
            // The item is its own container (e.g. a Control placed in Items).
            container = (Control)item!;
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
        RecycleContainer(container);
    }

    private void RecycleContainer(Control container)
    {
        ItemContainerGenerator!.ClearItemContainer(container);

        if (_recycleKeyOf.Remove(container, out var key))
        {
            if (!_pools.TryGetValue(key, out var pool))
            {
                _pools[key] = pool = new Stack<Control>();
            }

            container.SetCurrentValue(Visual.IsVisibleProperty, false);
            pool.Push(container);
        }
        else
        {
            RemoveInternalChild(container);
        }
    }
}
