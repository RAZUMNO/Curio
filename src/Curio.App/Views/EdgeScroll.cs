using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Curio.App.Views;

/// <summary>
/// Scrolls a list by itself while something dragged is held near its top or bottom edge, faster nearer the edge. The owner
/// calls <see cref="Over"/> as the drag moves, <see cref="Leave"/> when it leaves an element and <see cref="Stop"/> when it
/// is over. UI thread only.
/// </summary>
internal sealed class EdgeScroll
{
    private static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(30);

    private CancellationTokenSource? _running;
    private ScrollViewer? _scroll;
    private Action? _scrolled;
    private double _step;   // per tick; negative: towards the top
    private bool _left;

    /// <summary>The wait between two steps (tests replace it).</summary>
    internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    /// <summary>
    /// The drag is at <paramref name="y"/> in <paramref name="scroll"/>. Within <see cref="Zone"/> of an edge it scrolls by up
    /// to the <c>DragScrollStep</c> token a tick; <paramref name="scrolled"/> runs after each step.
    /// </summary>
    internal void Over(ScrollViewer scroll, double y, Action? scrolled = null)
    {
        _left = false;
        var height = scroll.Bounds.Height;
        var zone = Math.Min(Zone(scroll, "DragScrollZone"), height / 2);
        var (near, direction) = y < height / 2 ? (y, -1) : (height - y, 1);
        if (zone <= 0 || near >= zone)
        {
            Stop();
            return;
        }

        _scroll = scroll;
        _scrolled = scrolled;
        _step = direction * Math.Max(1, Zone(scroll, "DragScrollStep") * (zone - Math.Max(0, near)) / zone);
        if (_running is null) _ = RunAsync(_running = new CancellationTokenSource());
    }

    /// <summary>
    /// The drag left an element. It is also raised on the way from one child to another, where the next <see cref="Over"/>
    /// follows at once; only without one the scrolling stops.
    /// </summary>
    internal void Leave()
    {
        _left = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_left) Stop();
        });
    }

    internal void Stop()
    {
        _running?.Cancel();
        _running = null;
    }

    private static double Zone(Control control, string token) =>
        control.TryFindResource(token, out var value) && value is double size ? size : 0;

    private async Task RunAsync(CancellationTokenSource running)
    {
        try
        {
            while (!running.IsCancellationRequested)
            {
                await Delay(Tick, running.Token);
                if (running.IsCancellationRequested || _scroll is not { } scroll) return;
                // Clamped here: an offset out of range is kept and applied again when the list grows.
                var to = Math.Clamp(scroll.Offset.Y + _step, 0, Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height));
                if (to == scroll.Offset.Y) continue;
                scroll.Offset = new Vector(scroll.Offset.X, to);
                _scrolled?.Invoke();
            }
        }
        catch (OperationCanceledException) when (running.IsCancellationRequested)
        {
        }
    }
}
