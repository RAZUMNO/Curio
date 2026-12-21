using System.Collections.Specialized;
using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The grid of search results. A new search (a <c>Reset</c> of the items) scrolls to the top, so that no earlier position
/// (the End, for one) is applied to the new result; the first layout tells the view-model the grid was painted.
/// </summary>
public partial class ResultsGrid : UserControl
{
    private ResultList? _items;

    public ResultsGrid()
    {
        InitializeComponent();
        Tiles.LayoutUpdated += OnFirstLayout;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_items is not null) _items.CollectionChanged -= OnItemsChanged;
        _items = (DataContext as GridViewModel)?.Items;
        if (_items is not null) _items.CollectionChanged += OnItemsChanged;
    }

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Setting the offset also replaces a requested one that the empty list could only clamp.
        if (e.Action == NotifyCollectionChangedAction.Reset && Tiles.Scroll is ScrollViewer scroll) scroll.Offset = default;
    }

    private void OnFirstLayout(object? sender, EventArgs e)
    {
        if (DataContext is not GridViewModel grid) return;
        Tiles.LayoutUpdated -= OnFirstLayout;
        grid.Painted();
    }
}
