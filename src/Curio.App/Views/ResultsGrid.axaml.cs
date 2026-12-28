using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>Tiles being dragged (in-process): the files as they were when the button went down.</summary>
public sealed record DraggedFiles(IReadOnlyList<long> Ids);

/// <summary>
/// The grid of search results. A new search (a <c>Reset</c> of the items) scrolls to the top, so that no earlier position
/// (the End, for one) is applied to the new result; removals and readings in place keep the scroll position. The containers
/// tell the tile loader which tiles are on screen. Del moves the selection to the Trash, or in the Trash asks to delete it
/// for good. A archives it and Shift+A returns it to the Inbox (once per press: a held key does nothing more). A click
/// beside the tiles and Esc clear the selection. The first layout tells the
/// view-model the grid was painted.
/// </summary>
public partial class ResultsGrid : UserControl
{
    // What each container was realized with: the container may have let go of its data context by the time it is cleared.
    private readonly Dictionary<Control, FileTile> _shown = [];
    private HashSet<FileTile> _inView = new(ReferenceEqualityComparer.Instance);   // what the player was told is in view
    private HashSet<FileTile> _nowInView = new(ReferenceEqualityComparer.Instance);
    private GridViewModel? _grid;
    private TopLevel? _topLevel;
    private bool _archiveKeyDown;   // A went down and no key-up was seen: a further key-down is the key repeating

    /// <summary>A drag of tiles that began here is over, however it ended.</summary>
    internal static readonly RoutedEvent<RoutedEventArgs> TileDragEndedEvent =
        RoutedEvent.Register<ResultsGrid, RoutedEventArgs>("TileDragEnded", RoutingStrategies.Bubble);

    public ResultsGrid()
    {
        InitializeComponent();
        StartTileDrag();
        Tiles.LayoutUpdated += OnFirstLayout;
        Tiles.LayoutUpdated += (_, _) => UpdateInView();
        Tiles.ContainerPrepared += OnContainerPrepared;
        Tiles.ContainerClearing += OnContainerClearing;
        Tiles.SizeChanged += (_, _) => UpdateTileSize();
        Tiles.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
        Tiles.KeyDown += OnKeyDown;
        Tiles.AddHandler(PointerPressedEvent, OnEmptySpacePressed, RoutingStrategies.Bubble);
        // Also the A that the list itself takes (Ctrl+A): what repeats of it is not a new press.
        Tiles.AddHandler(KeyDownEvent, OnAnyKeyDown, RoutingStrategies.Bubble, handledEventsToo: true);
        Tiles.ContextMenu!.Opening += OnMenuOpening;
    }

    // Decided as the menu opens: what a tile is may have been read after it was selected.
    private void OnMenuOpening(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        foreach (var item in Tiles.ContextMenu!.Items.OfType<MenuItem>())
        {
            if (item.Name == "MakeThumbnailMenuItem") item.IsVisible = _grid?.CanMakeThumbnail == true;
        }
    }

    // A screen with another scaling changes a tile's size in pixels without any change of layout.
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null) _topLevel.ScalingChanged += OnScalingChanged;
        if (_topLevel is Window window)
        {
            window.PropertyChanged += OnWindowChanged;
            window.Activated += OnWindowActivated;
        }

        // On the window: with the tile gone the focus may be nowhere, and the key-up never passes through the grid.
        _topLevel?.AddHandler(KeyUpEvent, OnWindowKeyUp, RoutingStrategies.Bubble, handledEventsToo: true);
        _topLevel?.AddHandler(GotFocusEvent, OnWindowGotFocus, RoutingStrategies.Bubble, handledEventsToo: true);
        if (_topLevel is Window shown) shown.Deactivated += OnWindowDeactivated;
        UpdateTileSize();
        FollowWindow();
    }

    private void OnWindowKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.A) _archiveKeyDown = false;
    }

    // The focus went to something that is neither in the grid nor around it.
    private void OnWindowGotFocus(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Visual focused && !ReferenceEquals(focused, Tiles) && !Tiles.IsVisualAncestorOf(focused)
            && !focused.IsVisualAncestorOf(Tiles))
        {
            _archiveKeyDown = false;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e) => _archiveKeyDown = false;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_topLevel is not null) _topLevel.ScalingChanged -= OnScalingChanged;
        if (_topLevel is Window window)
        {
            window.PropertyChanged -= OnWindowChanged;
            window.Activated -= OnWindowActivated;
        }

        _topLevel?.RemoveHandler(KeyUpEvent, OnWindowKeyUp);
        _topLevel?.RemoveHandler(GotFocusEvent, OnWindowGotFocus);
        if (_topLevel is Window shown) shown.Deactivated -= OnWindowDeactivated;
        _topLevel = null;
        _archiveKeyDown = false;
        EdgeScroll.Stop();
        HideAll();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnScalingChanged(object? sender, EventArgs e) => UpdateTileSize();

    private void OnWindowChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty) FollowWindow();
    }

    // Windows' "Animation effects" may have been changed while the app was in the background.
    private void OnWindowActivated(object? sender, EventArgs e) => _grid?.ApplyPlayMode();

    private void FollowWindow()
    {
        if (_grid is not null && _topLevel is Window window) _grid.Player.WindowMinimized = window.WindowState == WindowState.Minimized;
    }

    // Tells the player which tiles are inside the viewport (containers exist for some rows around it too). After every
    // layout: scrolling, resizing and changes of the items all end in one.
    private void UpdateInView()
    {
        // Behind another page (Tags) nothing is in view, though the containers stay.
        if (_grid is not null && !IsEffectivelyVisible)
        {
            HideAll();
            return;
        }

        if (_grid is null || Tiles.Scroll is not ScrollViewer scroll || Tiles.ItemsPanelRoot is not { } panel
            || scroll.TranslatePoint(default, panel) is not { } origin)
        {
            return;
        }

        var area = new Rect(origin, scroll.Bounds.Size);
        _nowInView.Clear();
        foreach (var (container, tile) in _shown)
        {
            if (container.IsVisible && area.Intersects(container.Bounds)) _nowInView.Add(tile);
        }

        foreach (var tile in _inView)
        {
            if (!_nowInView.Contains(tile)) _grid.Player.Hidden(tile);
        }

        foreach (var tile in _nowInView) _grid.Player.Visible(tile);
        (_inView, _nowInView) = (_nowInView, _inView);
    }

    private void HideAll()
    {
        foreach (var tile in _inView) _grid?.Player.Hidden(tile);
        _inView.Clear();
    }

    // True when the focus is in this grid or nowhere: only then may the grid take it.
    private bool MayTakeFocus() =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control focused
        || focused is TopLevel || TopLevel.GetTopLevel(focused) is null || ReferenceEquals(focused, this) || this.IsVisualAncestorOf(focused);

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_grid is not null)
        {
            _grid.Items.CollectionChanged -= OnItemsChanged;
            _grid.Items.Replacing -= OnReplacing;
            _grid.FocusRequested -= OnFocusRequested;
            HideAll();
            foreach (var tile in _shown.Values) _grid.Tiles.Cleared(tile);
            _shown.Clear();
        }

        _grid = DataContext as GridViewModel;
        if (_grid is null)
        {
            Tiles.ItemsSource = null;
            return;
        }

        _grid.Items.Replacing += OnReplacing;
        _grid.FocusRequested += OnFocusRequested;
        Tiles.ItemsSource = _grid.Items;
        Tiles.Selection = _grid.Selection;
        _grid.Items.CollectionChanged += OnItemsChanged;
        FollowWindow();
    }

    private void OnContainerPrepared(object? sender, ContainerPreparedEventArgs e)
    {
        if (_grid is null || e.Container.DataContext is not FileTile tile) return;
        if (_shown.TryGetValue(e.Container, out var before))
        {
            if (ReferenceEquals(before, tile)) return;
            _grid.Tiles.Cleared(before);
        }

        _shown[e.Container] = tile;
        UpdateTileSize();
        _grid.Tiles.Realized(tile);
    }

    private void OnContainerClearing(object? sender, ContainerClearingEventArgs e)
    {
        if (_shown.Remove(e.Container, out var tile)) _grid?.Tiles.Cleared(tile);
    }

    // The longer side of a tile on screen in device pixels: what the thumbnail has to fill.
    private void UpdateTileSize()
    {
        if (_grid is null || Tiles.ItemsPanelRoot is not VirtualizingUniformGrid panel || panel.CellSize.Width <= 0) return;
        var padding = this.TryFindResource("TilePadding", out var value) && value is Avalonia.Thickness t ? t.Left + t.Right : 0;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _grid.Tiles.TilePixelSize = (int)Math.Ceiling((Math.Max(panel.CellSize.Width, panel.CellSize.Height) - padding) * scaling);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_grid is null) return;
        if (e.OffsetDelta != default) _grid.Player.ScrollActivity();
        if (Tiles.Scroll is ScrollViewer scroll) _grid.AtTop = scroll.Offset.Y < 1;
    }

    // Runs after OnKeyDown, which must still see whether A was down before this press.
    private void OnAnyKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.A) _archiveKeyDown = true;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift && e.Source is not TextBox)
        {
            OnArchiveKey(e);
            return;
        }

        if (e.Handled || e.Source is TextBox) return;
        // With nothing selected Esc is left to whoever wants it.
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && _grid is { Selection.Count: > 0 })
        {
            e.Handled = true;
            _grid.Selection.Clear();
            return;
        }

        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.Delete, KeyModifiers.None) => _grid is { IsTrashView: true }
                ? _grid.Commands.DeleteForeverCommand
                : _grid?.Commands.TrashCommand,
            (Key.Delete, KeyModifiers.Shift) => _grid?.RemoveFromFolderCommand,
            (Key.E, KeyModifiers.Control) => _grid?.ExportCommand,
            (Key.F, KeyModifiers.None) => _grid?.AddToFolderCommand,
            _ => null,
        };
        if (command is null || !command.CanExecute(null)) return;
        e.Handled = true;
        command.Execute(null);
    }

    // A left click beside the tiles clears the selection. Not by touch (a swipe that scrolls starts so), and not in the
    // context menu, whose presses reach the list too though it is not inside it.
    private void OnEmptySpacePressed(object? sender, PointerPressedEventArgs e)
    {
        if (_grid is null || e.KeyModifiers != KeyModifiers.None || e.Pointer.Type == PointerType.Touch
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || e.Source is not Visual source || !(ReferenceEquals(source, Tiles) || Tiles.IsVisualAncestorOf(source))
            || source.FindAncestorOfType<ListBoxItem>(includeSelf: true) is not null
            || source.FindAncestorOfType<ScrollBar>(includeSelf: true) is not null) return;
        _grid.Selection.Clear();
        // Nothing here takes the focus: from a text box it goes to a tile, so that the keys reach the grid.
        if (FocusedIndex < 0) FirstWholeTile()?.Focus(NavigationMethod.Pointer);
    }

    // The first tile that is all in view: focusing it scrolls nothing.
    private Control? FirstWholeTile()
    {
        if (Tiles.Scroll is not ScrollViewer scroll || Tiles.ItemsPanelRoot is not { } panel
            || scroll.TranslatePoint(default, panel) is not { } origin) return null;
        var area = new Rect(origin, scroll.Bounds.Size);
        return _shown.Keys.Where(c => c.IsVisible && area.Contains(c.Bounds)).MinBy(Tiles.IndexFromContainer);
    }

    private void OnArchiveKey(KeyEventArgs e)
    {
        var repeated = _archiveKeyDown;
        if (e.Handled || repeated) return;
        var command = e.KeyModifiers == KeyModifiers.Shift ? _grid?.UnarchiveCommand : _grid?.ArchiveCommand;
        if (command is null || !command.CanExecute(null)) return;
        e.Handled = true;
        command.Execute(null);
    }

    /// <summary>Focuses the tile (not selecting it), wherever the focus is now: the way back from the tag box.</summary>
    internal void FocusTile(int index)
    {
        if (_grid is null || index < 0 || index >= _grid.Items.Count) return;
        Tiles.UpdateLayout();
        Tiles.ScrollIntoView(index);
        Tiles.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
    }

    /// <summary>Brings the tile into view without taking the focus.</summary>
    internal void ShowTile(int index) => Tiles.ScrollIntoView(index);

    /// <summary>The index of the tile that has the keyboard focus, or -1.</summary>
    internal int FocusedIndex =>
        TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Control focused
        && (focused as ListBoxItem ?? focused.FindAncestorOfType<ListBoxItem>()) is { } container
            ? Tiles.IndexFromContainer(container)
            : -1;

    private void OnFocusRequested(int index)
    {
        if (!MayTakeFocus()) return;   // the user went elsewhere meanwhile
        Tiles.UpdateLayout();
        Tiles.ScrollIntoView(index);
        // Not a directional navigation: the tile is focused, not selected.
        Tiles.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
    }

    // The containers are all recycled by the Reset that follows: the focused tile is focused again, without scrolling.
    private void OnReplacing()
    {
        if (_grid is not { } grid || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Control focused) return;
        var container = focused as ListBoxItem ?? focused.FindAncestorOfType<ListBoxItem>();
        if (container is null || !_shown.TryGetValue(container, out var tile)) return;
        var id = tile.Id;
        Dispatcher.UIThread.Post(() =>
        {
            if (!ReferenceEquals(_grid, grid) || !MayTakeFocus()) return;
            var again = _shown.FirstOrDefault(p => p.Value.Id == id).Key;
            // Pushed out of what is shown (new files above it): the focus stays in the grid, where the user is.
            if (again is null && TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not ListBoxItem { IsVisible: true })
                again = Tiles.ContainerFromIndex(0);
            again?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Background);
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Setting the offset also replaces a requested one that the empty list could only clamp.
        if (e.Action == NotifyCollectionChangedAction.Reset && _grid is { Items.IsKeepingPlace: false } && Tiles.Scroll is ScrollViewer scroll)
        {
            scroll.Offset = default;
        }
    }

    private void OnFirstLayout(object? sender, EventArgs e)
    {
        if (DataContext is not GridViewModel grid) return;
        Tiles.LayoutUpdated -= OnFirstLayout;
        grid.Painted();
    }
}
