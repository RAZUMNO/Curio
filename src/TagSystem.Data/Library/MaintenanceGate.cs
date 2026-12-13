namespace TagSystem.Data.Library;

/// <summary>Thrown when trash, restore, purge, an Import review action or a settings save is asked for while a files-root move holds or waits for the library's files.</summary>
public sealed class LibraryBusyException() : Exception("The library is busy moving its files.");

/// <summary>
/// The reader/writer gate over the library's files (ST-M1-11): trash, restore, purge and the library check hold it shared,
/// a files-root move (Task 17) holds it exclusively. Fair: waiters are served in arrival order, and a waiting exclusive entry
/// keeps new shared entries out (writer preference), so a stream of shared holders cannot starve a move. Shared waiters that
/// reach the head of the queue together are let in together. <see cref="TryEnterShared"/> never waits. Disposing a lease
/// twice releases it once. A cancelled wait takes nothing and lets the waiters behind it move up.
/// </summary>
public sealed class MaintenanceGate
{
    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _waiters = [];
    private int _shared;
    private bool _exclusive;

    /// <summary>A shared lease, or null while an exclusive entry holds the gate or waits for it.</summary>
    public IDisposable? TryEnterShared()
    {
        lock (_lock)
        {
            if (_exclusive || _waiters.Count > 0) return null;
            _shared++;
            return new Lease(this, exclusive: false);
        }
    }

    /// <summary>
    /// True while an exclusive entry waits for the gate. A long shared holder (a purge of a large backlog) checks it between
    /// steps and lets go, so a files-root move does not wait for, and refuse every trash and restore during, all of it.
    /// </summary>
    internal bool ExclusiveWaiting
    {
        get
        {
            lock (_lock) return _waiters.Any(w => w.Exclusive);
        }
    }

    /// <summary>A shared lease, once no exclusive entry holds the gate or arrived before this call.</summary>
    public Task<IDisposable> EnterSharedAsync(CancellationToken ct) => EnterAsync(exclusive: false, ct);

    /// <summary>The exclusive lease, once every shared holder and every earlier waiter has left.</summary>
    public Task<IDisposable> EnterExclusiveAsync(CancellationToken ct) => EnterAsync(exclusive: true, ct);

    private Task<IDisposable> EnterAsync(bool exclusive, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return Task.FromCanceled<IDisposable>(ct);
        Waiter w;
        lock (_lock)
        {
            if (_waiters.Count == 0 && CanEnterLocked(exclusive))
            {
                EnterLocked(exclusive);
                return Task.FromResult<IDisposable>(new Lease(this, exclusive));
            }

            w = new Waiter(exclusive);
            _waiters.AddLast(w.Node);
        }

        return ct.CanBeCanceled ? WaitAsync(w, ct) : w.Granted.Task;
    }

    // Disposes the registration when the wait ends, so a long-lived token does not collect one per wait.
    private async Task<IDisposable> WaitAsync(Waiter w, CancellationToken ct)
    {
        using (ct.Register(() => Cancel(w, ct)))
        {
            return await w.Granted.Task.ConfigureAwait(false);
        }
    }

    // A wait that was granted first keeps its lease: the caller receives it and must dispose it.
    private void Cancel(Waiter w, CancellationToken ct)
    {
        lock (_lock)
        {
            if (w.Node.List is null) return;
            _waiters.Remove(w.Node);
            PumpLocked();
        }

        w.Granted.TrySetCanceled(ct);
    }

    private bool CanEnterLocked(bool exclusive) => exclusive ? !_exclusive && _shared == 0 : !_exclusive;

    private void EnterLocked(bool exclusive)
    {
        if (exclusive) _exclusive = true;
        else _shared++;
    }

    // Grants from the head of the queue while the head can enter. Completing under the lock is safe: continuations run asynchronously.
    private void PumpLocked()
    {
        while (_waiters.First is { } node && CanEnterLocked(node.Value.Exclusive))
        {
            _waiters.RemoveFirst();
            EnterLocked(node.Value.Exclusive);
            node.Value.Granted.TrySetResult(new Lease(this, node.Value.Exclusive));
        }
    }

    private void Release(bool exclusive)
    {
        lock (_lock)
        {
            if (exclusive) _exclusive = false;
            else _shared--;
            PumpLocked();
        }
    }

    private sealed class Waiter
    {
        public Waiter(bool exclusive)
        {
            Exclusive = exclusive;
            Node = new LinkedListNode<Waiter>(this);
        }

        public bool Exclusive { get; }
        public LinkedListNode<Waiter> Node { get; }
        public TaskCompletionSource<IDisposable> Granted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Lease(MaintenanceGate gate, bool exclusive) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release(exclusive);
        }
    }
}
