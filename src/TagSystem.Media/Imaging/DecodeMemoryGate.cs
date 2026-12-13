namespace TagSystem.Media.Imaging;

/// <summary>
/// Weighted gate bounding the memory of concurrent decodes, each weighted by its estimated peak (see
/// <see cref="MediaAnalyzer"/>, which runs no decode heavier than <see cref="BudgetBytes"/>). First come, first served.
/// A request larger than the budget waits for the gate to be empty and then runs alone, so it never deadlocks.
/// </summary>
public sealed class DecodeMemoryGate(long budgetBytes = 1L << 30)
{
    /// <summary>The bytes all leases together may hold (1 GiB by default).</summary>
    public long BudgetBytes => budgetBytes;

    private readonly object _lock = new();
    private readonly LinkedList<Waiter> _waiters = new();
    private long _used;

    /// <summary>Waits until <paramref name="bytes"/> (positive) fit the budget; dispose the lease to release them.</summary>
    public Task<IDisposable> EnterAsync(long bytes, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(bytes);
        ct.ThrowIfCancellationRequested();
        lock (_lock)
        {
            if (_waiters.Count == 0 && Fits(bytes))
            {
                _used += bytes;
                return Task.FromResult<IDisposable>(new Lease(this, bytes));
            }

            var waiter = new Waiter(bytes);
            waiter.Node = _waiters.AddLast(waiter);
            if (ct.CanBeCanceled)
            {
                waiter.Registration = ct.Register(() => Cancel(waiter, ct));
            }

            return waiter.Tcs.Task;
        }
    }

    private bool Fits(long bytes) => _used == 0 || bytes <= budgetBytes - _used;   // no overflow for huge weights

    private void Cancel(Waiter waiter, CancellationToken ct)
    {
        lock (_lock)
        {
            // Already granted: the caller owns a lease and must dispose it; nothing to undo here.
            if (waiter.Node?.List is null)
            {
                return;
            }

            _waiters.Remove(waiter.Node);
            waiter.Tcs.TrySetCanceled(ct);
            Pump();   // a cancelled head may have been what blocked smaller requests behind it
        }
    }

    private void Release(long bytes)
    {
        lock (_lock)
        {
            _used -= bytes;
            Pump();
        }
    }

    private void Pump()
    {
        while (_waiters.First is { Value: var w } node && Fits(w.Bytes))
        {
            _waiters.Remove(node);
            _used += w.Bytes;
            // Unregister, not Dispose: Dispose blocks until a running Cancel callback finishes, and that callback
            // waits for the lock held here (deadlock). A callback that already started finds the node gone and returns.
            w.Registration.Unregister();
            w.Tcs.TrySetResult(new Lease(this, w.Bytes));
        }
    }

    private sealed class Waiter(long bytes)
    {
        public long Bytes { get; } = bytes;
        public TaskCompletionSource<IDisposable> Tcs { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public LinkedListNode<Waiter>? Node { get; set; }
        public CancellationTokenRegistration Registration { get; set; }
    }

    private sealed class Lease(DecodeMemoryGate gate, long bytes) : IDisposable
    {
        private int _done;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0)
            {
                gate.Release(bytes);
            }
        }
    }
}
