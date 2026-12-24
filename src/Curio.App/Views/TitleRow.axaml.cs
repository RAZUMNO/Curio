using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>
/// The row above the grid. The message and the work in progress stand in it, beside what names the view; while less than
/// <c>MessageMinWidth</c> is free there, they move into <see cref="Overlay"/>, so the grid below never moves.
/// </summary>
public partial class TitleRow : UserControl
{
    public TitleRow()
    {
        InitializeComponent();
        NoticeSlot.SizeChanged += (_, _) => Place();
    }

    /// <summary>Where the message goes when the row is too narrow for it: over the top of what is below.</summary>
    public Decorator? Overlay { get; set; }

    private void Place()
    {
        if (Overlay is null || !this.TryFindResource("MessageMinWidth", out var value) || value is not double least) return;
        var to = NoticeSlot.Bounds.Width < least ? Overlay : NoticeSlot;
        if (ReferenceEquals(Notice.Parent, to)) return;
        ((Decorator)Notice.Parent!).Child = null;
        to.Child = Notice;
    }
}
