using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>A smart folder being dragged in its list (in-process).</summary>
public sealed record DraggedSmart(long Id);

/// <summary>
/// The smart folders' input: a click or Enter opens, F2 renames and Del deletes (only here, so that Del on the grid stays the
/// Trash's), and one can be dragged above or below another.
/// </summary>
public partial class SmartFolders : UserControl
{
    private const double DragDistance = 4;

    private (SmartRowViewModel Row, PointerPressedEventArgs Args)? _pressed;
    private SmartRowViewModel? _marked;

    public SmartFolders()
    {
        InitializeComponent();
        OnScreenRows.Follow(SmartList, rows => Model?.ShowRows(rows));
        SmartList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        SmartList.AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        SmartList.AddHandler(PointerMovedEvent, OnMoved, RoutingStrategies.Tunnel);
        SmartList.AddHandler(PointerReleasedEvent, (_, _) => _pressed = null, RoutingStrategies.Tunnel);
        SmartList.AddHandler(TappedEvent, (_, e) =>
        {
            if (RowOf(e.Source) is { } row) Model?.Open(row);
        });
        // Onto another element comes as Enter, not Over.
        SmartList.AddHandler(DragDrop.DragEnterEvent, OnDragOverList);
        SmartList.AddHandler(DragDrop.DragOverEvent, OnDragOverList);
        SmartList.AddHandler(DragDrop.DropEvent, OnDropList);
        // Also raised between rows: only out of the list takes the mark away.
        SmartList.AddHandler(DragDrop.DragLeaveEvent, (_, e) =>
        {
            if (!new Rect(SmartList.Bounds.Size).Contains(e.GetPosition(SmartList))) Mark(null, false);
        });
    }

    internal static DataFormat<DraggedSmart> Format { get; } = DataFormat.CreateInProcessFormat<DraggedSmart>("Curio.SmartFolder");

    /// <summary>Test seam: what starts the platform's drag.</summary>
    internal Func<PointerPressedEventArgs, IDataTransfer, Task> StartDrag { get; set; } =
        (args, data) => DragDrop.DoDragDropAsync(args, data, DragDropEffects.Move);

    private SmartFoldersViewModel? Model => DataContext as SmartFoldersViewModel;

    internal static IDataTransfer Data(long id)
    {
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(Format, new DraggedSmart(id)));
        return data;
    }

    private static ListBoxItem? ItemOf(object? source) => (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private static SmartRowViewModel? RowOf(object? source) => ItemOf(source)?.DataContext as SmartRowViewModel;

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (Model is not { } vm || e.KeyModifiers != KeyModifiers.None) return;
        switch (e.Key)
        {
            case Key.Enter:
                vm.Open(vm.Cursor);
                break;
            case Key.F2:
                vm.RenameCommand.Execute(null);
                break;
            case Key.Delete:
                vm.DeleteCommand.Execute(null);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OnPressed(object? sender, PointerPressedEventArgs e) =>
        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && RowOf(e.Source) is { } row ? (row, e) : null;

    private void OnMoved(object? sender, PointerEventArgs e)
    {
        if (_pressed is not { } pressed || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var moved = e.GetPosition(this) - pressed.Args.GetPosition(this);
        if (Math.Abs(moved.X) < DragDistance && Math.Abs(moved.Y) < DragDistance) return;
        _pressed = null;
        _ = StartDrag(pressed.Args, Data(pressed.Row.Id));
    }

    private static (SmartRowViewModel? Row, bool After) Place(DragEventArgs e) =>
        ItemOf(e.Source) is { DataContext: SmartRowViewModel row } item
            ? (row, e.GetPosition(item).Y > item.Bounds.Height / 2)
            : (null, false);

    private void OnDragOverList(object? sender, DragEventArgs e)
    {
        // Anything else (files to import, folders) is not for this list.
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        var (row, after) = Place(e);
        var can = row is not null && row.Id != dragged.Id;
        e.DragEffects = can ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
        Mark(can ? row : null, after);
    }

    private void OnDropList(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(Format) is not { } dragged) return;
        e.Handled = true;
        Mark(null, false);
        var (row, after) = Place(e);
        if (row is not null) _ = Model?.DropAsync(dragged.Id, row.Id, after);
    }

    private void Mark(SmartRowViewModel? row, bool after)
    {
        if (_marked is not null && !ReferenceEquals(_marked, row)) (_marked.DropBefore, _marked.DropAfter) = (false, false);
        _marked = row;
        if (row is not null) (row.DropBefore, row.DropAfter) = (!after, after);
    }
}
