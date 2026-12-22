using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The Tags page's input: Enter or a double click on a tag searches for it, F2 renames it, Del deletes the selection, Down in the filter goes to the list, and in
/// the group editor Enter saves and Esc closes. When the list is read again it stays where it was, with the focus on the
/// same tag.
/// </summary>
public partial class TagsPage : UserControl
{
    private TagsPageViewModel? _page;
    private (long Id, double Y)? _anchor;
    private long? _focused;

    public TagsPage()
    {
        InitializeComponent();
        TagList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        TagList.DoubleTapped += OnDoubleTapped;
        TagFilter.KeyDown += OnFilterKey;
        GroupArea.KeyDown += OnEditorKey;
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.Rows.Replacing -= OnReplacing;
            _page.Rows.Replaced -= OnReplaced;
            _page.GroupList.PropertyChanged -= OnGroupsChanged;
        }

        _page = DataContext as TagsPageViewModel;
        if (_page is null) return;
        _page.Rows.Replacing += OnReplacing;
        _page.Rows.Replaced += OnReplaced;
        _page.GroupList.PropertyChanged += OnGroupsChanged;
        TagList.ItemsSource = _page.Rows;
        TagList.Selection = _page.Selection;
    }

    // An opened editor takes the keys: the name box, or the colours of a built-in group. Its title changes with the group.
    private void OnGroupsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(TagGroupsViewModel.IsEditing) or nameof(TagGroupsViewModel.EditTitle))) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_page?.GroupList is not { IsEditing: true } groups) return;
            if (groups.CanRename) GroupNameBox.Focus();
            else (GroupColors.ContainerFromIndex(GroupColors.SelectedIndex) ?? GroupColors).Focus(NavigationMethod.Tab);
        });
    }

    private ScrollViewer? Scroll => TagList.Scroll as ScrollViewer;

    private static TagRowViewModel? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as TagRowViewModel;

    // The tag at the top of the view and where it is, and the tag that has the focus.
    private void OnReplacing(bool keepPlace)
    {
        _anchor = null;
        _focused = null;
        if (!keepPlace) return;
        _focused = RowOf(TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is Visual focus && TagList.IsVisualAncestorOf(focus) ? focus : null)?.Id;
        if (Scroll is not { } scroll) return;
        _anchor = TagList.GetRealizedContainers()
            .Select(c => (Row: c.DataContext as TagRowViewModel, At: c.TranslatePoint(default, scroll), c.Bounds.Height))
            .Where(c => c.Row is not null && c.At is { } at && at.Y + c.Height > 0)
            .OrderBy(c => c.At!.Value.Y)
            .Select(c => ((long, double)?)(c.Row!.Id, c.At!.Value.Y))
            .FirstOrDefault();
    }

    private void OnReplaced(bool keepPlace)
    {
        if (Scroll is not { } scroll || _page is null) return;
        if (!keepPlace)
        {
            scroll.Offset = default;
            return;
        }

        TagList.UpdateLayout();
        if (_anchor is { } anchor && _page.Rows.IndexOfId(anchor.Id) is var index and >= 0
            && this.TryFindResource("TagsPageRowHeight", out var height) && height is double row)
        {
            scroll.Offset = new Vector(0, Math.Max(0, (index * row) - anchor.Y));
            TagList.UpdateLayout();
        }

        if (_focused is not { } id) return;
        if (_page.Rows.IndexOfId(id) is var at and >= 0 && TagList.ContainerFromIndex(at) is { } container) container.Focus();
        else TagList.Focus();
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_page is null || RowOf(e.Source) is not { } row) return;
        _page.Open(_page.Rows.IndexOfId(row.Id));
    }

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _page is null) return;
        if (e.Key is Key.F2 or Key.Delete)
        {
            (e.Key == Key.F2 ? _page.RenameCommand : _page.DeleteCommand).Execute(null);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter || RowOf(e.Source) is not { } row) return;
        e.Handled = true;
        _page.Open(_page.Rows.IndexOfId(row.Id));
    }

    private void OnFilterKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Down || _page is not { Rows.Count: > 0 } page) return;
        e.Handled = true;
        var index = page.Selection.SelectedIndex;
        if (index < 0) page.Selection.Select(index = 0);
        TagList.ScrollIntoView(index);
        TagList.ContainerFromIndex(index)?.Focus(NavigationMethod.Directional);
    }

    private void OnEditorKey(object? sender, KeyEventArgs e)
    {
        if (_page is null || !_page.GroupList.IsEditing) return;
        if (e.Key == Key.Escape) _page.GroupList.Close();
        else if (e.Key == Key.Enter && e.Source is TextBox) _ = _page.GroupList.SaveAsync();
        else return;
        e.Handled = true;
    }
}
