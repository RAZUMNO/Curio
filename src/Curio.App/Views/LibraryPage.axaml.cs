using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The library page's input: files and folders dropped on it are imported, and Ctrl+O, Ctrl+Shift+O and Ctrl+V work
/// wherever the focus is in the window (a text box keeps its own paste), and so do F5 (search again), Ctrl+Z (undo the newest
/// edit of the session) and Ctrl+R (restore, in the Trash), the last two not from a text box. Ctrl+Shift+C and Ctrl+Shift+V copy
/// and paste tags, from the grid and the tag box but no other text box. Without <see cref="LibraryPageViewModel.Import"/>
/// (the demo library) none of this does anything.
/// </summary>
public partial class LibraryPage : UserControl
{
    private static readonly StyledProperty<double> SidebarReachProperty =
        AvaloniaProperty.Register<LibraryPage, double>("SidebarReach");

    private TopLevel? _topLevel;
    private ThemeService? _themes;     // followed while on screen
    private ThemePack? _headerPack;    // whose header shows
    private IPageHeader? _header;
    private TagBoxViewModel? _box;
    private int _returnTo = -1;   // the tile T was pressed on

    public LibraryPage()
    {
        InitializeComponent();
        TitleRow.Overlay = NoticeOverlay;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);
        // Also over the targets that take the tiles: the label follows the pointer everywhere.
        AddHandler(DragDrop.DragEnterEvent, FollowTiles, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, FollowTiles, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, (_, _) => DragLabel.IsVisible = false, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(ResultsGrid.TileDragEndedEvent, (_, _) => DragLabel.IsVisible = false);
        // T only with the grid focused, so from the grid's own slot; Alt+arrows only in the tag box.
        GridSlot.AddHandler(KeyDownEvent, OnGridKeyDown);
        TagEditor.AddHandler(KeyDownEvent, OnTagBoxKeyDown, RoutingStrategies.Tunnel);
        RightPanels.AddHandler(KeyDownEvent, OnPanelKeyDown);
        this[!SidebarReachProperty] = new DynamicResourceExtension("PageSidebarReach");
        SizeChanged += (_, _) => Relayout();
        Sidebar.SizeChanged += (_, _) => PlaceHeader();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SidebarReachProperty)
            Sidebar.Margin = new Thickness(0, -change.GetNewValue<double>(), 0, 0);
    }

    // The header is the pack's: another pack brings its own.
    private void ShowHeader()
    {
        if (_themes is null || ReferenceEquals(_themes.Pack, _headerPack)) return;
        if (_header is not null) _header.SearchField.SizeChanged -= OnSearchSized;
        _headerPack = _themes.Pack;
        var header = _headerPack.CreateHeader();
        _header = header as IPageHeader;
        HeaderSlot.Child = header;
        if (_header is null) return;
        _header.SearchField.SizeChanged += OnSearchSized;
        PlaceHeader();
    }

    private void PlaceHeader()
    {
        if (_header is null) return;
        _header.SidebarEdge = Sidebar.Bounds.Width + LayoutGrid.ColumnDefinitions[1].ActualWidth;
    }

    private void OnSearchSized(object? sender, SizeChangedEventArgs e) => Relayout();

    // What a small window hides. The record compares by value, so an unchanged size changes nothing.
    private void Relayout()
    {
        if (DataContext is not LibraryPageViewModel page || Bounds.Width <= 0) return;
        var search = _header?.SearchField.Bounds.Width ?? 0;
        page.Layout = PageLayout.For(Bounds.Width, Bounds.Height, search > 0 ? search : double.PositiveInfinity);
    }

    // Esc in Jobs, Review or Check goes back to the file's information.
    private void OnPanelKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        if (DataContext is not LibraryPageViewModel { RightPane: { IsInfo: false } pane }) return;
        e.Handled = true;
        var left = pane.SelectedTab;
        pane.ShowInfo();
        _header?.FocusPanel(left);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_box is not null) _box.LeaveRequested -= LeaveTagBox;
        _box = (DataContext as LibraryPageViewModel)?.Tags?.Box;
        if (_box is not null) _box.LeaveRequested += LeaveTagBox;
        Relayout();
    }

    private ResultsGrid? Results => GridSlot.GetVisualDescendants().OfType<ResultsGrid>().FirstOrDefault();

    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.T || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
        if (DataContext is not LibraryPageViewModel { Tags.CanEdit: true } page) return;
        e.Handled = true;
        _returnTo = Results?.FocusedIndex ?? -1;
        page.RightPane.SelectedTab = RightPaneTab.Info;
        // Posted: a tab that was not showing has no box on screen yet.
        Dispatcher.UIThread.Post(() => TagEditor.FindControl<TextBox>("TagText")?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }

    private void LeaveTagBox()
    {
        if (DataContext is not LibraryPageViewModel { Grid: { } grid } page) return;
        if (page.IsTagsView)
        {
            this.GetVisualDescendants().OfType<TagsPage>().FirstOrDefault()?.FocusList();
            return;
        }

        var index = grid.Selection.Count == 1 || _returnTo < 0 || _returnTo >= grid.Items.Count ? grid.Selection.SelectedIndex : _returnTo;
        Results?.FocusTile(Math.Max(0, index));
    }

    // Alt+Left / Alt+Right: the previous or next file, with the focus and the typed text staying in the box.
    private void OnTagBoxKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Alt || e.Key is not (Key.Left or Key.Right)) return;
        if (DataContext is not LibraryPageViewModel { Grid: { } grid } page) return;
        e.Handled = true;
        var at = grid.Selection.Count > 0 ? grid.Selection.SelectedIndex : -1;
        if (at < 0) return;
        var next = Math.Clamp(at + (e.Key == Key.Left ? -1 : 1), 0, grid.Items.Count - 1);
        if (next == at && grid.Selection.Count == 1) return;
        grid.Selection.Clear();
        grid.Selection.Select(next);
        Results?.ShowTile(next);
        page.ShowSelection();   // now: an Enter that follows means the new file
        _returnTo = next;
    }

    private ImportCommandsViewModel? Import => (DataContext as LibraryPageViewModel)?.Import;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // On the window, not on the page: with nothing focused the keys never pass through the page.
        _topLevel = TopLevel.GetTopLevel(this);
        _topLevel?.AddHandler(KeyDownEvent, OnWindowKeyDown);
        _themes = (DataContext as LibraryPageViewModel)?.Ui.Themes ?? App.Themes;
        _themes.Changed += ShowHeader;
        ShowHeader();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        _topLevel = null;
        if (_themes is not null) _themes.Changed -= ShowHeader;
        _themes = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || DataContext is not LibraryPageViewModel page || page.Import is not { } import) return;
        object? parameter = null;
        var command = (e.Key, e.KeyModifiers) switch
        {
            (Key.F5, KeyModifiers.None) when page.IsTagsView => new RelayCommand(page.TagsPage!.Reload),
            (Key.F5, KeyModifiers.None) => page.Search is { } search ? new RelayCommand(search.Refresh) : null,
            (Key.Z, KeyModifiers.Control) when e.Source is not TextBox => page.UndoCommand,
            (Key.R, KeyModifiers.Control) when e.Source is not TextBox && !page.IsTagsView => page.Grid?.Commands.RestoreCommand,
            (Key.O, KeyModifiers.Control) => import.AddFilesCommand,
            (Key.O, KeyModifiers.Control | KeyModifiers.Shift) => import.AddFolderCommand,
            (Key.V, KeyModifiers.Control) when e.Source is not TextBox => import.PasteCommand,
            (Key.C, KeyModifiers.Control | KeyModifiers.Shift) when TagKeys(page, e) => page.CopyTagsCommand,
            (Key.V, KeyModifiers.Control | KeyModifiers.Shift) when TagKeys(page, e) => page.PasteTagsCommand,
            _ => null,
        };
        if (command is not null && command == page.CopyTagsCommand && Results is { } results && page.Grid is { } grid
            && results.FocusedIndex is >= 0 and var focused)
        {
            parameter = grid.Items.IdAt(focused);
        }

        if (command is null || !command.CanExecute(parameter)) return;
        e.Handled = true;
        command.Execute(parameter);
    }

    // The tags of files: not on the Tags page, and of the text boxes only from the tag box.
    private static bool TagKeys(LibraryPageViewModel page, KeyEventArgs e) =>
        !page.IsTagsView && (e.Source is not TextBox box || box.Name == "TagText");

    private void FollowTiles(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.TryGetValue(ResultsGrid.Format) is not { } dragged) return;
        var at = e.GetPosition(this);
        DragLabelText.Text = GridViewModel.Count(dragged.Ids.Count);
        var offset = this.TryFindResource("DragLabelOffset", out var value) && value is double d ? d : 0;
        Canvas.SetLeft(DragLabel, at.X + offset);
        Canvas.SetTop(DragLabel, at.Y + offset);
        DragLabel.IsVisible = true;
    }

    // Tiles are no files to import: where nothing took them, they cannot be let go.
    private static bool RefuseTiles(DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(ResultsGrid.Format)) return false;
        e.DragEffects = DragDropEffects.None;
        e.Handled = true;
        return true;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (RefuseTiles(e)) return;
        // Anything but files (text dragged into a text box) is left to whatever is under the pointer.
        if (Import is null || !e.DataTransfer.Contains(DataFormat.File)) return;
        // Copy, never Move: a Move would let the source delete its files after the drop.
        e.DragEffects &= DragDropEffects.Copy;
        e.Handled = true;
        DropHighlight.IsVisible = e.DragEffects != DragDropEffects.None;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropHighlight.IsVisible = false;
        if (!new Rect(Bounds.Size).Contains(e.GetPosition(this))) DragLabel.IsVisible = false;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        DropHighlight.IsVisible = false;
        if (RefuseTiles(e)) return;
        if (Import is not { } import || e.DataTransfer.TryGetFiles() is not { } items) return;
        e.DragEffects &= DragDropEffects.Copy;
        e.Handled = true;
        // The data is readable only during the drop; the dialog opens after the drag source got its answer.
        string[] paths = [.. items.Select(AvaloniaClipboardFiles.LocalPath)];
        Dispatcher.UIThread.Post(() => _ = import.ImportPathsAsync(paths));
    }
}
