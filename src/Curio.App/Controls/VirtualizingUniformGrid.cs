using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;

namespace Curio.App.Controls;

/// <summary>
/// Virtualizing panel that lays out equally sized cells left-to-right, top-to-bottom.
/// Only rows that intersect the effective viewport (plus <see cref="BufferRows"/> above
/// and below) own a container; containers that scroll out are recycled.
/// Uniform cells make the maths exact: row = index / Columns. Cells stretch so each row
/// fills the available width exactly, keeping the ItemWidth:ItemHeight aspect ratio
/// (or the height, with <see cref="FixedHeight"/>). Their left edges stand on whole device
/// pixels, so that at any scaling the gaps between the cells' contents are all alike and the
/// widths differ by a pixel at most.
/// As in Avalonia's VirtualizingStackPanel, the focused tile (and the ItemsControl's
/// TabOnceActiveElement) keeps its container while it is outside that range, and a
/// ScrollIntoView target stays realized until the viewport it scrolls to arrives, so
/// keyboard focus and navigation survive scrolling and collection changes.
/// A layout change (the width or the tile size) re-flows the rows, so the same scroll offset
/// would show other items. The panel keeps the user's place instead: at the top it stays at
/// the top, with the last row fully visible it stays at the very end, and otherwise the
/// top-left tile (the first tile of the first row at least half on screen) gets its row at
/// the top of the viewport.
/// A height change re-flows nothing; at the very end (or with a place remembered from a
/// resize the user has not scrolled away from) the panel keeps that place too.
/// </summary>
public sealed class VirtualizingUniformGrid : VirtualizingPanel
{
    public static readonly StyledProperty<double> ItemWidthProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemWidth), 160d, validate: IsPositiveFinite);

    public static readonly StyledProperty<double> ItemHeightProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, double>(nameof(ItemHeight), 160d, validate: IsPositiveFinite);

    public static readonly StyledProperty<int> BufferRowsProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, int>(nameof(BufferRows), 2, validate: rows => rows >= 0);

    public static readonly StyledProperty<bool> FixedHeightProperty =
        AvaloniaProperty.Register<VirtualizingUniformGrid, bool>(nameof(FixedHeight));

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
    private double _scale = 1;
    private int _firstIndex;
    private int _lastIndex = -1;
    private int _scrollToIndex = -1;
    private double _layoutWidth = double.NaN;
    private Size _layoutItemSize;
    private Place? _anchor;
    private (Place Place, double Top)? _settled;
    private Size _measuredSize;

    static VirtualizingUniformGrid()
    {
        AffectsMeasure<VirtualizingUniformGrid>(ItemWidthProperty, ItemHeightProperty, BufferRowsProperty,
            FixedHeightProperty);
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

    /// <summary>A row stays <see cref="ItemHeight"/> high while its cells stretch sideways.</summary>
    public bool FixedHeight
    {
        get => GetValue(FixedHeightProperty);
        set => SetValue(FixedHeightProperty, value);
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
        var itemSize = new Size(ItemWidth, ItemHeight);
        if (width != _layoutWidth || itemSize != _layoutItemSize)
        {
            if (!double.IsNaN(_layoutWidth))
            {
                KeepPlace(count, reflow: true);                     // still the old layout here
            }

            _layoutWidth = width;
            _layoutItemSize = itemSize;
        }

        _columns = Math.Max(1, (int)(width / ItemWidth));
        _cellWidth = width / _columns;
        _scale = LayoutHelper.GetLayoutScale(this);
        _cellHeight = FixedHeight ? Math.Round(ItemHeight * _scale) / _scale : ItemHeight * (_cellWidth / ItemWidth);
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

        for (var i = first; i <= last; i++)
        {
            GetOrRealize(items[i], i).Measure(CellRect(i).Size);
        }

        // A measure alone does not arrange again. When the width changes but layout rounding
        // gives the controls above this panel the same arranged size as before (at 175%, two
        // window widths a pixel apart can), Avalonia skips their arrange: the ScrollViewer would
        // keep the old extent, and this panel its old tile positions. Re-arrange from the
        // ScrollContentPresenter, which turns the desired size into the extent.
        var size = new Size(_columns * _cellWidth, rows * _cellHeight);
        if (size != _measuredSize)
        {
            _measuredSize = size;
            this.FindAncestorOfType<ScrollContentPresenter>()?.InvalidateArrange();
        }

        return size;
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

        ClearAnchor();                                              // an explicit scroll wins over keeping the place
        _settled = null;
        var container = GetOrRealize(items[index], index);
        if (index < _firstIndex || index > _lastIndex)
        {
            // A measure pass with the old viewport would recycle the target before the
            // scroll lands; keep it until OnEffectiveViewportChanged reports the new viewport.
            _scrollToIndex = index;
        }

        container.Measure(CellRect(index).Size);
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

        // The remembered place outlives a change after its tile (downloads appended during a
        // drag) but not one that moves, removes or replaces the tile: what is on screen moved,
        // so the next change decides afresh. "End" outlives everything but a Reset.
        var reset = e.Action == NotifyCollectionChangedAction.Reset;
        if (_settled is { } settled && (reset || (!settled.Place.AtEnd && IndexAfter(e, settled.Place.Index) != settled.Place.Index)))
        {
            _settled = null;
        }

        if (_anchor is { } anchor && (reset || !anchor.AtEnd))
        {
            var index = reset ? -1 : Math.Min(AnchorIndexAfter(e, anchor.Index), items.Count - 1);
            if (index < 0)
            {
                ClearAnchor();
            }
            else
            {
                _anchor = Place.Tile(index);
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
        var viewport = e.EffectiveViewport;
        if (viewport != _viewport)
        {
            // A height change re-flows nothing, but at the end (or with a place remembered) the
            // view should stay there: decide from the old viewport now, before the offset the
            // ScrollViewer lowers for a taller window shows up as a scroll below. A height of 0
            // (before the first layout, or a host collapsed to nothing) is ignored.
            if (viewport.Height != _viewport.Height && viewport.Height > 0 && _viewport.Height > 0)
            {
                KeepPlace(Items.Count, reflow: false);
            }

            _viewport = viewport;
            _scrollToIndex = -1;
            InvalidateMeasure();
        }

        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) > 1)
        {
            _settled = null;                                        // scrolled since: decide afresh on the next change
        }
    }

    /// <summary>
    /// Called when the layout is about to change (from measure, <paramref name="reflow"/> true:
    /// width or tile size) or the viewport height is about to change (from the effective
    /// viewport change, <paramref name="reflow"/> false), before either takes effect: decide
    /// where to keep the view, for <see cref="ApplyPlace"/>. At the top the view stays at the
    /// top on its own; that includes a list that fits entirely, so the top wins over the end.
    /// With the last row fully visible, it stays at the very end. Otherwise, on a re-flow, the
    /// top-left tile, the first tile of the first row with at least half its height on
    /// screen, gets its row at the top; a height change moves no row, so it keeps the offset.
    /// While the view has not moved since the last correction, that correction's place is
    /// kept: deciding afresh at every step of a drag would drift by up to a row per column change.
    /// </summary>
    private void KeepPlace(int count, bool reflow)
    {
        if (_anchor is not null || count == 0 || _cellHeight <= 0 || _viewport.Height <= 0)
        {
            return;                                                 // already pending, or nothing to keep
        }

        var rows = (count + _columns - 1) / _columns;
        if (_settled is { } settled && Math.Abs(_viewport.Top - settled.Top) <= 1)
        {
            _anchor = settled.Place.AtEnd ? Place.End : Place.Tile(Math.Min(settled.Place.Index, count - 1));
        }
        else if (_viewport.Top <= 1)
        {
            return;                                                 // at the top: stays at the top
        }
        else if (_viewport.Bottom >= (rows * _cellHeight) - 1)
        {
            _anchor = Place.End;
        }
        else if (!reflow)
        {
            return;                                                 // a height change moves no row: nothing to correct
        }
        else
        {
            var row = Math.Min(Math.Ceiling((_viewport.Top / _cellHeight) - 0.5), rows - 1);
            _anchor = Place.Tile((int)row * _columns);
        }

        LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>Top of the row that holds the tile at <paramref name="index"/>, in the current layout.</summary>
    private double RowTop(int index) => (index / _columns) * _cellHeight;

    /// <summary>
    /// Scrolls to the pending place once a layout pass has arranged this panel at the width
    /// it was measured with (within a pixel, for layout rounding). Until then the
    /// ScrollViewer's extent, and so the largest offset it accepts, is the old one: the
    /// effective viewport changes mid-pass, and when the window size is set from code, arrange
    /// still uses the old size until the platform resize arrives. A panel 0 wide (a column
    /// dragged narrower than the padding) has no rows, so the place waits for a width that has.
    /// The offset moves relative to the current viewport, so an offset the ScrollViewer
    /// clamped meanwhile is accounted for.
    /// </summary>
    private void ApplyPlace()
    {
        if (_anchor is not { } place || _cellHeight <= 0 || Math.Abs(Bounds.Width - _layoutWidth) > 1)
        {
            return;                                                 // not laid out yet, or 0 wide: no rows to place
        }

        ClearAnchor();
        if (this.FindAncestorOfType<ScrollViewer>() is not { } scroll)
        {
            return;
        }

        // Clamp to the scrollable range here: the ScrollViewer coerces an offset beyond it but
        // keeps the requested value, and re-applies that when the extent grows later. Record
        // the top the scroll reached right away, so a change measured before the next arrange
        // decides from there.
        var before = scroll.Offset.Y;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var target = place.AtEnd ? max : before + RowTop(place.Index) - _viewport.Top;
        var offset = Math.Clamp(target, 0, max);
        if (Math.Abs(offset - before) > 0.5)
        {
            scroll.SetCurrentValue(ScrollViewer.OffsetProperty, scroll.Offset.WithY(offset));
            _viewport = _viewport.WithY(_viewport.Top + scroll.Offset.Y - before);
            InvalidateMeasure();

            // Lay out at the new offset now, not in a queued pass. On Windows a resize lays out
            // inside WM_SIZE and the WM_PAINT that follows renders without running queued
            // layout, so a queued pass would show one frame of the old offset in the new layout
            // (the flicker of every drag step away from the top). This runs inside LayoutUpdated
            // and the nested pass raises it again: ClearAnchor above has already unsubscribed,
            // so keep it before this call.
            UpdateLayout();
        }

        // Remember the place with the top the view actually reached, even when the ScrollViewer
        // clamped it (the list now fits, or the tile's row cannot reach the top near the end):
        // the next change, if the user has not scrolled meanwhile, goes back to the same place.
        _settled = (place, _viewport.Top);
    }

    private void ClearAnchor()
    {
        _anchor = null;
        LayoutUpdated -= OnLayoutUpdated;
    }

    private void OnLayoutUpdated(object? sender, EventArgs e) => ApplyPlace();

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

    private Rect CellRect(int index)
    {
        var column = index % _columns;
        var left = DevicePixel(column * _cellWidth);
        return new Rect(left, (index / _columns) * _cellHeight, DevicePixel((column + 1) * _cellWidth) - left, _cellHeight);
    }

    private double DevicePixel(double x) => Math.Floor((x * _scale) + 0.001) / _scale;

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

    /// <summary>
    /// Where a layout change keeps the view: the row of the tile at <see cref="Index"/> at the
    /// top of the viewport, or (<see cref="AtEnd"/>) the very end of the list.
    /// </summary>
    private readonly record struct Place(bool AtEnd, int Index)
    {
        public static Place End => new(true, -1);

        public static Place Tile(int index) => new(false, index);
    }
}
