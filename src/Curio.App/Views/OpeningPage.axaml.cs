using Avalonia;
using Avalonia.Controls;

namespace Curio.App.Views;

/// <summary>The page shows its column only after <see cref="ShowAfter"/>: a quick opening does not flash.</summary>
public partial class OpeningPage : UserControl
{
    private static readonly TimeSpan ShowAfter = TimeSpan.FromMilliseconds(200);
    private CancellationTokenSource? _waiting;

    public OpeningPage()
    {
        InitializeComponent();
        WindowHeight.Follow(this, Behind);
        Behind.FollowWords(OpeningColumn);
    }

    /// <summary>Test seam: the wait before the column shows.</summary>
    internal static Func<TimeSpan, CancellationToken, Task> Wait { get; set; } = Task.Delay;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (OpeningColumn.Opacity < 1) _ = ShowLaterAsync();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _waiting?.Cancel();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task ShowLaterAsync()
    {
        var waiting = _waiting = new CancellationTokenSource();
        try
        {
            await Wait(ShowAfter, waiting.Token);
            if (!waiting.IsCancellationRequested) OpeningColumn.Opacity = 1;
        }
        catch (OperationCanceledException)
        {
            // the page left before its time
        }
        finally
        {
            waiting.Dispose();
            if (_waiting == waiting) _waiting = null;
        }
    }
}
