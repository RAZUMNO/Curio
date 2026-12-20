using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace TagSystem.Core.Jobs;

/// <summary>
/// Persistent, prioritized, bounded job runner (frame §7). The UI thread never runs jobs.
/// All mutable state is guarded by one lock that is never held across an await, a store call,
/// a handler or an event, so subscribers may call back into the scheduler freely.
/// When the store refuses one of the scheduler's own state writes (such as SQLITE_FULL), the job's type pauses with
/// <see cref="StoreErrorReason"/> instead of failing the job: an unsaved start puts the job back unrun, and an unsaved final
/// state is kept in memory, saved again by <see cref="Resume"/> and reported only once saved. One exception: a job whose
/// handler paused its type (<see cref="PauseQueueException"/>) is reported Queued even when that write is refused, so its row
/// may still read Running, which the store also treats as "resume next start".
/// </summary>
public sealed class JobScheduler : IAsyncDisposable
{
    /// <summary>The <see cref="PauseChanged"/> reason when the scheduler could not save a job's state (spec §9.1: a full disk pauses, it does not fail every job).</summary>
    public const string StoreErrorReason = "store_error";

    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(10);
    private const int EnqueueSlice = 1000;   // one store transaction per slice

    private readonly IJobStore _store;
    private readonly int _max;
    private readonly Dictionary<string, JobHandler> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PriorityQueue<JobRecord, (int NegPriority, long Id)>> _queues = new(StringComparer.Ordinal);
    private readonly Dictionary<long, Run> _running = [];
    private readonly Dictionary<long, Task> _cancelling = [];   // queued jobs cancelled by Cancel, saving their Cancelled state
    private readonly HashSet<long> _known = [];            // queued, running or cancelling here: guards against double-queuing
    private readonly HashSet<long> _finishedWhileResuming = [];
    private readonly Dictionary<string, string> _paused = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _holds = new(StringComparer.Ordinal);          // HoldAsync leases per type
    private readonly Dictionary<string, int> _runningByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TaskCompletionSource> _drained = new(StringComparer.Ordinal);   // a hold waits: no job of the type runs
    private readonly Dictionary<long, PendingFinal> _pendingFinal = [];   // finished jobs whose final state the store refused; still known here
    private readonly Dictionary<string, Task> _replaying = new(StringComparer.Ordinal);   // Resume saving a type's pending final states; its queue waits
    private readonly object _lock = new();
    private readonly SemaphoreSlim _enqueueGate = new(1, 1);   // makes "store add + queue push" atomic against ResumeAsync
    private readonly CancellationTokenSource _shutdown = new();
    private TaskCompletionSource _idle = NewIdle(done: true);
    private bool _resuming;
    private bool _disposed;
    private Task? _disposing;

    public JobScheduler(IJobStore store, int maxConcurrency)
    {
        _store = store;
        _max = Math.Max(1, maxConcurrency);
    }

    /// <summary>Raised outside the scheduler's lock. For <see cref="JobState.Done"/> the string is the outcome, for <see cref="JobState.Failed"/> the error message.</summary>
    public event Action<long, JobState, string?>? StateChanged;

    /// <summary>Raised outside the scheduler's lock. A null reason means the type was resumed.</summary>
    public event Action<string, string?>? PauseChanged;

    public void Register(string type, JobHandler handler)
    {
        lock (_lock) _handlers[type] = handler;
    }

    public async Task<long> EnqueueAsync(string type, string payload, int priority = 0, long? batchId = null)
    {
        ThrowIfDisposed();
        await _enqueueGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var id = await _store.AddAsync(type, payload, priority, batchId).ConfigureAwait(false);
            lock (_lock) Add(new JobRecord(id, type, payload, JobState.Queued, null, priority, 0, null, batchId));
            return id;
        }
        finally
        {
            _enqueueGate.Release();
        }
    }

    /// <summary>
    /// Adds many jobs at once, 1,000 per store call (one transaction each); each slice is queued as soon as it commits,
    /// so work starts early and a failing later slice leaves no committed job unqueued. The failure reaches the caller.
    /// </summary>
    public async Task<IReadOnlyList<long>> EnqueueManyAsync(string type, IReadOnlyList<string> payloads, int priority = 0, long? batchId = null)
    {
        ThrowIfDisposed();
        await _enqueueGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var ids = new List<long>(payloads.Count);
            for (var start = 0; start < payloads.Count; start += EnqueueSlice)
            {
                ThrowIfDisposed();
                var slice = payloads.Count <= EnqueueSlice ? payloads : [.. payloads.Skip(start).Take(EnqueueSlice)];
                var sliceIds = await _store.AddManyAsync(type, slice, priority, batchId).ConfigureAwait(false);
                lock (_lock)
                {
                    for (var i = 0; i < sliceIds.Count; i++)
                        Add(new JobRecord(sliceIds[i], type, slice[i], JobState.Queued, null, priority, 0, null, batchId), pump: false);
                    Pump();
                }

                ids.AddRange(sliceIds);
            }

            return ids;
        }
        finally
        {
            _enqueueGate.Release();
        }
    }

    /// <summary>Re-queues every job the store holds as Queued or Running (a Running job at start-up was interrupted). Jobs already known here are skipped, so each runs once.</summary>
    public async Task ResumeAsync()
    {
        ThrowIfDisposed();
        await _enqueueGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_lock) { _resuming = true; _finishedWhileResuming.Clear(); }
            try
            {
                var jobs = await _store.LoadUnfinishedAsync().ConfigureAwait(false);
                lock (_lock)
                {
                    foreach (var job in jobs)
                    {
                        // A job that finished after the snapshot was taken must not run again.
                        if (_known.Contains(job.Id) || _finishedWhileResuming.Contains(job.Id)) continue;
                        Add(job with { State = JobState.Queued }, pump: false);
                    }

                    Pump();
                }
            }
            finally
            {
                lock (_lock) { _resuming = false; _finishedWhileResuming.Clear(); }
            }
        }
        finally
        {
            _enqueueGate.Release();
        }
    }

    /// <summary>
    /// Cancels a running or queued job; false when the id is neither. A queued job (paused type or not) leaves its queue
    /// at once and its Cancelled state is saved in the background (dispose waits for it). A running job's token is
    /// cancelled outside the lock and its callbacks run on the thread pool, never on the caller's thread; a callback
    /// that throws is reported to <see cref="Trace"/>.
    /// A cancelled job is never requeued, also when its handler then throws <see cref="PauseQueueException"/>.
    /// </summary>
    public bool Cancel(long id)
    {
        CancellationTokenSource cts;
        lock (_lock)
        {
            if (!_running.TryGetValue(id, out var run)) return TryCancelQueued(id);
            run.CancelRequested = true;
            cts = run.Cts;
        }

        _ = CancelOutsideLockAsync(id, cts);
        return true;
    }

    /// <summary>Completes when nothing runs and every queued job belongs to a paused or held type.</summary>
    public Task WhenIdleAsync()
    {
        lock (_lock) return _idle.Task;
    }

    public bool IsPaused(string type)
    {
        lock (_lock) return _paused.ContainsKey(type);
    }

    public void Pause(string type, string reason)
    {
        if (TryPause(type, reason)) RaisePause(type, reason);
    }

    /// <summary>
    /// Lets the type's queued jobs run again. Final states the store refused earlier (<see cref="StoreErrorReason"/>) are saved
    /// first, on a worker, after the resume event; the queue waits for them, and a new refusal pauses the type again.
    /// </summary>
    public void Resume(string type)
    {
        TaskCompletionSource? go = null;
        lock (_lock)
        {
            if (!_paused.Remove(type)) return;
            if (!_replaying.ContainsKey(type) && _pendingFinal.Values.Any(p => p.Type == type))
            {
                go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _replaying[type] = SavePendingFinalsAsync(type, go.Task);   // returns at its first await: no store call under the lock
            }

            Pump();
        }

        RaisePause(type, null);
        go?.SetResult();   // after the resume event, so a new store_error pause is never reported before it
    }

    /// <summary>
    /// Keeps the jobs of <paramref name="type"/> queued (none starts; for <see cref="WhenIdleAsync"/> they are not runnable)
    /// until the returned lease is disposed, and completes once no job of that type runs any more. Holds nest and are
    /// independent of <see cref="Pause"/>: a type runs again when it is neither paused nor held. Disposing a lease twice
    /// releases it once. A cancelled wait takes no hold.
    /// </summary>
    public async Task<IAsyncDisposable> HoldAsync(string type, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        Task drained;
        lock (_lock)
        {
            _holds[type] = _holds.GetValueOrDefault(type) + 1;
            UpdateIdle();
            drained = DrainedLocked(type);
        }

        var hold = new Hold(this, type);
        try
        {
            await drained.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await hold.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return hold;
    }

    public ValueTask DisposeAsync()
    {
        lock (_lock) _disposing ??= DisposeCoreAsync();
        return new ValueTask(_disposing);
    }

    private async Task DisposeCoreAsync()
    {
        Task[] tasks;
        lock (_lock)
        {
            _disposed = true;
            _queues.Clear();
            _known.RemoveWhere(id => !_running.ContainsKey(id) && !_cancelling.ContainsKey(id));
            tasks = [.. _running.Values.Select(r => r.Task), .. _cancelling.Values, .. _replaying.Values];
            _pendingFinal.Clear();   // unsaved, those jobs stay Running in the store and resume next start
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);
        try
        {
            // Interrupted jobs stay Running in the store so ResumeAsync picks them up next start; cancelled ones save Cancelled.
            await Task.WhenAll(tasks).WaitAsync(DisposeTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // A handler ignored cancellation; do not hang shutdown on it.
        }

        lock (_lock) UpdateIdle();
    }

    private bool TryPause(string type, string reason)
    {
        lock (_lock)
        {
            if (!_paused.TryAdd(type, reason)) return false;
            UpdateIdle();
            return true;
        }
    }

    private void ReleaseHold(string type)
    {
        lock (_lock)
        {
            if (--_holds[type] == 0) _holds.Remove(type);
            Pump();
        }
    }

    // Caller holds _lock.
    private bool IsBlocked(string type) => _paused.ContainsKey(type) || _holds.ContainsKey(type) || _replaying.ContainsKey(type);

    // Caller holds _lock. Completes when no job of the type runs.
    private Task DrainedLocked(string type)
    {
        if (_runningByType.GetValueOrDefault(type) == 0) return Task.CompletedTask;
        if (!_drained.TryGetValue(type, out var tcs)) _drained[type] = tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return tcs.Task;
    }

    private void ThrowIfDisposed()
    {
        lock (_lock) ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private void Add(JobRecord job, bool pump = true)
    {
        if (_disposed || !_known.Add(job.Id)) return;
        if (!_queues.TryGetValue(job.Type, out var q)) _queues[job.Type] = q = new();
        q.Enqueue(job, (-job.Priority, job.Id));
        if (pump) Pump();
    }

    // Caller holds _lock. Starts as many runnable jobs as there are free slots, best (priority, id) first across unpaused types.
    private void Pump()
    {
        while (!_disposed && _running.Count < _max)
        {
            PriorityQueue<JobRecord, (int NegPriority, long Id)>? best = null;
            (int NegPriority, long Id) bestKey = default;
            foreach (var (type, q) in _queues)
            {
                if (IsBlocked(type) || !q.TryPeek(out _, out var key)) continue;
                if (best is null || key.CompareTo(bestKey) < 0) { best = q; bestKey = key; }
            }

            if (best is null) break;
            var job = best.Dequeue();
            var run = new Run(CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token), job.Type);
            _running[job.Id] = run;
            _runningByType[job.Type] = _runningByType.GetValueOrDefault(job.Type) + 1;
            run.Task = Task.Run(() => RunAsync(job, run));
        }

        UpdateIdle();
    }

    // Caller holds _lock.
    private void UpdateIdle()
    {
        var busy = _running.Count > 0 || _cancelling.Count > 0 || _replaying.Count > 0;
        if (!busy)
        {
            foreach (var (type, q) in _queues)
            {
                if (q.Count > 0 && !IsBlocked(type)) { busy = true; break; }
            }
        }

        if (!busy) _idle.TrySetResult();
        else if (_idle.Task.IsCompleted) _idle = NewIdle(done: false);
    }

    private async Task RunAsync(JobRecord job, Run run)
    {
        var ct = run.Cts.Token;
        var current = job;
        var final = JobState.Done;
        string? outcome = null, error = null, pauseReason = null;
        try
        {
            ct.ThrowIfCancellationRequested();   // shut down before it started
            switch (await MarkRunningAsync(job, run).ConfigureAwait(false))
            {
                case Start.Requeued:
                    return;
                case Start.Cancelled:
                    final = JobState.Cancelled;
                    break;
                default:
                    current = job with { State = JobState.Running, Attempts = job.Attempts + 1 };   // the store counted this attempt
                    Raise(job.Id, JobState.Running, null);
                    JobHandler? handler;
                    lock (_lock) _handlers.TryGetValue(job.Type, out handler);
                    if (handler is null) throw new InvalidOperationException($"No handler for job type '{job.Type}'.");
                    outcome = await handler(current, new Progress<double>(), ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            final = JobState.Cancelled;
        }
        catch (PauseQueueException p)
        {
            pauseReason = p.Reason;
        }
        catch (Exception e)
        {
            final = JobState.Failed;
            error = e.Message;
        }

        if (pauseReason is not null)
        {
            if (await PauseAndRequeueAsync(current, run, pauseReason).ConfigureAwait(false)) return;
            final = JobState.Cancelled;   // Cancel came first: the type still pauses, the job does not come back
        }

        // On shutdown an interrupted job is left as it is in the store (Running/Queued) so it resumes next start;
        // a job the user cancelled is saved Cancelled all the same.
        bool cancelRequested;
        lock (_lock) cancelRequested = run.CancelRequested;
        var interrupted = final == JobState.Cancelled && !cancelRequested && _shutdown.IsCancellationRequested;
        var save = interrupted ? Saved.Dropped : await TrySaveFinalAsync(job.Id, job.Type, final, outcome, error).ConfigureAwait(false);
        if (save == Saved.Yes) Raise(job.Id, final, outcome ?? error);

        lock (_lock)
        {
            Release(job.Id);
            // A pending final state keeps the job known (also once a replay has taken it): only its successful save, or a
            // drop at shutdown, forgets it, so ResumeAsync cannot queue it again meanwhile.
            if (save != Saved.Pending) Forget(job.Id);
            Pump();
        }
    }

    // Saves the Running state. When the store refuses it the type pauses (store_error) and the job goes back to the front of
    // its queue, unrun and with no attempt counted; a job Cancel claimed meanwhile ends Cancelled instead.
    private async Task<Start> MarkRunningAsync(JobRecord job, Run run)
    {
        try
        {
            await _store.SetStateAsync(job.Id, JobState.Running).ConfigureAwait(false);
            return Start.Running;
        }
        catch (Exception e)
        {
            // Pause first, requeue after the event: WhenIdleAsync must not complete before subscribers heard about it.
            PauseForStoreError(job.Type, job.Id, JobState.Running, e);
            lock (_lock)
            {
                if (run.CancelRequested) return Start.Cancelled;
                Release(job.Id);
                _known.Remove(job.Id);
                Add(job, pump: false);   // same (priority, id) key: the front of its queue (a no-op once disposed: it resumes next start)
                Pump();
            }

            return Start.Requeued;
        }
    }

    // Returns false, without requeuing, when Cancel claimed the job before or during the pause.
    private async Task<bool> PauseAndRequeueAsync(JobRecord job, Run run, string reason)
    {
        bool cancelled;
        lock (_lock) cancelled = run.CancelRequested;
        var storeRefused = false;
        if (!cancelled)
        {
            try
            {
                await _store.SetStateAsync(job.Id, JobState.Queued, error: reason).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                // The job stays Running in the store, which also resumes next start; the type pauses for the store instead.
                // The row may read Running while the job is reported Queued below (Task 14's Jobs list reads job rows).
                storeRefused = true;
                PauseForStoreError(job.Type, job.Id, JobState.Queued, e);
            }
        }

        // Pause first, requeue after the events: WhenIdleAsync must not complete before subscribers heard about it.
        if (!storeRefused && TryPause(job.Type, reason)) RaisePause(job.Type, reason);
        if (cancelled) return false;
        Raise(job.Id, JobState.Queued, null);   // also after a refused write: queued in memory, still Running in the store
        lock (_lock)
        {
            if (run.CancelRequested) return false;   // Cancel arrived while the events ran
            Release(job.Id);
            _known.Remove(job.Id);
            Add(job with { State = JobState.Queued });
            Pump();
        }

        return true;
    }

    // CancelAsync sets the token at once and runs its callbacks on the thread pool. It reports through its task, which is
    // observed here: a disposed token means the job finished and released it after Cancel left the lock (benign);
    // anything else is a handler's cancellation callback that threw, reported like a throwing subscriber.
    private static async Task CancelOutsideLockAsync(long id, CancellationTokenSource cts)
    {
        try
        {
            await cts.CancelAsync().ConfigureAwait(false);
        }
        catch (ObjectDisposedException)
        {
            // The job finished and released its token in the meantime.
        }
        catch (Exception e)
        {
            Trace.TraceError($"JobScheduler: a cancellation callback of job {id} threw: {e}");
        }
    }

    // Caller holds _lock. Takes a queued job out of its queue and saves it Cancelled in the background.
    private bool TryCancelQueued(long id)
    {
        if (!_known.Contains(id)) return false;
        var probe = new JobRecord(id, string.Empty, string.Empty, JobState.Queued, null, 0, 0, null, null);
        foreach (var q in _queues.Values)
        {
            if (!q.Remove(probe, out var removed, out _, JobIdComparer.Instance)) continue;
            _cancelling[id] = Task.Run(() => FinishCancelledAsync(id, removed.Type));
            UpdateIdle();
            return true;
        }

        return false;   // already cancelling
    }

    private async Task FinishCancelledAsync(long id, string type)
    {
        var save = await TrySaveFinalAsync(id, type, JobState.Cancelled, null, null).ConfigureAwait(false);
        if (save == Saved.Yes) Raise(id, JobState.Cancelled, null);
        lock (_lock)
        {
            _cancelling.Remove(id);
            if (save != Saved.Pending) Forget(id);
            UpdateIdle();
        }
    }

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

    // Caller holds _lock. A job that finished while ResumeAsync holds an older snapshot must not run again.
    private void Forget(long id)
    {
        _known.Remove(id);
        if (_resuming) _finishedWhileResuming.Add(id);
    }

    // Caller holds _lock. The last running job of a type lets the holds waiting for it in.
    private void Release(long id)
    {
        if (!_running.Remove(id, out var r)) return;
        r.Cts.Dispose();
        if (--_runningByType[r.Type] > 0) return;
        _runningByType.Remove(r.Type);
        if (_drained.Remove(r.Type, out var drained)) drained.TrySetResult();
    }

    // A faulty subscriber must not wedge the scheduler: its exception is reported and swallowed.
    private void Raise(long id, JobState state, string? detail)
    {
        try { StateChanged?.Invoke(id, state, detail); }
        catch (Exception e) { Trace.TraceError($"JobScheduler: a {nameof(StateChanged)} subscriber threw: {e}"); }
    }

    private void RaisePause(string type, string? reason)
    {
        try { PauseChanged?.Invoke(type, reason); }
        catch (Exception e) { Trace.TraceError($"JobScheduler: a {nameof(PauseChanged)} subscriber threw: {e}"); }
    }

    private static TaskCompletionSource NewIdle(bool done)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (done) t.SetResult();
        return t;
    }

    private enum Start { Running, Requeued, Cancelled }

    private enum Saved { Yes, Pending, Dropped }

    private sealed record PendingFinal(string Type, JobState State, string? Outcome, string? Error);

    private sealed class Run(CancellationTokenSource cts, string type)
    {
        public CancellationTokenSource Cts { get; } = cts;

        public string Type { get; } = type;

        public Task Task { get; set; } = Task.CompletedTask;

        /// <summary>Set under the lock by <see cref="Cancel"/> only (shutdown does not set it).</summary>
        public bool CancelRequested { get; set; }
    }

    private sealed class Hold(JobScheduler owner, string type) : IAsyncDisposable
    {
        private int _done;

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _done, 1) == 0) owner.ReleaseHold(type);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class JobIdComparer : IEqualityComparer<JobRecord>
    {
        public static readonly JobIdComparer Instance = new();

        public bool Equals(JobRecord? x, JobRecord? y) => x?.Id == y?.Id;

        public int GetHashCode(JobRecord obj) => obj.Id.GetHashCode();
    }
}
