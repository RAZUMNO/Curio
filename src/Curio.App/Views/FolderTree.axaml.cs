using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>A folder being dragged in the tree (in-process).</summary>
public sealed record DraggedFolder(long Folder);

/// <summary>
/// The folder tree's input: a click or Enter opens, the arrow and Left/Right open and close, F2 renames and Del deletes (only
/// here, so that Del on the grid stays the Trash's), and a folder can be dragged onto another, between two, or onto the heading.
/// </summary>
public partial class FolderTree : UserControl
{
    private const double DragDistance = 4;

    public static readonly StyledProperty<Control?> BelowProperty = AvaloniaProperty.Register<FolderTree, Control?>(nameof(Below));

    internal EdgeScroll EdgeScroll { get; } = new();

    /// <summary>What follows the folders and scrolls with them: the smart folders.</summary>
    public Control? Below
    {
        get => GetValue(BelowProperty);
        set => SetValue(BelowProperty, value);
    }

    private FolderTreeViewModel? _vm;
    private (FolderRowViewModel Row, PointerPressedEventArgs Args)? _pressed;
    private FolderRowViewModel? _marked;

    public FolderTree()
    {
        InitializeComponent();
        OnScreenRows.Follow(FolderList, rows => _vm?.ShowRows(rows));
        FolderList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        FolderList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        FolderList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        FolderList.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
        FolderList.AddHandler(Button.ClickEvent, OnArrow);
        FolderList.AddHandler(TappedEvent, OnTapped);
        // Onto another element comes as Enter, not Over.
        FolderList.AddHandler(DragDrop.DragEnterEvent, OnDragOverList);
        FolderList.AddHandler(DragDrop.DragOverEvent, OnDragOverList);
        FolderList.AddHandler(DragDrop.DropEvent, OnDropList);
        // Also raised between rows: only out of the list takes the mark away.
        FolderList.AddHandler(DragDrop.DragLeaveEvent, (_, e) =>
        {
            if (new Rect(FolderList.Bounds.Size).Contains(e.GetPosition(FolderList))) return;
            Mark(null, null);
            _vm?.Hover(null);
        });
        // Tiles near an edge scroll the sidebar over whatever it shows there, the folders or what follows them.
        SidebarScroll.AddHandler(DragDrop.DragEnterEvent, OnDragOverSidebar, handledEventsToo: true);
        SidebarScroll.AddHandler(DragDrop.DragOverEvent, OnDragOverSidebar, handledEventsToo: true);
        SidebarScroll.AddHandler(DragDrop.DragLeaveEvent, (_, _) => EdgeScroll.Leave(), handledEventsToo: true);
        SidebarScroll.AddHandler(DragDrop.DropEvent, (_, _) => EdgeScroll.Stop(), handledEventsToo: true);
        // A drag of tiles given up over the tree leaves no mark behind.
        AttachedToVisualTree += (_, _) => TopLevel.GetTopLevel(this)?.AddHandler(ResultsGrid.TileDragEndedEvent, OnTileDragEnded);
        DetachedFromVisualTree += (_, _) =>
        {
            EdgeScroll.Stop();
            TopLevel.GetTopLevel(this)?.RemoveHandler(ResultsGrid.TileDragEndedEvent, OnTileDragEnded);
        };
        FolderHeading.AddHandler(DragDrop.DragEnterEvent, OnDragOverHeading);
        FolderHeading.AddHandler(DragDrop.DragOverEvent, OnDragOverHeading);
        FolderHeading.AddHandler(DragDrop.DropEvent, OnDropHeading);
    }

    private void OnTileDragEnded(object? sender, RoutedEventArgs e)
    {
        EdgeScroll.Stop();
        Mark(null, null);
        _vm?.Hover(null);
    }

    internal static DataFormat<DraggedFolder> Format { get; } = DataFormat.CreateInProcessFormat<DraggedFolder>("Curio.Folder");

    /// <summary>Test seam: what starts the platform's drag.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, Task> StartDrag { get; set; } =
        (args, data) => DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);

    internal static IDataTransfer Data(long folder)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(Format, new DraggedFolder(folder)));
        return data;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) _vm.ScrollRequested -= Show;
        _vm = DataContext as FolderTreeViewModel;
        if (_vm is not null) _vm.ScrollRequested += Show;
    }

    private void Show(FolderRowViewModel row) => FolderList.ScrollIntoView(row);

    private static FolderRowViewModel? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FolderRowViewModel;

    private static bool OnArrowButton(object? source) =>
        (source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is { } button && button.Classes.Contains("arrow");

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (_vm is null || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter:
                _vm.Open(_vm.Cursor);
                break;
            case Key.Left:
                _vm.Left();
                break;
            case Key.Right:
                _vm.Right();
                break;
            case Key.F2:
                _vm.RenameCommand.Execute(null);
                break;
            case Key.Delete:
                _vm.DeleteCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
        // Opening or closing changes the rows: the keys stay on the one with the cursor.
        if (e.Key is Key.Left or Key.Right) FocusCursor();
    }

    private void FocusCursor()
    {
        if (_vm?.Cursor is not { } row) return;
        FolderList.ScrollIntoView(row);
        UpdateLayout();
        FolderList.ContainerFromItem(row)?.Focus(NavigationMethod.Directional);
    }

    private void OnArrow(object? sender, RoutedEventArgs e)
    {
        if (!OnArrowButton(e.Source) || RowOf(e.Source) is not { } row) return;
        e.Handled = true;
        _vm?.Toggle(row);
    }

    private void OnTapped(object? sender, TappedEventArgs e)
    {
        if (!OnArrowButton(e.Source) && RowOf(e.Source) is { } row) _vm?.Open(row);
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e) =>
        _pressed = !OnArrowButton(e.Source) && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && RowOf(e.Source) is { } row
            ? (row, e)
            : null;

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var moved = e.GetPosition(this) - pressed.Args.GetPosition(this);
        if (Math.Abs(moved.X) < DragDistance && Math.Abs(moved.Y) < DragDistance) return;
        _pressed = null;
        _ = StartDrag(pressed.Args, Data(pressed.Row.Id));
    }

    // Above or below the middle half of a row: between it and its neighbour; else into it.
    private (FolderRowViewModel? Row, FolderDropZone Zone) Place(DragEventArgs e)
    {
        var item = (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);
        if (item?.DataContext is not FolderRowViewModel row) return (null, FolderDropZone.Into);
        var at = e.GetPosition(item).Y / Math.Max(1, item.Bounds.Height);
        return (row, at < 0.25 ? FolderDropZone.Before : at > 0.75 ? FolderDropZone.After : FolderDropZone.Into);
    }

    private void OnDragOverList(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(ResultsGrid.Format))
        {
            var over = RowOf(e.Source);
            e.DragEffects = over is null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
            Mark(over, FolderDropZone.Into);
            _vm?.Hover(over?.Id);
            return;
        }

        // Anything else (files to import) is the page's.
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        var (row, zone) = Place(e);
        var can = row is not null && _vm?.CanDrop(dragged.Folder, row.Id, zone) == true;
        e.DragEffects = can ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        Mark(can ? row : null, zone);
    }

    private void OnDragOverSidebar(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(ResultsGrid.Format)) EdgeScroll.Over(SidebarScroll, e.GetPosition(SidebarScroll).Y);
    }

    private void OnDropList(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(ResultsGrid.Format) is { } files)
        {
            e.Handled = true;
            Mark(null, null);
            _vm?.Hover(null);
            if (RowOf(e.Source) is { } over) _ = _vm?.DropFilesAsync(over.Id, files.Ids);
            return;
        }

        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.Handled = true;
        Mark(null, null);
        var (row, zone) = Place(e);
        if (row is not null) _ = _vm?.DropAsync(dragged.Folder, row.Id, zone);
    }

    private void OnDragOverHeading(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.DragEffects = _vm?.CanDrop(dragged.Folder, null, FolderDropZone.Top) == true ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        Mark(null, null);
    }

    private void OnDropHeading(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.Handled = true;
        _ = _vm?.DropAsync(dragged.Folder, null, FolderDropZone.Top);
    }

    private void Mark(FolderRowViewModel? row, FolderDropZone? zone)
    {
        if (_marked is not null && !ReferenceEquals(_marked, row)) _marked.Drop = null;
        _marked = row;
        if (row is not null) row.Drop = zone;
    }
}
