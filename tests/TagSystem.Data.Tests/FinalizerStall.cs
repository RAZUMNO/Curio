using System.Runtime.CompilerServices;

namespace TagSystem.Data.Tests;

/// <summary>
/// Holds the process's finalizer thread until disposed, so objects a garbage collection finds dead stay unfinalized
/// meanwhile: the worst case of a finalizer thread that lags behind a collection. One stall at a time (there is one
/// finalizer thread); a second <see cref="Begin"/> waits for the first to end.
/// </summary>
public sealed class FinalizerStall : IDisposable
{
    private static readonly SemaphoreSlim One = new(1, 1);
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(30);

    private readonly ManualResetEventSlim _started = new();
    private readonly ManualResetEventSlim _release = new();
    private int _disposed;

    private FinalizerStall()
    {
    }

    /// <summary>Returns once the finalizer thread is held.</summary>
    public static FinalizerStall Begin()
    {
        if (!One.Wait(Bound)) throw new TimeoutException("Another finalizer stall did not end.");
        var stall = new FinalizerStall();
        try
        {
            Plant(stall);
            GC.Collect();
            if (!stall._started.Wait(Bound)) throw new TimeoutException("The finalizer thread did not reach the stall.");
            return stall;
        }
        catch
        {
            stall.Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _release.Set();
        One.Release();
    }

    // Not inlined, so nothing in Begin's frame keeps the blocker alive and the collection finds it dead.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Plant(FinalizerStall stall) => _ = new Blocker(stall);

    private sealed class Blocker(FinalizerStall stall)
    {
        // Bounded, so a stall that is never disposed cannot hold the finalizer thread for the rest of the run.
        ~Blocker()
        {
            stall._started.Set();
            stall._release.Wait(Bound);
        }
    }
}
