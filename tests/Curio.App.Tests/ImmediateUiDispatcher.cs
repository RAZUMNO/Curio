using Curio.App.Services;

namespace Curio.App.Tests;

/// <summary>
/// Runs every posted action inline on the calling thread: view-model tests need no dispatcher loop. Not for a whole shell
/// with a library: its workers would do the UI's work while the test does it too (<see cref="UiThreadDispatcher"/>).
/// </summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    public static readonly ImmediateUiDispatcher Instance = new();

    public int Posts { get; private set; }

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        Posts++;
        action();
    }
}

/// <summary>Queues every posted action until <see cref="RunAll"/> runs them (the test decides when the UI catches up).</summary>
public sealed class QueuedUiDispatcher : IUiDispatcher
{
    private readonly object _lock = new();
    private readonly Queue<Action> _queue = new();

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        lock (_lock) _queue.Enqueue(action);
    }

    public int Count
    {
        get
        {
            lock (_lock) return _queue.Count;
        }
    }

    /// <summary>Runs the oldest posted action, if any.</summary>
    public void RunOne()
    {
        Action? next;
        lock (_lock) _queue.TryDequeue(out next);
        next?.Invoke();
    }

    /// <summary>Runs what was posted, including what those actions post.</summary>
    public void RunAll()
    {
        while (true)
        {
            Action next;
            lock (_lock)
            {
                if (_queue.Count == 0) return;
                next = _queue.Dequeue();
            }

            next();
        }
    }
}

/// <summary>
/// Inline on the UI thread, else posted there: for a window or a shell that workers tell things. Only in an
/// <c>[AvaloniaFact]</c>, which must not block its thread while it waits for the shell.
/// </summary>
public sealed class UiThreadDispatcher : IUiDispatcher
{
    public static readonly UiThreadDispatcher Instance = new();

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
