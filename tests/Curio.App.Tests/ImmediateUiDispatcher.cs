using System.Collections.Concurrent;
using Curio.App.Services;

namespace Curio.App.Tests;

/// <summary>
/// An <see cref="IUiDispatcher"/> that runs what it is given at once, on the calling thread. The app posts to the UI thread;
/// a test that drives a view-model from its own thread needs no dispatcher pump, and a posted action that throws fails the
/// test where it was posted (the app's dispatcher would put it on the UI thread's unhandled-exception path).
/// </summary>
public sealed class ImmediateUiDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _posted = new();

    /// <summary>How many actions were posted (a count, so a test can tell "nothing happened" from "nothing yet").</summary>
    public int Posted => _posted.Count;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _posted.Enqueue(action);
        action();
    }
}

/// <summary>
/// A dispatcher that keeps what it is given until <see cref="RunPosted"/> runs it: a test that checks what a view-model does
/// on a worker thread's notice before the UI thread picks it up.
/// </summary>
public sealed class QueuedUiDispatcher : IUiDispatcher
{
    private readonly ConcurrentQueue<Action> _posted = new();

    public int Posted => _posted.Count;

    public void Post(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        _posted.Enqueue(action);
    }

    /// <summary>Runs everything posted so far, in order. Actions posted while this runs are left for the next call.</summary>
    public void RunPosted()
    {
        while (_posted.TryDequeue(out var action)) action();
    }
}