using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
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
    // The side panes' widths as the theme gives them.
    private static readonly StyledProperty<GridLength> SidebarWidthProperty =
        AvaloniaProperty.Register<LibraryPage, GridLength>("SidebarWidth");
    private static readonly StyledProperty<GridLength> InspectorWidthProperty =
        AvaloniaProperty.Register<LibraryPage, GridLength>("InspectorWidth");

    private TopLevel? _topLevel;
    private ThemeService? _themes;     // followed while on screen
    private ThemePack? _headerPack;    // whose header shows
    private IPageHeader? _header;
    private TagBoxViewModel? _box;
    private int _returnTo = -1;   // the tile T was pressed on
    // The widths the person chose by dragging, else the theme's: what is on screen is as much of them as the window has
    // room for.
    private GridLength _sidebarWidth;
    private GridLength _rightWidth;
    private bool _sidebarDragged;
    private bool _rightDragged;
    private bool _arranging;    // the page sets a column itself
    private bool _overlaid;     // the right side lies over the grid and has no column
    private double _rightMin;

    public LibraryPage()
    {
        InitializeComponent();
        var columns = LayoutGrid.ColumnDefinitions;
        columns[0].PropertyChanged += (_, e) =>
        {
            if (!_arranging && e.Property == ColumnDefinition.WidthProperty)
                (_sidebarWidth, _sidebarDragged) = (columns[0].Width, true);
        };
        columns[4].PropertyChanged += (_, e) =>
        {
            if (!_arranging && e.Property == ColumnDefinition.WidthProperty)
                (_rightWidth, _rightDragged) = (columns[4].Width, true);
        };
        TitleRow.Overlay = NoticeOverlay;
        LayoutUpdated += (_, _) => PlaceNotice();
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
        InfoPane.TagEditor.AddHandler(KeyDownEvent, OnTagBoxKeyDown, RoutingStrategies.Tunnel);
        RightPanels.AddHandler(KeyDownEvent, OnPanelKeyDown);
        RightPanels.AddHandler(PanelHeader.BackEvent, OnPanelBack);
        HeaderSlot.AddHandler(KeyDownEvent, OnHeaderKeyDown);
        AddHandler(PointerPressedEvent, OnPressedOutside, RoutingStrategies.Tunnel);
        this[!SidebarReachProperty] = new DynamicResourceExtension("PageSidebarReach");
        this[!SidebarWidthProperty] = new DynamicResourceExtension("SidebarWidth");
        this[!InspectorWidthProperty] = new DynamicResourceExtension("InspectorWidth");
        SizeChanged += (_, _) => Relayout();
        Sidebar.SizeChanged += (_, _) => PlaceHeader();
        SidebarView.KeysShownChanged += MarkKeys;
        MarkKeys();
    }

    // So that a pack can draw the sidebar's end by what lies on it.
    private void MarkKeys() => Sidebar.Classes.Set("keys", SidebarView.KeysShown);

    private void ShowCount() => TitleRow.Classes.Set("countabove", _header?.ShowsCount == true);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SidebarReachProperty)
            Sidebar.Margin = new Thickness(0, -change.GetNewValue<double>(), 0, 0);
        else if (change.Property == SidebarWidthProperty || change.Property == InspectorWidthProperty)
            UseThemeWidths();
    }

    // Another theme's widths, for the panes the person has not dragged.
    private void UseThemeWidths()
    {
        var columns = LayoutGrid.ColumnDefinitions;
        _arranging = true;
        if (!_sidebarDragged && GetValue(SidebarWidthProperty) is { IsAbsolute: true } side)
            columns[0].Width = _sidebarWidth = side;
        if (!_rightDragged && GetValue(InspectorWidthProperty) is { IsAbsolute: true } right)
        {
            _rightWidth = right;
            if (_overlaid) Inspector.Width = right.Value;
            else columns[4].Width = right;
        }

        _arranging = false;
        KeepColumnsInside();
    }

    // The header and the preview's frame are the pack's: another pack brings its own.
    private void ShowPack()
    {
        if (_themes is null || ReferenceEquals(_themes.Pack, _headerPack)) return;
        if (_header is not null)
        {
            _header.SearchField.SizeChanged -= OnSearchSized;
            _header.SidebarRoomChanged -= KeepColumnsInside;
            _header.ShowsCountChanged -= ShowCount;
        }

        _headerPack = _themes.Pack;
        var header = _headerPack.CreateHeader();
        _header = header as IPageHeader;
        HeaderSlot.Child = header;
        InfoPane.PreviewSlot.Child = _headerPack.CreatePreviewFrame();
        ShowCount();
        if (_header is null) return;
        _header.ShowsCountChanged += ShowCount;
        _header.SearchField.SizeChanged += OnSearchSized;
        _header.SidebarRoomChanged += KeepColumnsInside;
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
        PlaceRightSide(page.Layout.RightOverlay);
        KeepColumnsInside();
    }

    // Columns that were dragged wide give way in a window made narrower, the right side first, so that the content keeps its
    // least width and nothing leaves the window; the sidebar also stops where the header has no more room beside it. The
    // chosen widths come back with the room.
    private void KeepColumnsInside()
    {
        if (Bounds.Width <= 0) return;
        var columns = LayoutGrid.ColumnDefinitions;
        var (sidebar, content, right) = (columns[0], columns[2], columns[4]);
        var most = Math.Max(0, (_header?.SidebarRoom ?? double.PositiveInfinity) - columns[1].Width.Value);
        var side = Math.Min(_sidebarWidth.Value, most);
        var panel = _overlaid ? 0 : _rightWidth.Value;
        var over = side + columns[1].Width.Value + content.MinWidth + columns[3].Width.Value + panel - Bounds.Width;
        if (over > 0)
        {
            var give = _overlaid ? 0 : Math.Min(over, Math.Max(0, panel - right.MinWidth));
            panel -= give;
            side = Math.Max(Math.Min(sidebar.MinWidth, most), side - (over - give));
        }

        _arranging = true;
        sidebar.MaxWidth = most;   // the splitter stops there
        sidebar.Width = new GridLength(side);
        if (!_overlaid) right.Width = new GridLength(panel);
        _arranging = false;
    }

    // In its column, or without one and over the right of the grid, which then does not move when it opens. The column's
    // width, dragged or not, comes back with it.
    private void PlaceRightSide(bool overlay)
    {
        if (overlay == _overlaid) return;
        var splitter = LayoutGrid.ColumnDefinitions[3];
        var column = LayoutGrid.ColumnDefinitions[4];
        _overlaid = overlay;
        _arranging = true;
        if (overlay)
        {
            _rightMin = column.MinWidth;
            column.MinWidth = 0;
            Inspector.Width = _rightWidth.Value;
            splitter.Width = column.Width = new GridLength(0);
        }
        else
        {
            column.Width = _rightWidth;
            column.MinWidth = _rightMin;
            splitter.Width = LayoutGrid.ColumnDefinitions[1].Width;
            Inspector.Width = double.NaN;
        }

        _arranging = false;
        RightSplitter.IsVisible = !overlay;
        Grid.SetColumn(Inspector, overlay ? 2 : 4);
        Grid.SetColumnSpan(Inspector, overlay ? 3 : 1);
        Inspector.HorizontalAlignment = overlay ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        Inspector.ZIndex = overlay ? 1 : 0;
    }

    private RightPaneViewModel? OpenOverlay =>
        DataContext is LibraryPageViewModel { RightPane: { IsOverlay: true, IsOpen: true } pane } ? pane : null;

    // Esc closes the right side over the grid, wherever the focus is; a text box and a popup keep their own.
    private void OnOverlayEscape(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
        if (OpenOverlay is not { } pane || Ancestors(e.Source).Any(a => a is Popup or PopupRoot or OverlayPopupHost)) return;
        e.Handled = true;
        pane.ShowInfo();
        FocusFiles();
    }

    // A message over the page lies over the files' top, but on the Tags page under its filter, groups and column titles.
    private void PlaceNotice()
    {
        if (!this.TryFindResource("MessageOverGridMargin", out var value) || value is not Thickness over) return;
        var top = TagsPageSlot is { IsVisible: true, Presenter.Child: TagsPage tags } ? tags.TableTop : 0;
        var margin = new Thickness(over.Left, over.Top + top, over.Right, over.Bottom);
        if (NoticeOverlay.Margin != margin) NoticeOverlay.Margin = margin;
    }

    // A press outside it closes it too. The buttons that open it close it themselves.
    private void OnPressedOutside(object? sender, PointerPressedEventArgs e)
    {
        if (OpenOverlay is not { } pane) return;
        var pressed = Ancestors(e.Source).TakeWhile(a => a != this).ToList();
        if (pressed.Any(a => a == Inspector || a is Button { Name: "InfoButton" } || (a is StateButton s && s.Classes.Contains("panel"))))
            return;
        pane.ShowInfo();
        // What takes the focus itself keeps it.
        if (!pressed.Any(a => a is InputElement { Focusable: true })) FocusFiles();
    }

    // The control and what holds it, up to the window, through a popup to what opened it.
    private static IEnumerable<StyledElement> Ancestors(object? source)
    {
        for (var at = source as StyledElement; at is not null; at = Above(at))
        {
            yield return at;
            // Past the window its own host would lead back to it.
            if (at is Window) yield break;
        }

        // A popup's root, also one drawn inside the window, is held by the popup.
        static StyledElement? Above(StyledElement at) =>
            at is PopupRoot or OverlayPopupHost ? at.Parent : (at as Visual)?.GetVisualParent() ?? at.Parent;
    }

    // Once what closed is gone from the screen.
    private void FocusFiles() => Dispatcher.UIThread.Post(
        () =>
        {
            if (DataContext is not LibraryPageViewModel { Grid: { } grid } page) return;
            if (page.IsTagsView) this.GetVisualDescendants().OfType<TagsPage>().FirstOrDefault()?.FocusList();
            else if (Results is { } results && grid.Items.Count > 0)
                results.FocusTile(Math.Max(0, grid.Selection.Count > 0 ? grid.Selection.SelectedIndex : results.FocusedIndex));
        },
        DispatcherPriority.Loaded);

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

    // The back arrow of a panel. A narrow window keeps the right side open: the button says where it goes.
    private void OnPanelBack(object? sender, BackEventArgs e)
    {
        if (DataContext is not LibraryPageViewModel { RightPane: { IsInfo: false } pane }) return;
        var left = pane.SelectedTab;
        if (pane.IsOverlay) pane.Open(RightPaneTab.Info);
        else pane.ShowInfo();
        // The button is gone from the screen: a keyboard user goes on from the header.
        if (e.ByKeyboard) _header?.FocusPanel(left);
    }

    // A panel just opened from the header: the focus is still on its button, and Esc closes it from there.
    private void OnHeaderKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || e.KeyModifiers != KeyModifiers.None) return;
        if (e.Source is not StateButton button || !button.Classes.Contains("panel")) return;
        if (DataContext is not LibraryPageViewModel { RightPane: { IsInfo: false, IsShown: true } pane }) return;
        e.Handled = true;
        pane.ShowInfo();
        FocusFiles();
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
        page.RightPane.Open(RightPaneTab.Info);
        // Posted: a tab that was not showing has no box on screen yet.
        Dispatcher.UIThread.Post(() => InfoPane.TagEditor.FindControl<TextBox>("TagText")?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }

    private void LeaveTagBox()
    {
        if (DataContext is not LibraryPageViewModel { Grid: { } grid } page) return;
        OpenOverlay?.ShowInfo();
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
        _topLevel?.AddHandler(KeyDownEvent, OnOverlayEscape, RoutingStrategies.Tunnel);
        _themes = (DataContext as LibraryPageViewModel)?.Ui.Themes ?? App.Themes;
        _themes.Changed += ShowPack;
        ShowPack();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _topLevel?.RemoveHandler(KeyDownEvent, OnWindowKeyDown);
        _topLevel?.RemoveHandler(KeyDownEvent, OnOverlayEscape);
        _topLevel = null;
        if (_themes is not null) _themes.Changed -= ShowPack;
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
