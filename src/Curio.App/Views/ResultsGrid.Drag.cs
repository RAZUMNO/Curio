using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Views;

// Dragging tiles: the selection when a selected tile is pulled, else that tile; and in "My order" the place between tiles.
public partial class ResultsGrid
{
    private const double DragDistance = 4;

    internal EdgeScroll EdgeScroll { get; } = new();

    private Press? _press;
    private int? _collapse;   // a selected tile of several was pressed: alone selected once the button is let go

    private sealed record Press(PointerPressedEventArgs Args, long[] Ids);

    internal static DataFormat<DraggedFiles> Format { get; } = DataFormat.CreateInProcessFormat<DraggedFiles>("Curio.Files");

    /// <summary>Test seam: what starts the platform's drag.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, Task> StartDrag { get; set; } =
        (args, data) => DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);

    internal static IDataTransfer Data(IReadOnlyList<long> files)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(Format, new DraggedFiles(files)));
        return data;
    }

    private void StartTileDrag()
    {
        // Before the list: it must not select the pressed tile alone when the whole selection may be dragged.
        Tiles.AddHandler(PointerPressedEvent, OnPressing, RoutingStrategies.Tunnel);
        // After it: the selection is then what the press made of it.
        Tiles.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        Tiles.AddHandler(PointerMovedEvent, OnPointerPulled, RoutingStrategies.Tunnel, handledEventsToo: true);
        Tiles.AddHandler(PointerReleasedEvent, OnReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        DragDrop.SetAllowDrop(Tiles, true);
        Tiles.AddHandler(DragDrop.DragEnterEvent, OnTilesOver);
        Tiles.AddHandler(DragDrop.DragOverEvent, OnTilesOver);
        Tiles.AddHandler(DragDrop.DropEvent, OnTilesDrop);
        // Also raised between tiles: only out of the grid takes the line away.
        Tiles.AddHandler(DragDrop.DragLeaveEvent, (_, e) =>
        {
            EdgeScroll.Leave();
            if (!new Rect(Tiles.Bounds.Size).Contains(e.GetPosition(Tiles))) InsertLine.IsVisible = false;
        });
    }

    private int TileAt(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { } item ? Tiles.IndexFromContainer(item) : -1;

    private void OnPressing(object? sender, PointerPressedEventArgs e)
    {
        _press = null;
        _collapse = null;
        var index = TileAt(e.Source);
        if (_grid is null || index < 0 || e.KeyModifiers != KeyModifiers.None || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed
            || _grid.Selection.Count < 2 || !_grid.Selection.IsSelected(index)) return;
        _collapse = index;
        e.Handled = true;
        Tiles.ContainerFromIndex(index)?.Focus(NavigationMethod.Pointer);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var index = TileAt(e.Source);
        // Touch scrolls the grid; nothing is dragged out of the Trash, which files are only restored from.
        if (_grid is null || index < 0 || _grid.IsTrashView || e.Pointer.Type == PointerType.Touch
            || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _press = new Press(e, _grid.Selection.IsSelected(index) ? [.. _grid.SelectedIds()] : [_grid.Items.IdAt(index)]);
    }

    private void OnReleased(object? sender, PointerReleasedEventArgs e)
    {
        _press = null;
        if (_collapse is not { } index) return;
        _collapse = null;
        if (_grid is null || index >= _grid.Items.Count) return;
        _grid.Selection.Clear();
        _grid.Selection.Select(index);
    }

    private void OnPointerPulled(object? sender, PointerEventArgs e)
    {
        if (_press is not { } press || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var moved = e.GetPosition(this) - press.Args.GetPosition(this);
        if (Math.Abs(moved.X) < DragDistance && Math.Abs(moved.Y) < DragDistance) return;
        _press = null;
        _collapse = null;
        _ = DragAsync(press);
    }

    // Never throws.
    private async Task DragAsync(Press press)
    {
        try
        {
            await StartDrag(press.Args, Data(press.Ids));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"The tiles could not be dragged: {e.Message}");
        }
        finally
        {
            InsertLine.IsVisible = false;
            EdgeScroll.Stop();
            RaiseEvent(new RoutedEventArgs(TileDragEndedEvent));
        }
    }

    /// <summary>Where dragged tiles would go: before the file at <see cref="Index"/>; the line is in this cell's left edge.</summary>
    private readonly record struct Place(int Index, int Row, int Column);

    // Worked out from the cell the point is in (the panel's coordinates), so that the margins and the edges of the tiles
    // count like the tiles: before the cell's tile, or behind it on its right half. Only behind the last tile is the end.
    private Place? PlaceAt(Point at)
    {
        if (_grid is null || _grid.Items.Count == 0 || Tiles.ItemsPanelRoot is not VirtualizingUniformGrid panel
            || panel.CellSize is not { Width: > 0, Height: > 0 } cell) return null;
        var count = _grid.Items.Count;
        var columns = panel.Columns;
        var row = (int)Math.Clamp(at.Y / cell.Height, 0, count);
        var column = (int)Math.Clamp(Math.Floor((at.X / cell.Width) + 0.5), 0, columns);
        var index = (row * columns) + column;
        return index < count ? new Place(index, row, column) : new Place(count, (count - 1) / columns, ((count - 1) % columns) + 1);
    }

    // Null: nothing to go between. The scroll bar lies over the right margin, which counts like the other margins.
    private Place? PlaceAt(DragEventArgs e) => Tiles.ItemsPanelRoot is { } panel ? PlaceAt(e.GetPosition(panel)) : null;

    private void OnTilesOver(object? sender, DragEventArgs e)
    {
        // Anything else (files to import) is the page's.
        if (!e.DataTransfer.Contains(Format)) return;
        e.Handled = true;
        var can = _grid?.CanReorder == true;
        var place = can ? PlaceAt(e) : null;
        e.DragEffects = place is null ? DragDropEffects.None : DragDropEffects.Move;
        ShowLine(place);
        if (can && Tiles.Scroll is ScrollViewer scroll)
        {
            var pointer = e.GetPosition(scroll);
            EdgeScroll.Over(scroll, pointer.Y, () => FollowScroll(scroll, pointer));
        }
        else
        {
            EdgeScroll.Stop();
        }
    }

    // The tiles moved under a pointer that did not.
    private void FollowScroll(ScrollViewer scroll, Point pointer)
    {
        Tiles.UpdateLayout();
        ShowLine(Tiles.ItemsPanelRoot is { } panel && scroll.TranslatePoint(pointer, panel) is { } at ? PlaceAt(at) : null);
    }

    private void OnTilesDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.Handled = true;
        InsertLine.IsVisible = false;
        EdgeScroll.Stop();
        if (_grid?.CanReorder == true && PlaceAt(e) is { } place) _ = _grid.MoveToAsync(dragged.Ids, place.Index);
        else e.DragEffects = DragDropEffects.None;
    }

    private void ShowLine(Place? place)
    {
        if (place is not { } to || Tiles.ItemsPanelRoot is not VirtualizingUniformGrid panel || InsertLine.Parent is not Visual canvas
            || panel.TranslatePoint(new Point(to.Column * panel.CellSize.Width, to.Row * panel.CellSize.Height), canvas) is not { } at
            || at.Y >= canvas.Bounds.Height || at.Y + panel.CellSize.Height <= 0)
        {
            InsertLine.IsVisible = false;
            return;
        }

        Canvas.SetLeft(InsertLine, at.X - (InsertLine.Width / 2));
        Canvas.SetTop(InsertLine, at.Y);
        InsertLine.Height = panel.CellSize.Height;
        InsertLine.IsVisible = true;
    }
}
