using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace TagSystem.Core.Jobs;

// Store-write failures (StoreErrorReason): pending final states, the store_error pause and the replay that Resume starts.
// Same lock rules as the rest of the class: no store call, await, handler or event under _lock.
public sealed partial class JobScheduler
{
    // Saves a final state. When the store refuses it, the state is kept in memory as pending (Saved.Pending), the type
    // pauses (store_error) and Resume saves it again; StateChanged reports it only once saved. While the scheduler shuts down
    // the state is dropped instead (Saved.Dropped): the store still holds the job Queued or Running, so it resumes next start.
    private async Task<Saved> TrySaveFinalAsync(long id, string type, JobState final, string? outcome, string? error)
    {
        try
        {
            await _store.SetStateAsync(id, final, outcome, error).ConfigureAwait(false);
            return Saved.Yes;
        }
        catch (Exception e)
        {
            return PauseForStoreError(type, id, final, e, new PendingFinal(type, final, outcome, error)) ? Saved.Pending : Saved.Dropped;
        }
    }

    // Saves the type's pending final states one by one, oldest job first, then lets its queue run. A refusal re-records the
    // state, pauses the type again and ends this replay under one lock, then reports outside it: WhenIdleAsync never completes
    // before the pause is visible, and a Resume that sees the pause (a PauseChanged subscriber, say) starts a fresh replay.
    private async Task SavePendingFinalsAsync(string type, Task go)
    {
        await go.ConfigureAwait(false);
        while (true)
        {
            long id;
            PendingFinal? pending;
            lock (_lock)
            {
                if (_disposed || !TryTakePendingFinal(type, out id, out pending))
                {
                    _replaying.Remove(type);
                    Pump();
                    return;
                }
            }

            try
            {
                await _store.SetStateAsync(id, pending.State, pending.Outcome, pending.Error).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                PauseForStoreError(type, id, pending.State, e, pending, endsReplay: true);
                return;
            }

            lock (_lock) Forget(id);
            Raise(id, pending.State, pending.Outcome ?? pending.Error);
        }
    }

    // Caller holds _lock. Removes and returns the type's pending final state with the lowest job id.
    private bool TryTakePendingFinal(string type, out long id, [NotNullWhen(true)] out PendingFinal? pending)
    {
        id = long.MaxValue;
        pending = null;
        foreach (var (key, p) in _pendingFinal)
        {
            if (p.Type == type && key < id) { id = key; pending = p; }
        }

        if (pending is null) return false;
        _pendingFinal.Remove(id);
        return true;
    }

    // The store refused the write of `state` for job `id`. Under one lock: ends the type's replay (endsReplay, called by
    // the replay itself) and, unless the scheduler shuts down, records the pending final state (if any) and pauses the type
    // with store_error; then reports outside it. False when shutting down: nothing is recorded, a dropped final state forgets
    // its job, and the store's row resumes it next start.
    private bool PauseForStoreError(string type, long id, JobState state, Exception e, PendingFinal? pending = null, bool endsReplay = false)
    {
        bool raise = false, paused;
        lock (_lock)
        {
            if (endsReplay) _replaying.Remove(type);
            paused = !_disposed;
            if (paused)
            {
                if (pending is not null) _pendingFinal[id] = pending;
                raise = !_paused.TryGetValue(type, out var reason) || reason != StoreErrorReason;
                _paused[type] = StoreErrorReason;
            }
            else if (pending is not null)
            {
                Forget(id);
            }

            UpdateIdle();
        }

        var effect = paused ? $"job type '{type}' pauses ({StoreErrorReason})" : "shutting down: it resumes next start";
        Trace.TraceError($"JobScheduler: the store refused to save job {id} as {state}; {effect}: {e}");
        if (raise) RaisePause(type, StoreErrorReason);
        return paused;
    }

    private enum Saved { Yes, Pending, Dropped }

    private sealed record PendingFinal(string Type, JobState State, string? Outcome, string? Error);
}
