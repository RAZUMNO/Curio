using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The library page's input: files and folders dropped on it are imported, and Ctrl+O, Ctrl+Shift+O and Ctrl+V work
/// wherever the focus is in the window (a text box keeps its own paste). Without <see cref="LibraryPageViewModel.Import"/>
/// (the demo library) none of this does anything.
/// </summary>
public partial class LibraryPage : UserControl
{
    private TopLevel? _topLevel;

    public LibraryPage()
    {
        InitializeComponent();
        // The delayed maintenance (backup, check, trash purge) starts after the first grid paint, never before it.
        FileGrid.LayoutUpdated += OnGridLayoutUpdated;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    private ImportCommandsViewModel? Import => (DataContext as LibraryPageViewModel)?.Import;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // On the window, not on the page: with nothing focused the keys never pass through the page.
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnWindowKeyDown);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        _topLevel = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || Import is not { } import) return;
        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.O, KeyModifiers.Control) => import.AddFilesCommand,
            (Key.O, KeyModifiers.Control | KeyModifiers.Shift) => import.AddFolderCommand,
            (Key.V, KeyModifiers.Control) when e.Source is not TextBox => import.PasteCommand,
            _ => null,
        };
        if (command is null || !command.CanExecute(null)) return;
        e.Handled = true;
        command.Execute(null);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        // Anything but files (text dragged into a text box) is left to whatever is under the pointer.
        if (Import is null || !e.DataTransfer.Contains(DataFormat.File)) return;
        // Copy, never Move: a Move would let the source delete its files after the drop.
        e.DragEffects &= DragDropEffects.Copy;
        e.Handled = true;
        DropHighlight.IsVisible = e.DragEffects != DragDropEffects.None;
    }

    private void OnDragLeave(object? sender, DragEventArgs e) => DropHighlight.IsVisible = false;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropHighlight.IsVisible = false;
        if (Import is not { } import || e.DataTransfer.TryGetFiles() is not { } items) return;
        e.DragEffects &= DragDropEffects.Copy;
        e.Handled = true;
        // The data is readable only during the drop; the dialog opens after the drag source got its answer.
        string[] paths = [.. items.Select(AvaloniaClipboardFiles.LocalPath)];
        Dispatcher.UIThread.Post(() => _ = import.ImportPathsAsync(paths));
    }

    private void OnGridLayoutUpdated(object? sender, EventArgs e)
    {
        if (DataContext is not LibraryPageViewModel page || page.FirstPaint is not { } firstPaint) return;
        FileGrid.LayoutUpdated -= OnGridLayoutUpdated;
        firstPaint();
    }
}
