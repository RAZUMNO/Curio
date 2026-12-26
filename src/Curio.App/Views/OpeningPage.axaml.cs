using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Curio.App.Views;

/// <summary>The page shows its column only after <see cref="ShowAfter"/>: a quick opening does not flash.</summary>
public partial class OpeningPage : UserControl
{
    internal static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(200);
    private readonly DispatcherTimer _show;

    public OpeningPage()
    {
        InitializeComponent();
        _show = new DispatcherTimer { Interval = ShowAfter };
        _show.Tick += (_, _) =>
        {
            _show.Stop();
            OpeningColumn.Opacity = 1;
        };
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (OpeningColumn.Opacity < 1) _show.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _show.Stop();
        base.OnDetachedFromVisualTree(e);
    }
}
