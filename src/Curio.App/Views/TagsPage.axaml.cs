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
/// The Tags page's input: Enter or a double click on a tag searches for it, F2 renames it, Del deletes the selection, Down in
/// the filter goes to the list, and in the group editor Enter saves and Esc closes. The strip under the table comes and goes
/// without hiding the chosen row, and the focus stays in it when a rule's chip goes. When the list is read again it stays where it was (a tag that moved does not
/// take the view with it), with the focus on the same tag, or on the row in its place when it is gone.
/// </summary>
public partial class TagsPage : UserControl
{
    private TagsPageViewModel? _page;
    private List<(long Id, int Index, double Y)> _shown = [];   // the rows in view before the list is replaced
    private (long Id, int Index, bool InList)? _focused;
    private double _offset;
    private int _count;
    private long? _pressed;   // the row of the last single press
    private int _removed = -1;   // the place of the rule's ✕ that was pressed, until the chips are made anew

    public TagsPage()
    {
        InitializeComponent();
        TagList.AddHandler(KeyDownEvent, OnListKey, RoutingStrategies.Tunnel);
        TagList.DoubleTapped += OnDoubleTapped;
        TagFilter.KeyDown += OnFilterKey;
        Groups.KeyDown += OnEditorKey;
        AddGroup.KeyDown += OnEditorKey;
        GroupEditor.KeyDown += OnEditorKey;
        AddHandler(PointerPressedEvent, OnPressed, RoutingStrategies.Tunnel);
        TagList.SizeChanged += OnListResized;
        RuleList.AddHandler(Button.ClickEvent, OnRuleButton);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_page is not null)
        {
            _page.Rows.Replacing -= OnReplacing;
            _page.Rows.Replaced -= OnReplaced;
            _page.GroupList.PropertyChanged -= OnGroupsChanged;
            _page.Detail.RulesShown -= OnRulesShown;
        }

        _page = DataContext as TagsPageViewModel;
        if (_page is null) return;
        _page.Rows.Replacing += OnReplacing;
        _page.Rows.Replaced += OnReplaced;
        _page.GroupList.PropertyChanged += OnGroupsChanged;
        _page.Detail.RulesShown += OnRulesShown;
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

    /// <summary>Where the rows begin: a message over the page starts there.</summary>
    internal double TableTop => TagTable.Bounds.Y;

    private ScrollViewer? Scroll => TagList.Scroll as ScrollViewer;

    private static TagRowViewModel? RowOf(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as TagRowViewModel;

    // The rows in view and where they are, and the tag that has the focus (or whose button has it).
    private void OnReplacing(bool keepPlace)
    {
        _shown = [];
        _focused = null;
        if (!keepPlace || _page is null || Scroll is not { } scroll) return;
        _offset = scroll.Offset.Y;
        _count = _page.Rows.Count;
        _shown = [.. TagList.GetRealizedContainers()
            .Select(c => (Row: c.DataContext as TagRowViewModel, At: c.TranslatePoint(default, scroll), c.Bounds.Height, Control: c))
            .Where(c => c.Row is not null && c.At is { } at && at.Y + c.Height > 0 && at.Y < scroll.Viewport.Height)
            .OrderBy(c => c.At!.Value.Y)
            .Select(c => (c.Row!.Id, TagList.IndexFromContainer(c.Control), c.At!.Value.Y))];

        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Visual focus) return;
        if (TagList.IsVisualAncestorOf(focus))
        {
            if (RowOf(focus) is { } row) _focused = (row.Id, _page.Rows.IndexOfId(row.Id), true);
        }
        else if (TagButtons.IsVisualAncestorOf(focus) && _page.Selection.SelectedIndex is var at and >= 0 && at < _count)
        {
            _focused = (_page.Rows.IdAt(at), at, false);
        }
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
        if (this.TryFindResource("TagsPageRowHeight", out var height) && height is double row)
        {
            scroll.Offset = new Vector(0, Math.Max(0, Anchored(row) ?? _offset));
            TagList.UpdateLayout();
        }

        RestoreFocus(_page);
    }

    // The offset that leaves in place the first row in view that kept its place: still followed by the same row, and not
    // moved further than the rows added or removed (or moved within the view) explain. Null when no row did.
    private double? Anchored(double rowHeight)
    {
        var slack = Math.Abs(_page!.Rows.Count - _count) + _shown.Count;
        var left = _shown.Select(r => (r.Index, r.Y, Now: _page.Rows.IndexOfId(r.Id))).Where(r => r.Now >= 0).ToList();
        for (var i = 0; i + 1 < left.Count; i++)
        {
            var (index, y, now) = left[i];
            if (left[i + 1].Now == now + 1 && Math.Abs(now - index) <= slack) return (now * rowHeight) - y;
        }

        return null;
    }

    private void RestoreFocus(TagsPageViewModel page)
    {
        if (_focused is not var (id, index, inList)) return;
        var at = page.Rows.IndexOfId(id);
        if (at >= 0 && !inList) return;   // the button keeps the focus
        if (at >= 0 && TagList.ContainerFromIndex(at) is { } same)
        {
            same.Focus();
            return;
        }

        if (page.Rows.Count == 0)
        {
            TagFilter.Focus();
            return;
        }

        // Gone, or moved out of view: the row in its place takes the focus, and the selection when nothing else has it.
        var target = Math.Min(index, page.Rows.Count - 1);
        if (at < 0 && page.Selection.Count == 0) page.Selection.Select(target);
        TagList.ScrollIntoView(target);
        TagList.ContainerFromIndex(target)?.Focus();
    }

    /// <summary>Focuses the selected tag's row (else the first one), selecting nothing; the filter box when there is none.</summary>
    internal void FocusList()
    {
        if (_page is not { Rows.Count: > 0 } page)
        {
            TagFilter.Focus(NavigationMethod.Tab);
            return;
        }

        var index = Math.Max(0, page.Selection.SelectedIndex);
        TagList.ScrollIntoView(index);
        TagList.ContainerFromIndex(index)?.Focus(NavigationMethod.Tab);
    }

    // The first press of a double click opens the strip, which may move the row away from under the pointer: the second
    // still means that row, and nothing that lies there now.
    private void OnPressed(object? sender, PointerPressedEventArgs e)
    {
        var row = RowOf(e.Source);
        if (e.ClickCount == 2 && e.KeyModifiers == KeyModifiers.None && _pressed is { } id && row?.Id != id && _page is not null)
        {
            _pressed = null;
            e.Handled = true;
            _page.Open(_page.Rows.IndexOfId(id));
            return;
        }

        _pressed = e.GetCurrentPoint(this).Properties.IsLeftButtonPressed ? row?.Id : null;
    }

    // The strip took the list's lower part: the chosen row that was there comes back into view. The rows above stay.
    private void OnListResized(object? sender, SizeChangedEventArgs e)
    {
        var (before, now) = (e.PreviousSize.Height, e.NewSize.Height);
        if (now >= before) return;
        Dispatcher.UIThread.Post(() =>
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            var row = focused?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is { IsSelected: true } own && TagList.IsVisualAncestorOf(own)
                ? own
                : TagList.GetRealizedContainers().OfType<ListBoxItem>().FirstOrDefault(i => i.IsSelected);
            if (row?.TranslatePoint(default, TagList) is { } at && at.Y < before && at.Y + row.Bounds.Height > now) row.BringIntoView();
        });
    }

    private List<Button> Crosses() =>
        [.. RuleList.GetVisualDescendants().OfType<Button>().Where(b => b.Name == "PART_Remove" && b.IsEffectivelyVisible)];

    private void OnRuleButton(object? sender, RoutedEventArgs e)
    {
        if (e.Source is Button { Name: "PART_Remove" } cross) _removed = Crosses().IndexOf(cross);
    }

    // The pressed ✕ went with its chip: the next one takes the focus, or the strip's first button when none is left.
    private void OnRulesShown()
    {
        var at = _removed;
        _removed = -1;
        if (at < 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual;
            if (focused is not null && TopLevel.GetTopLevel(focused) is not null) return;   // the user went elsewhere
            UpdateLayout();
            var crosses = Crosses();
            Control next = crosses.Count > 0 ? crosses[Math.Min(at, crosses.Count - 1)] : TagRename;
            next.Focus(NavigationMethod.Tab);
        });
    }

    private void OnDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_page is null || RowOf(e.Source) is not { } row) return;
        _page.Open(_page.Rows.IndexOfId(row.Id));
    }

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        if (_page is null) return;
        if (e.Key is Key.Left or Key.Right)
        {
            e.Handled = true;   // the rows' panel is a grid's: one column of rows has nothing to either side
            return;
        }

        if (e.KeyModifiers != KeyModifiers.None) return;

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
