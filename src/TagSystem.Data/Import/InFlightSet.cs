using System.Collections.Concurrent;

namespace TagSystem.Data.Import;

/// <summary>
/// Hashes currently being imported (ST-M1-2). A second claimant gets the first claim's task and waits for it; after the
/// release it claims again (the release removes the entry before completing the task, so a woken waiter never sees the
/// old claim). Only the claimant calls <see cref="Release"/>, exactly once. Waiters resume on the thread pool, never
/// inside <see cref="Release"/>.
/// </summary>
public sealed class InFlightSet<TKey> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, TaskCompletionSource> _map = new();

    /// <summary>True when the caller now owns <paramref name="key"/>; otherwise <paramref name="waitFor"/> completes when the owner releases it.</summary>
    public bool TryClaim(TKey key, out Task waitFor)
    {
        var mine = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var existing = _map.GetOrAdd(key, mine);
        if (ReferenceEquals(existing, mine))
        {
            waitFor = Task.CompletedTask;
            return true;
        }

        waitFor = existing.Task;
        return false;
    }

    public void Release(TKey key)
    {
        if (_map.TryRemove(key, out var tcs)) tcs.TrySetResult();
    }
}
