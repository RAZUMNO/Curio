using Avalonia.Controls;
using Avalonia.Layout;

namespace Curio.App.Views;

/// <summary>
/// The row above the grid. The message and the work in progress stand in it, beside what names the view; while less than
/// <c>MessageMinWidth</c> is free there, or the message's text would get less than its least room, they move into
/// <see cref="Overlay"/>, one under the other, so the grid below never moves.
/// </summary>
public partial class TitleRow : UserControl
{
    public TitleRow()
    {
        InitializeComponent();
        // Not only the width: another message or other work can ask for more.
        LayoutUpdated += (_, _) => Place();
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
