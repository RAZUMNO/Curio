using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The grid of search results. A new search (a <c>Reset</c> of the items) scrolls to the top, so that no earlier position
/// (the End, for one) is applied to the new result; removals and readings in place keep the scroll position. The containers
/// tell the tile loader which tiles are on screen. Del moves the selection to the Trash. The first layout tells the
/// view-model the grid was painted.
/// </summary>
public partial class ResultsGrid : UserControl
{
    // What each container was realized with: the container may have let go of its data context by the time it is cleared.
    private readonly Dictionary<Control, FileTile> _shown = [];
    private GridViewModel? _grid;

    public ResultsGrid()
    {
        InitializeComponent();
        Tiles.LayoutUpdated += OnFirstLayout;
        Tiles.ContainerPrepared += OnContainerPrepared;
        Tiles.ContainerClearing += OnContainerClearing;
        Tiles.SizeChanged += (_, _) => UpdateTileSize();
        Tiles.AddHandler(ScrollViewer.ScrollChangedEvent, OnScrollChanged);
        Tiles.KeyDown += OnKeyDown;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_grid is not null)
        {
            _grid.Items.CollectionChanged -= OnItemsChanged;
            _grid.Items.Replacing -= OnReplacing;
            _grid.FocusRequested -= OnFocusRequested;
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

    // A tile's side on screen in device pixels: what the thumbnail has to fill.
    private void UpdateTileSize()
    {
        if (_grid is null || Tiles.ItemsPanelRoot is not VirtualizingUniformGrid panel || panel.CellSize.Width <= 0) return;
        var padding = this.TryFindResource("TilePadding", out var value) && value is Avalonia.Thickness t ? t.Left + t.Right : 0;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        _grid.Tiles.TilePixelSize = (int)Math.Ceiling((panel.CellSize.Width - padding) * scaling);
    }

    private void OnScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_grid is not null && Tiles.Scroll is ScrollViewer scroll) _grid.AtTop = scroll.Offset.Y < 1;
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Delete || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
        if (_grid?.Commands.TrashCommand is not { } trash || !trash.CanExecute(null)) return;
        e.Handled = true;
        trash.Execute(null);
    }

    private void OnFocusRequested(int index)
    {
        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox) return;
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
            if (!ReferenceEquals(_grid, grid)) return;
            var again = _shown.FirstOrDefault(p => p.Value.Id == id).Key;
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
