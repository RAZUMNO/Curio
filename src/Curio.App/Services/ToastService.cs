using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;

namespace Curio.App.Services;

/// <summary>
/// The toast queue (spec §10): one toast at a time, in the order they came; a toast without actions hides after
/// <see cref="PlainDuration"/>, one with actions stays until an action ran or it was closed. Thread-safe: toasts come from
/// worker threads, and <see cref="Changed"/> is raised through the UI dispatcher. The view-model
/// <c>ToastHostViewModel</c> shows what <see cref="Current"/> holds.
/// </summary>
public sealed class ToastService : IToastService, IToastTracker, IDisposable
{
    /// <summary>How long a toast without actions stays.</summary>
    public static readonly TimeSpan PlainDuration = TimeSpan.FromSeconds(6);

    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _lock = new();
    private readonly Queue<ToastMessage> _queue = new();
    private ToastMessage? _current;
    private CancellationTokenSource? _timer;

    public ToastService(IUiDispatcher ui, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The toast on screen (or waiting for its turn when none is), raised on the UI thread.</summary>
    public event Action<ToastMessage?>? Changed;

    public ToastMessage? Current
    {
        get
        {
            lock (_lock) return _current;
        }
    }

    public void Show(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        ToastMessage? current;
        lock (_lock)
        {
            _queue.Enqueue(toast);
            if (_current is not null) return;
            AdvanceLocked();
            current = _current;
        }

        Raise(current);
    }

    public bool IsPending(ToastMessage toast)
    {
        lock (_lock) return ReferenceEquals(_current, toast) || _queue.Any(t => ReferenceEquals(t, toast));
    }

    public void Withdraw(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        lock (_lock)
        {
            for (var i = _queue.Count; i > 0; i--)
            {
                var queued = _queue.Dequeue();
                if (!ReferenceEquals(queued, toast)) _queue.Enqueue(queued);
            }
        }

        Close(toast);
    }

    /// <summary>
    /// Closes <paramref name="toast"/> when it is the toast on screen (its close button, or an action that ran) and shows
    /// the next one. A toast that was already closed does nothing: the toast that replaced it is not touched.
    /// </summary>
    public void Close(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        ToastMessage? current;
        lock (_lock)
        {
            if (!ReferenceEquals(_current, toast)) return;
            AdvanceLocked();
            current = _current;
        }

        Raise(current);
    }

    /// <summary>
    /// Runs the action and closes its toast, also when the action throws: the failure is traced and shown as a toast
    /// with the message, never thrown into the UI thread.
    /// </summary>
    public async Task RunAsync(ToastMessage toast, ToastAction action)
    {
        ArgumentNullException.ThrowIfNull(toast);
        ArgumentNullException.ThrowIfNull(action);
        try
        {
            await action.Run().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The toast action '{action.Label}' failed: {e.Message}");
            Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message), []));
        }
        finally
        {
            Close(toast);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _timer?.Cancel();
            _timer?.Dispose();
            _timer = null;
            _queue.Clear();
            _current = null;
        }
    }

    // Under _lock: moves to the next toast (or to none) and starts the plain toast's timer.
    private void AdvanceLocked()
    {
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
        _current = _queue.Count > 0 ? _queue.Dequeue() : null;
        if (_current is not { Actions.Count: 0 } plain) return;
        var timer = new CancellationTokenSource();
        _timer = timer;
        _ = HideAfterAsync(plain, timer.Token);
    }

    private async Task HideAfterAsync(ToastMessage toast, CancellationToken ct)
    {
        try
        {
            await _delay(PlainDuration, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;   // closed, replaced or disposed first
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The toast timer failed: {e.Message}");
            return;
        }

        ToastMessage? current;
        lock (_lock)
        {
            if (!ReferenceEquals(_current, toast) || ct.IsCancellationRequested) return;
            AdvanceLocked();
            current = _current;
        }

        Raise(current);
    }

    private void Raise(ToastMessage? current) => _ui.Post(() => Changed?.Invoke(current));
}
