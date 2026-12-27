using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Layout;
using Curio.App.ViewModels;

namespace Curio.App.Views;

/// <summary>
/// The row above the grid. The message and the work in progress stand in it, beside what names the view; while less than
/// <c>MessageMinWidth</c> is free there, or the message's text would get less than its least room, they move into
/// <see cref="Overlay"/>, one under the other, so the grid below never moves.
/// </summary>
public partial class TitleRow : UserControl
{
    private readonly AvaloniaList<Control> _entries = [];

    public TitleRow()
    {
        InitializeComponent();
        // Not only the width: another message or other work can ask for more.
        LayoutUpdated += (_, _) => Place();
        // Filled as it opens, so that it shows the order of that moment.
        // The menu's own list is set first: its presenter follows the list it was made with.
        var menu = (MenuFlyout)SortButton.Flyout!;
        menu.ItemsSource = _entries;
        menu.Opening += (_, _) => Fill();
    }

    private void Fill()
    {
        _entries.Clear();
        if (DataContext is not LibraryPageViewModel { Title: var title }) return;
        foreach (var key in title.SortKeys()) _entries.Add(Entry(key, "key"));
        _entries.Add(new Separator());
        foreach (var direction in title.Directions()) _entries.Add(Entry(direction, "direction"));
    }

    private static MenuItem Entry(SortChoice choice, string group)
    {
        var item = new MenuItem
        {
            Header = choice.Text, ToggleType = MenuItemToggleType.Radio, GroupName = group, IsChecked = choice.IsChecked,
            IsEnabled = choice.IsEnabled,
        };
        item.Click += (_, _) => choice.Choose();
        return item;
    }

    /// <summary>Where the message goes when the row is too narrow for it: over the top of what is below.</summary>
    public Decorator? Overlay { get; set; }

    private void Place()
    {
        if (Overlay is null || !this.TryFindResource("MessageMinWidth", out var value) || value is not double least) return;
        var width = NoticeSlot.Bounds.Width;
        var over = width < least || !Notice.Fits(width);
        var to = over ? Overlay : NoticeSlot;
        if (ReferenceEquals(Notice.Parent, to)) return;
        ((Decorator)Notice.Parent!).Child = null;
        Notice.Stacked = over;
        Work.HorizontalAlignment = over ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        Work.Classes.Set("plate", over);
        to.Child = Notice;
    }
}
