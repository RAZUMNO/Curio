using Avalonia.Threading;
using Curio.App.ViewModels;

namespace Curio.App.Services;

/// <summary>
/// Shows toasts on the UI thread, one at a time in the order they were shown. A toast without actions hides after
/// <see cref="PlainLifetime"/>; one with actions stays until it is acted on or closed. Showing one never takes the keyboard
/// focus.
/// </summary>
public sealed class ToastService : IToastService
{
    /// <summary>How long a toast without actions stays.</summary>
    public static readonly TimeSpan PlainLifetime = TimeSpan.FromSeconds(6);

    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private ToastHostViewModel? _host;
    private CancellationTokenSource? _timer;

    /// <param name="ui">Posts to the UI thread (a notice can arrive on a worker thread).</param>
    /// <param name="delay">Waits (<see cref="Task.Delay(TimeSpan, CancellationToken)"/> in the app; the tests control time).</param>
    public ToastService(IUiDispatcher ui, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The host the first toast created; the shell shows it over the library.</summary>
    public ToastHostViewModel Host => _host ??= new ToastHostViewModel(this, _delay);

    /// <summary>Raised on the UI thread when a toast is shown; the shell's host subscribes and shows it.</summary>
    public event Action<ToastMessage>? ToastShown;

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        _ui.Post(() =>
        {
            ToastShown?.Invoke(toast);
            _ = ArmAsync(toast);
        });
    }

    /// <summary>
    /// Starts the plain toast's six seconds. A toast with actions gets no timer at all: it stays until it is acted on or
    /// closed. A second toast cancels the first one's timer, so only the newest one hides by itself.
    /// </summary>
    private async Task ArmAsync(ToastMessage toast)
    {
        _timer?.Cancel();
        if (toast.Actions.Count > 0) return;
        var timer = new CancellationTokenSource();
        _timer = timer;
        try
        {
            await _delay(PlainLifetime, timer.Token);
            if (Host.Current == toast) Host.Hide();
        }
        catch (OperationCanceledException)
        {
            // Another toast took its place, or the user closed this one.
        }
        finally
        {
            timer.Dispose();
        }
    }
}