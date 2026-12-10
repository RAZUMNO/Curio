using System.Collections.Concurrent;
using TagSystem.Core.Jobs;

namespace TagSystem.Core.Tests;

public class JobSchedulerTests
{
    [Fact]
    public async Task Runs_by_priority_with_bounded_concurrency()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 2);
        var running = 0; var max = 0; var order = new ConcurrentQueue<string>();
        var gates = new[] { new TaskCompletionSource(), new TaskCompletionSource() };
        var blocks = -1;
        s.Register("t", async (job, _, ct) =>
        {
            var n = Interlocked.Increment(ref running);
            max = Math.Max(max, n);
            order.Enqueue(job.Payload);
            if (job.Payload == "block") await gates[Interlocked.Increment(ref blocks)].Task;
            await Task.Delay(5, ct);
            Interlocked.Decrement(ref running);
            return "ok";
        });
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "low", priority: 0);
        await s.EnqueueAsync("t", "high", priority: 10);
        gates[0].SetResult();   // frees one slot: "high" must take it, "low" must wait for the other
        while (order.Count < 3) await Task.Delay(5, TestContext.Current.CancellationToken);
        gates[1].SetResult();
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2, max);
        Assert.Equal(new[] { "block", "block", "high", "low" }, order.ToArray());
    }

    [Fact]
    public async Task Failures_and_resume()
    {
        var store = new MemoryJobStore();
        var id = await store.AddAsync("t", "left-running", 0, null);
        await store.SetStateAsync(id, JobState.Running);
        await using var s = new JobScheduler(store, 1);
        var ran = new ConcurrentBag<string>();
        s.Register("t", (job, _, _) => { ran.Add(job.Payload); return job.Payload == "bad" ? throw new InvalidOperationException("nope") : Task.FromResult<string?>("ok"); });
        await s.ResumeAsync();
        var bad = await s.EnqueueAsync("t", "bad");
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Contains("left-running", ran);
        Assert.Equal(JobState.Failed, store.Get(bad).State);
        Assert.Equal("nope", store.Get(bad).LastError);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task EnqueueMany_runs_every_job_once()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 4);
        var ran = new ConcurrentBag<string>();
        s.Register("t", (job, _, _) => { ran.Add(job.Payload); return Task.FromResult<string?>("ok"); });
        var payloads = Enumerable.Range(0, 2500).Select(i => i.ToString()).ToList();
        var ids = await s.EnqueueManyAsync("t", payloads, priority: 1, batchId: 9);
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(2500, ids.Distinct().Count());
        Assert.Equal(payloads.Order(), ran.Order());
        Assert.All(ids, id => Assert.Equal(JobState.Done, store.Get(id).State));
    }

    [Fact]
    public async Task Pause_requeues_the_job_and_holds_its_type_until_resumed()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var attempts = 0;
        string? reason = "unset";
        s.PauseChanged += (_, r) => reason = r;
        s.Register("t", (_, _, _) => Interlocked.Increment(ref attempts) == 1
            ? throw new PauseQueueException("disk_full")
            : Task.FromResult<string?>("ok"));
        s.Register("other", (_, _, _) => Task.FromResult<string?>("ok"));

        var id = await s.EnqueueAsync("t", "a");
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var other = await s.EnqueueAsync("other", "b");
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal("disk_full", reason);
        Assert.True(s.IsPaused("t"));
        Assert.Equal(JobState.Queued, store.Get(id).State);
        Assert.Equal(JobState.Done, store.Get(other).State);
        Assert.Equal(1, attempts);

        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(id).State);
        Assert.Equal(2, attempts);
        Assert.Null(reason);
    }

    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Priority_is_stable_by_id_within_equal_priority()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var order = new ConcurrentQueue<string>();
        var gate = new TaskCompletionSource();
        s.Register("t", async (job, _, _) => { order.Enqueue(job.Payload); if (job.Payload == "first") await gate.Task; return "ok"; });
        await s.EnqueueAsync("t", "first", 5);
        await s.EnqueueAsync("t", "a");
        await s.EnqueueAsync("t", "b");
        await s.EnqueueAsync("t", "c");
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "first", "a", "b", "c" }, order.ToArray());
    }

    [Fact]
    public async Task Cancel_running_job_ends_cancelled()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource();
        s.Register("t", async (_, _, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); return "x"; });
        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.Cancel(id));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(id).State);
        Assert.False(s.Cancel(id));
    }

    [Fact]
    public async Task Cancel_queued_job_never_runs()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var gate = new TaskCompletionSource();
        var ran = new ConcurrentBag<string>();
        s.Register("t", async (job, _, _) => { ran.Add(job.Payload); await gate.Task; return "ok"; });
        await s.EnqueueAsync("t", "blocker");
        var queued = await s.EnqueueAsync("t", "victim");
        Assert.True(s.Cancel(queued));
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "blocker" }, ran.ToArray());
        Assert.Equal(JobState.Cancelled, store.Get(queued).State);
    }

    [Fact]
    public async Task Resume_runs_each_unfinished_job_exactly_once_even_when_called_twice()
    {
        var store = new MemoryJobStore();
        var a = await store.AddAsync("t", "a", 0, null);
        var b = await store.AddAsync("t", "b", 0, null);
        await store.SetStateAsync(b, JobState.Running);
        await using var s = new JobScheduler(store, 2);
        var gate = new TaskCompletionSource();
        var runs = new ConcurrentQueue<string>();
        s.Register("t", async (job, _, _) => { runs.Enqueue(job.Payload); await gate.Task; return "ok"; });
        await s.ResumeAsync();
        await s.ResumeAsync();   // both jobs are now known to the scheduler (running or queued)
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "a", "b" }, runs.Order().ToArray());
        Assert.Equal(JobState.Done, store.Get(a).State);
        Assert.Equal(JobState.Done, store.Get(b).State);
    }

    [Fact]
    public async Task WhenIdle_does_not_complete_while_a_job_runs()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var gate = new TaskCompletionSource();
        s.Register("t", async (_, _, _) => { await gate.Task; return "ok"; });
        await s.EnqueueAsync("t", "a");
        var idle = s.WhenIdleAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(idle.IsCompleted);
        gate.SetResult();
        await idle.WaitAsync(Limit, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenIdle_completes_immediately_when_nothing_was_queued()
    {
        await using var s = new JobScheduler(new MemoryJobStore(), 1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Event_subscribers_may_call_back_into_the_scheduler()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        var seen = 0;
        s.StateChanged += (id, _, _) =>
        {
            // Would deadlock if events were raised while the scheduler's lock is held by another thread waiting on us.
            _ = s.IsPaused("t");
            s.Cancel(id);
            Task.Run(() => s.IsPaused("t")).Wait(Limit);
            Interlocked.Increment(ref seen);
        };
        s.PauseChanged += (type, _) => Task.Run(() => s.IsPaused(type)).Wait(Limit);
        await s.EnqueueAsync("t", "a");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        s.Pause("t", "x");
        s.Resume("t");
        Assert.True(seen >= 2);
    }

    [Fact]
    public async Task A_throwing_subscriber_does_not_wedge_the_scheduler()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        s.StateChanged += (_, _, _) => throw new InvalidOperationException("subscriber bug");
        var id = await s.EnqueueAsync("t", "a");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task Dispose_cancels_and_awaits_running_handlers_and_leaves_them_resumable()
    {
        var store = new MemoryJobStore();
        var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource();
        var finished = 0;
        s.Register("t", async (_, _, ct) =>
        {
            started.SetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            finally { Interlocked.Exchange(ref finished, 1); }
            return "x";
        });
        var running = await s.EnqueueAsync("t", "a");
        var queued = await s.EnqueueAsync("t", "b");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await s.DisposeAsync().AsTask().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, finished);
        Assert.Equal(JobState.Running, store.Get(running).State);   // interrupted, so it resumes
        Assert.Equal(JobState.Queued, store.Get(queued).State);
        await s.DisposeAsync();   // idempotent
    }

    [Fact]
    public async Task Paused_type_does_not_block_other_types_and_idle_ignores_paused_jobs()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        s.Register("u", (_, _, _) => Task.FromResult<string?>("ok"));
        s.Pause("t", "manual");
        var held = await s.EnqueueAsync("t", "a", priority: 100);
        var free = await s.EnqueueAsync("u", "b");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Get(held).State);
        Assert.Equal(JobState.Done, store.Get(free).State);
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(held).State);
    }

    [Fact]
    public async Task Many_jobs_across_threads_each_run_exactly_once()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 8);
        var counts = new ConcurrentDictionary<string, int>();
        s.Register("t", (job, _, _) => { counts.AddOrUpdate(job.Payload, 1, (_, n) => n + 1); return Task.FromResult<string?>("ok"); });
        await Task.WhenAll(Enumerable.Range(0, 8).Select(t => Task.Run(async () =>
        {
            for (var i = 0; i < 100; i++) await s.EnqueueAsync("t", $"{t}-{i}", priority: i % 3);
        })));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(800, counts.Count);
        Assert.All(counts.Values, n => Assert.Equal(1, n));
    }

    [Fact]
    public async Task Resource_gates_have_the_documented_widths()
    {
        using var g = new ResourceGates();
        Assert.Equal(2, g.Io.CurrentCount);
        Assert.Equal(Environment.ProcessorCount, g.Cpu.CurrentCount);
        await Task.CompletedTask;
    }
}

public sealed class MemoryJobStore : IJobStore
{
    private readonly ConcurrentDictionary<long, JobRecord> _jobs = new();
    private long _next;
    public JobRecord Get(long id) => _jobs[id];
    public Task<long> AddAsync(string type, string payload, int priority, long? batchId)
    {
        var id = Interlocked.Increment(ref _next);
        _jobs[id] = new JobRecord(id, type, payload, JobState.Queued, null, priority, 0, null, batchId);
        return Task.FromResult(id);
    }
    public async Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId)
    {
        var ids = new List<long>(payloads.Count);
        foreach (var p in payloads) ids.Add(await AddAsync(type, p, priority, batchId));
        return ids;
    }
    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null)
    {
        _jobs.AddOrUpdate(id, _ => throw new KeyNotFoundException(), (_, j) => j with { State = state, Outcome = outcome ?? j.Outcome, LastError = error, Attempts = state == JobState.Running ? j.Attempts + 1 : j.Attempts });
        return Task.CompletedTask;
    }
    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync() =>
        Task.FromResult<IReadOnlyList<JobRecord>>(_jobs.Values.Where(j => j.State is JobState.Queued or JobState.Running).OrderBy(j => j.Id).ToList());
    public Task DeleteBatchAsync(long batchId)
    {
        foreach (var j in _jobs.Values.Where(j => j.BatchId == batchId)) _jobs.TryRemove(j.Id, out _);
        return Task.CompletedTask;
    }
}
