using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;

namespace Curio.App.Services;

/// <summary>
/// The toast queue (spec §10): one toast at a time. Plain toasts follow each other and hide after
/// <see cref="PlainDuration"/>; one with actions stays until an action ran or it was closed, but never blocks:
/// <list type="bullet">
/// <item>A new Undo or failure takes the screen at once from a report, and a failure from an Undo too; what was
/// displaced waits and comes back.</item>
/// <item>A new Undo also takes it from a plain toast.</item>
/// <item>A report takes the screen from nothing: an Undo gives way to whatever waits after <see cref="PlainDuration"/>.</item>
/// <item>There is at most one report: the newest replaces the older.</item>
/// <item>News (<see cref="ToastMessage.IsNews"/>) has no place in the line: it shows while nothing else does.</item>
/// </list>
/// Thread-safe: toasts come from worker threads, and <see cref="Changed"/> is raised through the UI dispatcher. The
/// view-model <c>ToastHostViewModel</c> shows what <see cref="Current"/> holds.
/// </summary>
public sealed class ToastService : IToastService, IToastTracker, IDisposable
{
    /// <summary>How long a toast without actions stays, and how long an Undo keeps the screen while others wait.</summary>
    public static readonly TimeSpan PlainDuration = TimeSpan.FromSeconds(6);

    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly object _lock = new();
    private readonly LinkedList<ToastMessage> _queue = new();
    private ToastMessage? _current;
    private ToastMessage? _news;   // waits until nothing else has the screen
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
        bool changed;
        lock (_lock)
        {
            var before = _current;
            if (toast.IsNews) AddNewsLocked(toast);
            else
            {
                if (_current is { IsNews: true })
                {
                    _news = _current;
                    _current = null;
                }

                if (toast.IsReport) AddReportLocked(toast);
                else AddLocked(toast);
            }

            StartTimerLocked();
            changed = !ReferenceEquals(before, _current);
        }

        if (changed) Raise();
    }

    public bool IsPending(ToastMessage toast)
    {
        lock (_lock)
        {
            return ReferenceEquals(_current, toast) || ReferenceEquals(_news, toast)
                || _queue.Any(t => ReferenceEquals(t, toast));
        }
    }

    public void Withdraw(ToastMessage toast) => Close(toast);

    /// <summary>
    /// Takes <paramref name="toast"/> away (its close button, an action that ran, or an offer that is no longer good): from
    /// the screen, showing the next one, or from the line. A toast that was already closed does nothing: the toast that
    /// replaced it is not touched.
    /// </summary>
    public void Close(ToastMessage toast)
    {
        ArgumentNullException.ThrowIfNull(toast);
        lock (_lock)
        {
            if (!ReferenceEquals(_current, toast))
            {
                if (ReferenceEquals(_news, toast)) _news = null;
                RemoveQueuedLocked(t => ReferenceEquals(t, toast));
                return;
            }

            AdvanceLocked();
        }

        Raise();
    }

    /// <summary>
    /// Runs the action and closes its toast (unless <see cref="ToastAction.KeepsMessage"/>), also when the action throws: the failure is traced and shown as a toast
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
            if (!action.KeepsMessage) Close(toast);
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            StopTimerLocked();
            _queue.Clear();
            _current = null;
            _news = null;
        }
    }

    private static bool IsUndo(ToastMessage toast) => toast is { IsReport: false, IsNews: false, Actions.Count: > 0 };

    // The five methods below run under _lock.
    private void AddLocked(ToastMessage toast)
    {
        if (_current is null)
        {
            ShowLocked(toast);
        }
        else if (_current.IsReport || (IsUndo(_current) && toast.Actions.Count == 0))
        {
            // The sticky toast waits behind the plain ones already in line, so it comes back after them.
            _queue.AddLast(_current);
            ShowLocked(toast);
        }
        else if (_current.Actions.Count == 0 && toast.Actions.Count > 0)
        {
            _queue.AddFirst(_current);
            ShowLocked(toast);
        }
        else
        {
            var sticky = _queue.First;
            while (sticky is not null && sticky.Value.Actions.Count == 0) sticky = sticky.Next;
            if (sticky is null) _queue.AddLast(toast);
            else _queue.AddBefore(sticky, toast);
        }
    }

    private void AddReportLocked(ToastMessage report)
    {
        RemoveQueuedLocked(t => t.IsReport);
        if (_current is null || _current.IsReport) ShowLocked(report);
        else _queue.AddLast(report);
    }

    private void AddNewsLocked(ToastMessage news)
    {
        if (_current is null || _current.IsNews) ShowLocked(news);
        else _news = news;
    }

    private void RemoveQueuedLocked(Func<ToastMessage, bool> match)
    {
        for (var node = _queue.First; node is not null;)
        {
            var next = node.Next;
            if (match(node.Value)) _queue.Remove(node);
            node = next;
        }
    }

    private void ShowLocked(ToastMessage toast)
    {
        StopTimerLocked();
        _current = toast;
    }

    // Moves to the next toast (or to none).
    private void AdvanceLocked()
    {
        StopTimerLocked();
        _current = _queue.First?.Value;
        if (_current is not null) _queue.RemoveFirst();
        else (_current, _news) = (_news, null);
        StartTimerLocked();
    }

    // A plain toast's time runs while it shows; an Undo's only while something waits for the screen; a report and news
    // have none.
    private void StartTimerLocked()
    {
        if (_timer is not null || _current is not { } toast || toast.IsReport || toast.IsNews) return;
        if (IsUndo(toast) && _queue.Count == 0) return;
        var timer = new CancellationTokenSource();
        _timer = timer;
        _ = HideAfterAsync(toast, timer.Token);
    }

    private void StopTimerLocked()
    {
        _timer?.Cancel();
        _timer?.Dispose();
        _timer = null;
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

        lock (_lock)
        {
            if (!ReferenceEquals(_current, toast) || ct.IsCancellationRequested) return;
            var undo = IsUndo(toast);
            if (undo && _queue.Count == 0)
            {
                StopTimerLocked();   // what waited is gone: the Undo stays
                return;
            }

            AdvanceLocked();
            if (undo)
            {
                _queue.AddLast(toast);   // still on offer: it comes back
                StartTimerLocked();
            }
        }

        Raise();
    }

    // What is current when the UI gets there, not when this was posted: two threads can post in either order.
    private void Raise() => _ui.Post(() => Changed?.Invoke(Current));
}
