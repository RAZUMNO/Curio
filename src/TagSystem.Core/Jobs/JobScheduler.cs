namespace TagSystem.Core.Jobs;

/// <summary>
/// Persistent, prioritized, bounded job runner (frame §7). The UI thread never runs jobs.
/// All mutable state is guarded by one lock that is never held across an await, a store call,
/// a handler or an event, so subscribers may call back into the scheduler freely.
/// </summary>
public sealed class JobScheduler : IAsyncDisposable
{
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(10);

    private readonly IJobStore _store;
    private readonly int _max;
    private readonly Dictionary<string, JobHandler> _handlers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PriorityQueue<JobRecord, (int NegPriority, long Id)>> _queues = new(StringComparer.Ordinal);
    private readonly Dictionary<long, (CancellationTokenSource Cts, Task Task)> _running = [];
    private readonly HashSet<long> _known = [];            // queued or running here: guards against double-queuing
    private readonly HashSet<long> _cancelledQueued = [];
    private readonly HashSet<long> _finishedWhileResuming = [];
    private readonly Dictionary<string, string> _paused = new(StringComparer.Ordinal);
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

    /// <summary>Adds many jobs at once: the store writes 1,000 per transaction and the queue is pumped once.</summary>
    public async Task<IReadOnlyList<long>> EnqueueManyAsync(string type, IReadOnlyList<string> payloads, int priority = 0, long? batchId = null)
    {
        ThrowIfDisposed();
        await _enqueueGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var ids = await _store.AddManyAsync(type, payloads, priority, batchId).ConfigureAwait(false);
            lock (_lock)
            {
                for (var i = 0; i < ids.Count; i++)
                    Add(new JobRecord(ids[i], type, payloads[i], JobState.Queued, null, priority, 0, null, batchId), pump: false);
                Pump();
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

    /// <summary>Cancels a running or queued job. A queued job ends Cancelled when its turn comes (a paused type keeps it until resumed).</summary>
    public bool Cancel(long id)
    {
        lock (_lock)
        {
            if (_running.TryGetValue(id, out var r))
            {
                r.Cts.Cancel();
                return true;
            }

            return _known.Contains(id) && _cancelledQueued.Add(id);
        }
    }

    /// <summary>Completes when nothing runs and every queued job belongs to a paused type.</summary>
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

    public void Resume(string type)
    {
        lock (_lock)
        {
            if (!_paused.Remove(type)) return;
            Pump();
        }

        RaisePause(type, null);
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
            _known.RemoveWhere(id => !_running.ContainsKey(id));
            tasks = [.. _running.Values.Select(r => r.Task)];
        }

        await _shutdown.CancelAsync().ConfigureAwait(false);
        try
        {
            // Interrupted jobs stay Running in the store so ResumeAsync picks them up next start.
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
                if (_paused.ContainsKey(type) || !q.TryPeek(out _, out var key)) continue;
                if (best is null || key.CompareTo(bestKey) < 0) { best = q; bestKey = key; }
            }

            if (best is null) break;
            var job = best.Dequeue();
            var cts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
            if (_cancelledQueued.Remove(job.Id)) cts.Cancel();
            _running[job.Id] = (cts, Task.Run(() => RunAsync(job, cts.Token)));
        }

        UpdateIdle();
    }

    // Caller holds _lock.
    private void UpdateIdle()
    {
        var busy = _running.Count > 0;
        if (!busy)
        {
            foreach (var (type, q) in _queues)
            {
                if (q.Count > 0 && !_paused.ContainsKey(type)) { busy = true; break; }
            }
        }

        if (!busy) _idle.TrySetResult();
        else if (_idle.Task.IsCompleted) _idle = NewIdle(done: false);
    }

    private async Task RunAsync(JobRecord job, CancellationToken ct)
    {
        var final = JobState.Done;
        string? outcome = null, error = null, pauseReason = null;
        try
        {
            if (ct.IsCancellationRequested)
            {
                final = JobState.Cancelled;   // cancelled before it started
            }
            else
            {
                await _store.SetStateAsync(job.Id, JobState.Running).ConfigureAwait(false);
                Raise(job.Id, JobState.Running, null);
                JobHandler? handler;
                lock (_lock) _handlers.TryGetValue(job.Type, out handler);
                if (handler is null) throw new InvalidOperationException($"No handler for job type '{job.Type}'.");
                outcome = await handler(job, new Progress<double>(), ct).ConfigureAwait(false);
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

        // On shutdown an interrupted job is left as it is in the store (Running/Queued) so it resumes next start.
        var interrupted = final == JobState.Cancelled && _shutdown.IsCancellationRequested;
        var stored = pauseReason is not null ? JobState.Queued : final;
        if (!interrupted)
        {
            try
            {
                await _store.SetStateAsync(job.Id, stored, outcome, error ?? pauseReason).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                if (pauseReason is null) { final = JobState.Failed; outcome = null; error = $"state not saved: {e.Message}"; }
            }
        }

        if (pauseReason is not null)
        {
            // Pause first, requeue after the events: WhenIdleAsync must not complete before subscribers heard about it.
            if (TryPause(job.Type, pauseReason)) RaisePause(job.Type, pauseReason);
            Raise(job.Id, JobState.Queued, null);
            lock (_lock)
            {
                Release(job.Id);
                _known.Remove(job.Id);
                Add(job with { State = JobState.Queued });
                Pump();
            }

            return;
        }

        if (!interrupted) Raise(job.Id, final, outcome ?? error);
        lock (_lock)
        {
            Release(job.Id);
            _known.Remove(job.Id);
            if (_resuming) _finishedWhileResuming.Add(job.Id);
            Pump();
        }
    }

    // Caller holds _lock.
    private void Release(long id)
    {
        if (_running.Remove(id, out var r)) r.Cts.Dispose();
    }

    private void Raise(long id, JobState state, string? detail)
    {
        try { StateChanged?.Invoke(id, state, detail); }
        catch (Exception) { /* a faulty subscriber must not wedge the scheduler */ }
    }

    private void RaisePause(string type, string? reason)
    {
        try { PauseChanged?.Invoke(type, reason); }
        catch (Exception) { /* a faulty subscriber must not wedge the scheduler */ }
    }

    private static TaskCompletionSource NewIdle(bool done)
    {
        var t = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (done) t.SetResult();
        return t;
    }
}
