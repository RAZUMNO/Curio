using Curio.App.Services;

namespace Curio.App.Tests;

/// <summary>Runs every posted action inline on the calling thread: view-model tests need no dispatcher loop.</summary>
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
