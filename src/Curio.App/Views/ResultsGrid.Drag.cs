using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

// Dragging tiles: the selection when a selected tile is pulled, else that tile; and in "My order" the place between tiles.
public partial class ResultsGrid
{
    private const double DragDistance = 4;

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
            RaiseEvent(new RoutedEventArgs(TileDragEndedEvent));
        }
    }

    // Before the tile under the pointer, or behind it on its right half; below the tiles: at the end.
    private int PlaceAt(DragEventArgs e)
    {
        var index = TileAt(e.Source);
        if (index < 0 || Tiles.ContainerFromIndex(index) is not { } tile) return _grid?.Items.Count ?? 0;
        return e.GetPosition(tile).X < tile.Bounds.Width / 2 ? index : index + 1;
    }

    private void OnTilesOver(object? sender, DragEventArgs e)
    {
        // Anything else (files to import) is the page's.
        if (!e.DataTransfer.Contains(Format)) return;
        e.Handled = true;
        var can = _grid?.CanReorder == true && _grid.Items.Count > 0;
        e.DragEffects = can ? DragDropEffects.Move : DragDropEffects.None;
        if (can) ShowLine(PlaceAt(e));
        else InsertLine.IsVisible = false;
    }

    private void OnTilesDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.Handled = true;
        InsertLine.IsVisible = false;
        if (_grid?.CanReorder == true) _ = _grid.MoveToAsync(dragged.Ids, PlaceAt(e));
        else e.DragEffects = DragDropEffects.None;
    }

    private void ShowLine(int place)
    {
        var after = place >= _grid!.Items.Count;
        if (Tiles.ContainerFromIndex(after ? _grid.Items.Count - 1 : place) is not { } tile
            || InsertLine.Parent is not Visual canvas || tile.TranslatePoint(new Point(after ? tile.Bounds.Width : 0, 0), canvas) is not { } at)
        {
            InsertLine.IsVisible = false;
            return;
        }

        Canvas.SetLeft(InsertLine, at.X - (InsertLine.Width / 2));
        Canvas.SetTop(InsertLine, at.Y);
        InsertLine.Height = tile.Bounds.Height;
        InsertLine.IsVisible = true;
    }
}
