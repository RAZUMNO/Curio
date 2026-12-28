using System.Collections.Concurrent;
using System.Diagnostics;
using Curio.Core.Jobs;

namespace Curio.Core.Tests;

public class JobSchedulerTests
{
    [Fact]
    public async Task Runs_by_priority_with_bounded_concurrency()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 2);
        var running = 0; var max = 0; var order = new ConcurrentQueue<string>();
        var maxLock = new object();
        var gates = new[] { new TaskCompletionSource(), new TaskCompletionSource() };
        var blocks = -1;
        var bothBlocksStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var threeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (job, _, ct) =>
        {
            var n = Interlocked.Increment(ref running);
            lock (maxLock) max = Math.Max(max, n);
            order.Enqueue(job.Payload);
            if (order.Count >= 3) threeStarted.TrySetResult();
            if (job.Payload == "block")
            {
                var mine = Interlocked.Increment(ref blocks);
                if (mine == 1) bothBlocksStarted.TrySetResult();
                await gates[mine].Task;
            }

            await Task.Delay(5, ct);
            Interlocked.Decrement(ref running);
            return "ok";
        });
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "block", priority: 100);
        await s.EnqueueAsync("t", "low", priority: 0);
        await s.EnqueueAsync("t", "high", priority: 10);
        await bothBlocksStarted.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);   // both slots hold a block
        gates[0].SetResult();   // frees one slot: "high" must take it, "low" must wait for the other
        await threeStarted.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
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
    public async Task A_type_with_a_running_limit_leaves_the_other_slots_free()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 3);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = 0; var most = 0;
        var other = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("loop", async (_, _, _) =>
        {
            most = Math.Max(most, Interlocked.Increment(ref slow));
            await gate.Task;
            Interlocked.Decrement(ref slow);
            return null;
        }, maxRunning: 1);
        s.Register("t", (_, _, _) => { other.TrySetResult(); return Task.FromResult<string?>(null); });
        for (var i = 0; i < 5; i++) await s.EnqueueAsync("loop", "x", priority: 50);
        await s.EnqueueAsync("t", "y");
        await other.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);   // five higher-priority jobs did not take every slot
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, most);
    }

    [Fact]
    public async Task A_yielding_type_waits_while_the_types_it_yields_to_have_work()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 4);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        s.Register("loop", (job, _, _) => { order.Enqueue(job.Payload); return Task.FromResult<string?>(null); }, yieldsTo: ["import"]);
        s.Register("import", async (job, _, _) => { await gate.Task; order.Enqueue(job.Payload); return null; });
        await s.EnqueueAsync("import", "i1");
        await s.EnqueueAsync("loop", "l1", priority: 50);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Empty(order);   // an import runs: the loop waits although slots are free
        Assert.False(s.WhenIdleAsync().IsCompleted);
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(["i1", "l1"], order);

        // A paused type has no work to wait for.
        s.Pause("import", "disk_full");
        await s.EnqueueAsync("import", "i2");
        await s.EnqueueAsync("loop", "l2");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(["i1", "l1", "l2"], order);
    }

    [Fact]
    public async Task A_yielding_type_waits_for_a_job_queued_behind_full_slots()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 1);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        s.Register("t", async (job, _, _) => { await gate.Task; order.Enqueue(job.Payload); return null; });
        s.Register("loop", (job, _, _) => { order.Enqueue(job.Payload); return Task.FromResult<string?>(null); }, yieldsTo: ["import"]);
        s.Register("import", (job, _, _) => { order.Enqueue(job.Payload); return Task.FromResult<string?>(null); });
        await s.EnqueueAsync("t", "other", priority: 100);
        await s.EnqueueAsync("loop", "l", priority: 50);
        await s.EnqueueAsync("import", "i");
        gate.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(["other", "i", "l"], order);
    }

    [Fact]
    public async Task A_resumed_type_goes_before_the_waiting_jobs_that_yield_to_it()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, maxConcurrency: 4);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var import = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var order = new ConcurrentQueue<string>();
        s.Register("loop", async (job, _, _) => { if (job.Payload == "l1") await first.Task; order.Enqueue(job.Payload); return null; },
            maxRunning: 1, yieldsTo: ["import"]);
        s.Register("import", async (job, _, _) => { await import.Task; order.Enqueue(job.Payload); return null; });
        s.Pause("import", "disk_full");
        await s.EnqueueAsync("import", "i");
        await s.EnqueueAsync("loop", "l1", priority: 50);
        await s.EnqueueAsync("loop", "l2", priority: 50);

        s.Resume("import");
        first.SetResult();
        for (var waited = System.Diagnostics.Stopwatch.StartNew(); order.IsEmpty && waited.Elapsed < Limit;)
            await Task.Delay(5, TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(["l1"], order);   // the second loop waits for the import that now runs
        import.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(["l1", "i", "l2"], order);
    }

    [Fact]
    public async Task The_reason_of_a_pause_can_be_read_until_resumed()
    {
        await using var s = new JobScheduler(new MemoryJobStore(), 1);
        Assert.Null(s.PauseReason("t"));
        s.Pause("t", "disk_full");
        s.Pause("t", "another");
        Assert.Equal("disk_full", s.PauseReason("t"));
        Assert.Null(s.PauseReason("other"));
        s.Resume("t");
        Assert.Null(s.PauseReason("t"));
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
        var stateCallbacks = new ConcurrentQueue<bool>();
        var pauseCallbacks = new ConcurrentQueue<bool>();
        s.StateChanged += (id, _, _) =>
        {
            // Would deadlock if events were raised while the scheduler's lock is held by another thread waiting on us.
            _ = s.IsPaused("t");
            s.Cancel(id);
            stateCallbacks.Enqueue(Task.Run(() => s.IsPaused("t")).Wait(Limit));
        };
        s.PauseChanged += (type, _) => pauseCallbacks.Enqueue(Task.Run(() => s.IsPaused(type)).Wait(Limit));
        await s.EnqueueAsync("t", "a");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        s.Pause("t", "x");
        s.Resume("t");
        Assert.True(stateCallbacks.Count >= 2);
        Assert.All(stateCallbacks, Assert.True);
        Assert.Equal(new[] { true, true }, pauseCallbacks.ToArray());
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
    public void Resource_gates_have_the_documented_widths()
    {
        using var g = new ResourceGates();
        Assert.Equal(2, g.Io.CurrentCount);
        Assert.Equal(Environment.ProcessorCount, g.Cpu.CurrentCount);
    }

    [Fact]
    public async Task Cancel_does_not_hold_the_lock_while_the_handler_unwinds()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (_, _, ct) =>
        {
            var wait = new TaskCompletionSource().Task.WaitAsync(ct);   // registered on the token before the test cancels
            started.TrySetResult();
            await wait;
            return "x";
        });
        var lockFree = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.StateChanged += (_, state, _) =>
        {
            // Another thread must be able to take the scheduler's lock while the Cancelled event runs.
            if (state == JobState.Cancelled) lockFree.TrySetResult(Task.Run(() => s.IsPaused("t")).Wait(Limit));
        };
        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.Cancel(id));
        Assert.True(await lockFree.Task.WaitAsync(Limit * 2, TestContext.Current.CancellationToken));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(id).State);
    }

    [Fact]
    public async Task Cancel_does_not_run_handler_code_on_the_calling_thread()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        using var insideCancel = new ThreadLocal<bool>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unwoundInsideCancel = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (_, _, ct) =>
        {
            var wait = new TaskCompletionSource().Task.WaitAsync(ct);   // registered on the token before the test cancels
            started.TrySetResult();
            try { await wait; }
            finally { unwoundInsideCancel.TrySetResult(insideCancel.Value); }
            return "x";
        });
        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        insideCancel.Value = true;   // the caller may be the UI thread, which never runs jobs
        try { Assert.True(s.Cancel(id)); }
        finally { insideCancel.Value = false; }
        Assert.False(await unwoundInsideCancel.Task.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(id).State);
    }

    [Fact]
    public async Task Cancel_queued_job_of_a_paused_type_ends_cancelled_at_once()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var runs = 0;
        s.Register("t", (_, _, _) => { Interlocked.Increment(ref runs); return Task.FromResult<string?>("ok"); });
        var cancelled = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.StateChanged += (id, state, _) => { if (state == JobState.Cancelled) cancelled.TrySetResult(id); };
        s.Pause("t", "manual");
        var job = await s.EnqueueAsync("t", "a");
        Assert.True(s.Cancel(job));
        Assert.Equal(job, await cancelled.Task.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(job).State);
        Assert.False(s.Cancel(job));
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task Cancel_queued_job_then_dispose_is_durable_and_the_job_never_resumes()
    {
        var store = new MemoryJobStore();
        var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource();
        s.Register("t", async (_, _, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "x"; });
        await s.EnqueueAsync("t", "blocker");
        var victim = await s.EnqueueAsync("t", "victim");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.Cancel(victim));
        await s.DisposeAsync().AsTask().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(victim).State);

        await using var again = new JobScheduler(store, 1);
        var ran = new ConcurrentQueue<string>();
        again.Register("t", (job, _, _) => { ran.Enqueue(job.Payload); return Task.FromResult<string?>("ok"); });
        await again.ResumeAsync();
        await again.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "blocker" }, ran.ToArray());
    }

    [Fact]
    public async Task Cancel_of_a_running_job_stays_durable_when_dispose_comes_before_it_unwinds()
    {
        var store = new MemoryJobStore();
        var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (_, _, ct) =>
        {
            started.TrySetResult();
            await release.Task;   // ignores the token until released
            ct.ThrowIfCancellationRequested();
            return "x";
        });
        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.Cancel(id));
        var disposing = s.DisposeAsync().AsTask();
        release.SetResult();
        await disposing.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(id).State);   // the user's cancel wins over "interrupted, resume later"
    }

    [Fact]
    public async Task EnqueueMany_queues_each_committed_slice_even_when_a_later_slice_fails()
    {
        var store = new HookedJobStore(new MemoryJobStore()) { FailOnChunk = 2 };
        await using var s = new JobScheduler(store, 4);
        var runs = 0;
        s.Register("t", (_, _, _) => { Interlocked.Increment(ref runs); return Task.FromResult<string?>("ok"); });
        var payloads = Enumerable.Range(0, 2500).Select(i => i.ToString()).ToList();
        await Assert.ThrowsAsync<IOException>(() => s.EnqueueManyAsync("t", payloads));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1000, store.Inner.Count);
        Assert.Equal(1000, runs);
    }

    [Fact]
    public async Task A_throwing_subscriber_is_reported_to_trace()
    {
        using var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            var store = new MemoryJobStore();
            await using var s = new JobScheduler(store, 1);
            s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
            s.StateChanged += (_, _, _) => throw new InvalidOperationException("state subscriber bug 5c1e");
            s.PauseChanged += (_, _) => throw new InvalidOperationException("pause subscriber bug 5c1e");
            await s.EnqueueAsync("t", "a");
            await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
            s.Pause("t", "x");
            Assert.Contains(listener.Lines, l => l.Contains("state subscriber bug 5c1e", StringComparison.Ordinal));
            Assert.Contains(listener.Lines, l => l.Contains("pause subscriber bug 5c1e", StringComparison.Ordinal));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task A_throwing_cancellation_callback_is_reported_to_trace()
    {
        using var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            var store = new MemoryJobStore();
            await using var s = new JobScheduler(store, 1);
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            s.Register("t", async (_, _, ct) =>
            {
                // Not disposed: the handler may unwind inside the cancellation, and disposing would unregister it unrun.
                ct.Register(() => throw new InvalidOperationException("cancel callback bug 9e4b"));
                var wait = new TaskCompletionSource().Task.WaitAsync(ct);
                started.TrySetResult();
                await wait;
                return "x";
            });
            var id = await s.EnqueueAsync("t", "a");
            await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
            Assert.True(s.Cancel(id));
            await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
            Assert.Equal(JobState.Cancelled, store.Get(id).State);
            // The callbacks run on the thread pool after Cancel returned, so the report may come after the job ended.
            Assert.True(SpinWait.SpinUntil(() => listener.Lines.Any(l => l.Contains("cancel callback bug 9e4b", StringComparison.Ordinal)), Limit));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task Cancel_racing_the_end_of_its_job_leaves_no_unobserved_exception_and_no_report()
    {
        // Cancel takes the job's token under the lock and cancels it outside; the job may finish and dispose the token in
        // between. The window is a few instructions and cannot be forced from outside, so many jobs end while three
        // threads keep cancelling them, and every unobserved task exception is collected. Before the fix every run
        // found dozens of them (19 to 94 in 29 runs, idle and under 6-way parallel load).
        var unobserved = new ConcurrentQueue<Exception>();
        void OnUnobserved(object? sender, UnobservedTaskExceptionEventArgs e) => unobserved.Enqueue(e.Exception);
        using var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        TaskScheduler.UnobservedTaskException += OnUnobserved;
        try
        {
            await EndJobsWhileCancellingThemAsync(jobs: 3000, cancellers: 3, budget: TimeSpan.FromSeconds(2));
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobserved;
            Trace.Listeners.Remove(listener);
        }

        var disposed = unobserved.SelectMany(e => e is AggregateException a ? a.Flatten().InnerExceptions : [e]).OfType<ObjectDisposedException>().Count();
        Assert.Equal(0, disposed);
        Assert.Empty(listener.Lines);   // the race is benign: nothing to report
    }

    // Runs batches of jobs until `jobs` have ended or the budget is spent, but never fewer than MinJobs: a loaded machine
    // gets through fewer jobs, but then each one is cancelled many more times while it ends, and the race is still
    // exercised a meaningful number of times. Small batches keep the run near the budget there.
    private static async Task EndJobsWhileCancellingThemAsync(int jobs, int cancellers, TimeSpan budget)
    {
        const int Batch = 10, MinJobs = 100;
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        long current = 0, ended = 0;
        s.Register("t", async (job, _, ct) =>
        {
            Volatile.Write(ref current, job.Id);
            await Task.Delay(Timeout.Infinite, ct);   // ends when a canceller reaches it; the others keep cancelling
            return "x";
        });
        s.StateChanged += (_, state, _) => { if (state == JobState.Cancelled) Interlocked.Increment(ref ended); };
        using var stop = new CancellationTokenSource();
        var threads = Enumerable.Range(0, cancellers).Select(_ => Task.Factory.StartNew(
            () =>
            {
                var idle = new SpinWait();
                while (!stop.IsCancellationRequested)
                {
                    // Keep cancelling the running job until it is gone; between jobs, yield so the next one can start.
                    if (s.Cancel(Volatile.Read(ref current))) idle.Reset();
                    else idle.SpinOnce(sleep1Threshold: -1);
                }
            },
            TestContext.Current.CancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        try
        {
            var clock = Stopwatch.StartNew();
            for (var queued = 0; queued < jobs && (queued < MinJobs || clock.Elapsed < budget); queued += Batch)
            {
                var ids = await s.EnqueueManyAsync("t", [.. Enumerable.Range(queued, Batch).Select(i => $"{i}")]);
                await WhenIdleWhileJobsEndAsync(s, () => Interlocked.Read(ref ended), () => Volatile.Read(ref current));
                Assert.All(ids, id => Assert.Equal(JobState.Cancelled, store.Get(id).State));
            }
        }
        finally
        {
            await stop.CancelAsync();
            await Task.WhenAll(threads).WaitAsync(Limit, TestContext.Current.CancellationToken);
        }
    }

    // Fails only when no job ended for a whole Limit, counted from the last job end (a sliding window), so a job that is
    // never cancelled still fails the test, naming the job, after 10 to 10.1 s of silence. The three spinning cancellers
    // starve the jobs' thread-pool hops on a loaded machine (a batch of 100 took 12.5 s on one core with 30 busy loops,
    // every job still ending within 0.5 s; ts-ahp.32), so the wait does not budget throughput.
    private static async Task WhenIdleWhileJobsEndAsync(JobScheduler s, Func<long> ended, Func<long> current)
    {
        var poll = TimeSpan.FromMilliseconds(100);
        var idle = s.WhenIdleAsync();
        var seen = ended();
        var sinceLastEnd = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                await idle.WaitAsync(poll, TestContext.Current.CancellationToken);
                return;
            }
            catch (TimeoutException)
            {
                var now = ended();
                if (now != seen)
                {
                    seen = now;
                    sinceLastEnd.Restart();
                }
                else if (sinceLastEnd.Elapsed >= Limit)
                {
                    throw new TimeoutException($"no job ended for {Limit}: {now} ended, job {current()} still running");
                }
            }
        }
    }

    [Fact]
    public async Task A_cancelled_job_that_throws_PauseQueueException_ends_cancelled_and_is_not_requeued()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runs = 0;
        s.Register("t", async (_, _, _) =>
        {
            Interlocked.Increment(ref runs);
            started.TrySetResult();
            await release.Task;
            throw new PauseQueueException("disk_full");
        });
        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.Cancel(id));
        release.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(id).State);
        Assert.True(s.IsPaused("t"));   // the disk is still full: the type pauses all the same
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Cancel_while_the_pause_events_run_ends_the_job_cancelled_and_not_requeued()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        var runs = 0;
        long id = 0;
        var cancelResult = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", (job, _, _) =>
        {
            Interlocked.Increment(ref runs);
            Volatile.Write(ref id, job.Id);
            throw new PauseQueueException("disk_full");
        });
        // Raised after the handler threw and before the job is requeued: the window the cancel must not fall into.
        s.PauseChanged += (_, reason) => { if (reason is not null) cancelResult.TrySetResult(s.Cancel(Volatile.Read(ref id))); };
        var job = await s.EnqueueAsync("t", "a");
        Assert.True(await cancelResult.Task.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Get(job).State);
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);
    }

    [Fact]
    public async Task Handlers_see_the_attempt_number_of_the_current_run()
    {
        var store = new MemoryJobStore();
        var interrupted = await store.AddAsync("t", "interrupted", 0, null);
        await store.SetStateAsync(interrupted, JobState.Running);   // attempt 1 died with the process
        await using var s = new JobScheduler(store, 1);
        var seen = new ConcurrentQueue<(string Payload, int Attempts)>();
        s.Register("t", (job, _, _) =>
        {
            seen.Enqueue((job.Payload, job.Attempts));
            return job is { Payload: "fresh", Attempts: 1 } ? throw new PauseQueueException("disk_full") : Task.FromResult<string?>("ok");
        });
        await s.ResumeAsync();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        var fresh = await s.EnqueueAsync("t", "fresh");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { ("interrupted", 2), ("fresh", 1), ("fresh", 2) }, seen.ToArray());
        Assert.Equal(2, store.Get(fresh).Attempts);
    }

    [Fact]
    public async Task A_job_that_finishes_while_resume_holds_an_older_snapshot_does_not_run_twice()
    {
        var store = new HookedJobStore(new MemoryJobStore());
        await using var s = new JobScheduler(store, 1);
        var runs = new ConcurrentQueue<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (job, _, _) => { runs.Enqueue(job.Payload); started.TrySetResult(); await finish.Task; return "ok"; });
        var snapshotTaken = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSnapshot = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.AfterLoadUnfinished = async () => { snapshotTaken.TrySetResult(); await releaseSnapshot.Task; };

        var id = await s.EnqueueAsync("t", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        var resume = s.ResumeAsync();
        await snapshotTaken.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);   // the snapshot lists the job as Running
        finish.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);   // finished and forgotten by the scheduler
        releaseSnapshot.SetResult();
        await resume.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "a" }, runs.ToArray());
        Assert.Equal(JobState.Done, store.Inner.Get(id).State);
    }

    [Fact]
    public async Task Enqueue_and_resume_after_dispose_throw_and_touch_no_store()
    {
        var store = new MemoryJobStore();
        var s = new JobScheduler(store, 1);
        await s.DisposeAsync();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.EnqueueAsync("t", "a"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.EnqueueManyAsync("t", ["a", "b"]));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => s.ResumeAsync());
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task Hold_keeps_jobs_queued_until_released()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        s.Register("import", (_, _, _) => Task.FromResult<string?>("ok"));
        var hold = await s.HoldAsync("import", TestContext.Current.CancellationToken);
        var id = await s.EnqueueAsync("import", "a");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);   // a held job is not runnable
        Assert.Equal(JobState.Queued, store.Get(id).State);

        await hold.DisposeAsync();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task Hold_waits_for_the_running_job_of_its_type_and_not_for_other_types()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("import", async (job, _, _) =>
        {
            if (job.Payload == "running") { started.SetResult(); await finish.Task; }
            return "ok";
        });
        s.Register("other", (_, _, _) => Task.FromResult<string?>("ok"));
        var running = await s.EnqueueAsync("import", "running");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);

        var hold = s.HoldAsync("import", TestContext.Current.CancellationToken);
        var queued = await s.EnqueueAsync("import", "queued");
        var other = await s.EnqueueAsync("other", "x");
        Assert.False(hold.IsCompleted);   // the running import still runs
        finish.SetResult();
        var lease = await hold.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(running).State);   // the hold is granted once it has finished

        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Get(queued).State);
        Assert.Equal(JobState.Done, store.Get(other).State);
        await lease.DisposeAsync();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(queued).State);
    }

    [Fact]
    public async Task Holds_nest_and_a_hold_released_twice_counts_once()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        s.Register("import", (_, _, _) => Task.FromResult<string?>("ok"));
        var first = await s.HoldAsync("import", TestContext.Current.CancellationToken);
        var second = await s.HoldAsync("import", TestContext.Current.CancellationToken);
        var id = await s.EnqueueAsync("import", "a");

        await first.DisposeAsync();
        await first.DisposeAsync();   // a second dispose must not release the other hold
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Get(id).State);

        await second.DisposeAsync();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task Pause_and_hold_are_independent()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 1);
        s.Register("import", (_, _, _) => Task.FromResult<string?>("ok"));
        s.Pause("import", "disk_full");
        var hold = await s.HoldAsync("import", TestContext.Current.CancellationToken);
        var id = await s.EnqueueAsync("import", "a");

        await hold.DisposeAsync();   // still paused
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Get(id).State);
        Assert.True(s.IsPaused("import"));

        hold = await s.HoldAsync("import", TestContext.Current.CancellationToken);
        s.Resume("import");   // still held
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Get(id).State);

        await hold.DisposeAsync();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(id).State);
    }

    [Fact]
    public async Task A_cancelled_hold_wait_releases_the_hold()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("import", async (job, _, _) =>
        {
            if (job.Payload == "running") { started.SetResult(); await finish.Task; }
            return "ok";
        });
        await s.EnqueueAsync("import", "running");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        using var cts = new CancellationTokenSource();
        var hold = s.HoldAsync("import", cts.Token);
        var queued = await s.EnqueueAsync("import", "queued");

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hold.WaitAsync(Limit, TestContext.Current.CancellationToken));
        finish.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(queued).State);   // no hold is left behind
    }

    [Fact]
    public async Task Running_write_failure_pauses_and_requeues()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Running, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var order = new ConcurrentQueue<string>();
        s.Register("t", (job, _, _) => { order.Enqueue(job.Payload); return Task.FromResult<string?>("ok"); });
        s.Pause("t", "manual");   // both jobs are queued before the first one starts
        var a = await s.EnqueueAsync("t", "a");
        var b = await s.EnqueueAsync("t", "b");
        s.Resume("t");

        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        Assert.Empty(order);   // not run
        Assert.DoesNotContain(events.States, e => e.State is JobState.Failed or JobState.Running);   // not reported Failed
        Assert.Equal(JobState.Queued, store.Inner.Get(a).State);
        Assert.Equal(0, store.Inner.Get(a).Attempts);
        Assert.Equal(JobState.Queued, store.Inner.Get(b).State);
        events.AssertStoreHoldsWhatWasReported(store.Inner, a, b);

        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "a", "b" }, order.ToArray());   // the failed job went back to the front of its queue
        Assert.Equal(JobState.Done, store.Inner.Get(a).State);
        Assert.Equal(1, store.Inner.Get(a).Attempts);
        Assert.Equal(JobState.Done, store.Inner.Get(b).State);
        events.AssertStoreHoldsWhatWasReported(store.Inner, a, b);
    }

    [Fact]
    public async Task Final_write_failure_keeps_outcome_and_pauses()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Done, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var runs = 0;
        s.Register("t", (_, _, _) => Task.FromResult<string?>($"outcome-{Interlocked.Increment(ref runs)}"));
        var id = await s.EnqueueAsync("t", "a");

        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        Assert.Equal(1, runs);
        Assert.Equal(JobState.Running, store.Inner.Get(id).State);
        Assert.DoesNotContain(events.States, e => e.State is JobState.Done or JobState.Failed);   // Done only once saved
        Assert.False(s.Cancel(id));   // it has finished: nothing left to cancel
        events.AssertStoreHoldsWhatWasReported(store.Inner, id);

        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);   // the final write is retried, not the handler
        Assert.Equal(JobState.Done, store.Inner.Get(id).State);
        Assert.Equal("outcome-1", store.Inner.Get(id).Outcome);
        Assert.Equal(new[] { (id, JobState.Done, (string?)"outcome-1") }, events.States.Where(e => e.State == JobState.Done).ToArray());
        events.AssertStoreHoldsWhatWasReported(store.Inner, id);
    }

    [Fact]
    public async Task Pause_path_write_failure_still_pauses()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Queued, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var runs = 0;
        s.Register("t", (_, _, _) => Interlocked.Increment(ref runs) == 1
            ? throw new PauseQueueException("disk_full")
            : Task.FromResult<string?>("ok"));
        var id = await s.EnqueueAsync("t", "a");

        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        Assert.Equal(new[] { ("t", (string?)JobScheduler.StoreErrorReason) }, events.Pauses.ToArray());
        Assert.DoesNotContain(events.States, e => e.State == JobState.Failed);
        Assert.Equal(JobState.Running, store.Inner.Get(id).State);   // unsaved; an interrupted job resumes next start

        s.Resume("t");   // the job stayed queued in memory
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(2, runs);
        Assert.Equal(JobState.Done, store.Inner.Get(id).State);
    }

    [Fact]
    public async Task Resume_after_recovery_runs_each_job_once()
    {
        var store = new FlakyJobStore(new MemoryJobStore());
        store.Break(JobState.Done);
        await using var s = new JobScheduler(store, 3);
        var events = new SchedulerEvents(s);
        var runs = new ConcurrentDictionary<string, int>();
        s.Register("t", (job, _, _) => { runs.AddOrUpdate(job.Payload, 1, (_, n) => n + 1); return Task.FromResult<string?>($"out-{job.Payload}"); });
        var ids = await s.EnqueueManyAsync("t", [.. Enumerable.Range(0, 20).Select(i => $"{i}")]);

        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        events.AssertStoreHoldsWhatWasReported(store.Inner, [.. ids]);

        s.Resume("t");   // still broken: the retried final writes fail and pause the type again
        await events.WaitForStoreErrorPauseAsync(2);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        events.AssertStoreHoldsWhatWasReported(store.Inner, [.. ids]);

        store.Recover();
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsPaused("t"));
        Assert.Equal(20, runs.Count);
        Assert.All(runs.Values, n => Assert.Equal(1, n));
        Assert.All(ids, id => Assert.Equal(JobState.Done, store.Inner.Get(id).State));
        Assert.Equal(ids.Order(), events.States.Where(e => e.State == JobState.Done).Select(e => e.Id).Order());
        Assert.All(ids, id => Assert.Equal($"out-{store.Inner.Get(id).Payload}", store.Inner.Get(id).Outcome));
        events.AssertStoreHoldsWhatWasReported(store.Inner, [.. ids]);
    }

    [Fact]
    public async Task Store_error_raises_pause_changed()
    {
        using var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        try
        {
            var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Running, nth: 1);
            await using var s = new JobScheduler(store, 1);
            var events = new SchedulerEvents(s);
            s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
            await s.EnqueueAsync("t", "a");
            await events.WaitForStoreErrorPauseAsync(1);
            await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
            s.Resume("t");
            await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

            Assert.Equal("store_error", JobScheduler.StoreErrorReason);
            Assert.Equal(new[] { ("t", (string?)"store_error"), ("t", (string?)null) }, events.Pauses.ToArray());
            Assert.Contains(listener.Lines, l => l.Contains(FlakyJobStore.FailureMessage, StringComparison.Ordinal));
        }
        finally
        {
            Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task Cancel_during_a_failed_running_write_ends_the_job_cancelled_and_still_pauses()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Running, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var runs = 0;
        s.Register("t", (_, _, _) => { Interlocked.Increment(ref runs); return Task.FromResult<string?>("ok"); });
        var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeFailing = (id, _) => cancelled.TrySetResult(s.Cancel(id));   // the user cancels while the write fails
        var job = await s.EnqueueAsync("t", "a");

        Assert.True(await cancelled.Task.WaitAsync(Limit, TestContext.Current.CancellationToken));
        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Inner.Get(job).State);
        Assert.True(s.IsPaused("t"));
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(0, runs);
        events.AssertStoreHoldsWhatWasReported(store.Inner, job);
    }

    [Fact]
    public async Task Cancelled_write_failure_of_a_queued_job_pauses_and_is_retried_on_resume()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Cancelled, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var runs = 0;
        s.Register("t", (_, _, _) => { Interlocked.Increment(ref runs); return Task.FromResult<string?>("ok"); });
        s.Pause("t", "manual");
        var job = await s.EnqueueAsync("t", "a");
        Assert.True(s.Cancel(job));

        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Queued, store.Inner.Get(job).State);
        Assert.DoesNotContain(events.States, e => e.Id == job);   // neither Cancelled (unsaved) nor Failed
        Assert.False(s.Cancel(job));

        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Cancelled, store.Inner.Get(job).State);
        Assert.Equal(0, runs);
        Assert.Equal(new[] { (job, JobState.Cancelled, (string?)null) }, events.States.ToArray());
    }

    [Fact]
    public async Task A_resume_from_a_pause_subscriber_during_a_failed_replay_starts_a_fresh_replay()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Done, nth: 1).FailOn(JobState.Done, nth: 2);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        s.Register("t", (job, _, _) => Task.FromResult<string?>($"out-{job.Payload}"));
        var a = await s.EnqueueAsync("t", "a");
        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

        // The replay's save fails too; a subscriber resumes synchronously while that pause is being reported.
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var once = 0;
        s.PauseChanged += (type, reason) =>
        {
            if (reason != JobScheduler.StoreErrorReason || Interlocked.Exchange(ref once, 1) == 1) return;
            s.Resume(type);
            resumed.SetResult();
        };
        s.Resume("t");
        await events.WaitForStoreErrorPauseAsync(2);
        await resumed.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        var b = await s.EnqueueAsync("t", "b");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(JobState.Done, store.Inner.Get(b).State);
        Assert.Equal(JobState.Done, store.Inner.Get(a).State);   // the pending write was saved by the fresh replay, not orphaned
        Assert.Equal("out-a", store.Inner.Get(a).Outcome);
        Assert.False(s.IsPaused("t"));
        Assert.Single(events.States, e => e.Id == a && e.State == JobState.Done);
        events.AssertStoreHoldsWhatWasReported(store.Inner, a, b);
    }

    [Fact]
    public async Task A_job_whose_pending_write_a_replay_has_taken_stays_known_and_never_runs_twice()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Done, nth: 1).FailOn(JobState.Done, nth: 2);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        var runs = 0;
        var otherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var replayInStore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", (_, _, _) => { Interlocked.Increment(ref runs); return Task.FromResult<string?>("ok"); });
        s.Register("u", (_, _, _) => { otherStarted.TrySetResult(); return Task.FromResult<string?>("ok"); });
        s.Pause("u", "manual");
        await s.EnqueueAsync("u", "other");   // starts in the slot the "t" job frees: proof that RunAsync left its final lock
        var once = 0;
        s.PauseChanged += (type, reason) =>
        {
            // The first failed final write: resume at once and hold RunAsync until the replay has taken the pending write.
            if (type != "t" || reason != JobScheduler.StoreErrorReason || Interlocked.Exchange(ref once, 1) == 1) return;
            s.Resume("u");
            s.Resume("t");
            Assert.True(replayInStore.Task.Wait(Limit));
        };
        long a = 0;
        var failures = 0;
        store.BeforeFailing = (id, state) =>
        {
            // The second refused Done write of the job is the replay's.
            if (id != Volatile.Read(ref a) || state != JobState.Done || Interlocked.Increment(ref failures) != 2) return;
            replayInStore.SetResult();
            Assert.True(otherStarted.Task.Wait(Limit));   // the replay's save fails only after RunAsync finished with the job
        };
        s.Pause("t", "manual");
        Volatile.Write(ref a, await s.EnqueueAsync("t", "a"));
        s.Resume("t");

        await events.WaitForStoreErrorPauseAsync(2);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsPaused("t"));
        Assert.Equal(JobState.Running, store.Inner.Get(a).State);

        await s.ResumeAsync();   // the store holds the job Running; it must not be queued again while its write is pending
        store.Recover();
        s.Resume("t");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(1, runs);
        Assert.Equal(JobState.Done, store.Inner.Get(a).State);
        Assert.Single(events.States, e => e.Id == a && e.State == JobState.Done);
    }

    [Fact]
    public async Task A_store_refusal_during_dispose_does_not_pause_and_leaves_the_row_for_the_next_start()
    {
        var inner = new MemoryJobStore();
        var store = new FlakyJobStore(inner).FailOn(JobState.Done, nth: 1);
        var s = new JobScheduler(store, 2);
        var events = new SchedulerEvents(s);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        s.Register("u", async (_, _, _) => { started.SetResult(); await finish.Task; return "ok"; });   // ignores the shutdown token
        var pending = await s.EnqueueAsync("t", "pending");   // its final write fails before dispose: kept pending
        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        store.Break(JobState.Done);
        var late = await s.EnqueueAsync("u", "late");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);

        var disposing = s.DisposeAsync();   // marks the scheduler disposed before it first awaits
        finish.SetResult();                 // the handler completes; its final write is refused while shutting down
        await disposing.AsTask().WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { ("t", (string?)JobScheduler.StoreErrorReason) }, events.Pauses.ToArray());   // no pause for "u"
        Assert.False(s.IsPaused("u"));
        Assert.DoesNotContain(events.States, e => e.State is JobState.Done or JobState.Failed);
        Assert.Equal(JobState.Running, inner.Get(pending).State);   // the pending write was dropped, not saved
        Assert.Equal(JobState.Running, inner.Get(late).State);
        s.Resume("t");   // nothing to replay once disposed
        Assert.Equal(JobState.Running, inner.Get(pending).State);

        await using var next = new JobScheduler(inner, 2);   // the next start resumes both from the rows the store holds
        var ran = new ConcurrentQueue<string>();
        next.Register("t", (job, _, _) => { ran.Enqueue(job.Payload); return Task.FromResult<string?>("ok"); });
        next.Register("u", (job, _, _) => { ran.Enqueue(job.Payload); return Task.FromResult<string?>("ok"); });
        await next.ResumeAsync();
        await next.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(new[] { "late", "pending" }, ran.Order().ToArray());
        Assert.Equal(JobState.Done, inner.Get(pending).State);
        Assert.Equal(JobState.Done, inner.Get(late).State);
    }

    [Fact]
    public async Task A_second_resume_during_a_replay_starts_no_second_replay()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Done, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        var a = await s.EnqueueAsync("t", "a");
        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

        var doneWrites = 0;
        var inStore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeWriting = (id, state) =>
        {
            if (id != a || state != JobState.Done) return;
            Interlocked.Increment(ref doneWrites);
            inStore.TrySetResult();
            Assert.True(release.Task.Wait(Limit));   // the replay waits in the store
        };
        s.Resume("t");
        await inStore.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        s.Pause("t", "manual");
        s.Resume("t");   // paused again and resumed while the replay is still saving
        s.Resume("t");   // not paused: nothing to do
        release.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);

        Assert.Equal(1, doneWrites);   // the replay's single save; no second replay saved it again
        Assert.Equal(JobState.Done, store.Inner.Get(a).State);
        Assert.Single(events.States, e => e.Id == a && e.State == JobState.Done);
        Assert.False(s.IsPaused("t"));
    }

    [Fact]
    public async Task IsActive_follows_running_and_runnable_jobs_of_a_type()
    {
        var store = new MemoryJobStore();
        await using var s = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("import", async (_, _, _) =>
        {
            started.TrySetResult();
            await finish.Task;
            return "ok";
        });
        Assert.False(s.IsActive("import"));

        await s.EnqueueAsync("import", "a");
        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsActive("import"));
        Assert.False(s.IsActive("other"));

        finish.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsActive("import"));

        s.Pause("import", "disk_full");
        var queued = await s.EnqueueAsync("import", "b");
        Assert.False(s.IsActive("import"));   // queued, but nothing will run until it is resumed
        s.Resume("import");
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(JobState.Done, store.Get(queued).State);
    }

    [Fact]
    public async Task IsActive_is_false_for_a_held_type_and_true_for_a_running_job_while_the_type_is_paused()
    {
        await using var s = new JobScheduler(new MemoryJobStore(), 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        s.Register("t", async (_, _, _) =>
        {
            started.TrySetResult();
            await finish.Task;
            return "ok";
        });

        await using (await s.HoldAsync("t", TestContext.Current.CancellationToken))
        {
            await s.EnqueueAsync("t", "a");
            Assert.False(s.IsActive("t"));   // queued under a hold: nothing runs until it is released
        }

        await started.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        s.Pause("t", "manual");              // a running job keeps going: the type is still doing work
        Assert.True(s.IsActive("t"));
        finish.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsActive("t"));
    }

    [Fact]
    public async Task IsActive_counts_a_type_that_is_replaying_pending_final_writes()
    {
        var store = new FlakyJobStore(new MemoryJobStore()).FailOn(JobState.Done, nth: 1);
        await using var s = new JobScheduler(store, 1);
        var events = new SchedulerEvents(s);
        s.Register("t", (_, _, _) => Task.FromResult<string?>("ok"));
        var a = await s.EnqueueAsync("t", "a");
        await events.WaitForStoreErrorPauseAsync(1);
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsActive("t"));   // paused (store_error), nothing queued or running

        var inStore = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        store.BeforeWriting = (id, state) =>
        {
            if (id != a || state != JobState.Done) return;
            inStore.TrySetResult();
            Assert.True(release.Task.Wait(Limit));
        };
        s.Resume("t");
        await inStore.Task.WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.True(s.IsActive("t"));    // the replay is work in flight, as WhenIdleAsync counts it
        release.SetResult();
        await s.WhenIdleAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.False(s.IsActive("t"));
        Assert.Equal(JobState.Done, store.Inner.Get(a).State);
    }

    /// <summary>Records the scheduler's events and lets a test wait for the n-th store-error pause.</summary>
    private sealed class SchedulerEvents
    {
        private readonly SemaphoreSlim _storeErrorPauses = new(0);

        public SchedulerEvents(JobScheduler s)
        {
            s.StateChanged += (id, state, detail) => States.Enqueue((id, state, detail));
            s.PauseChanged += (type, reason) =>
            {
                Pauses.Enqueue((type, reason));
                if (reason == JobScheduler.StoreErrorReason) _storeErrorPauses.Release();
            };
        }

        public ConcurrentQueue<(long Id, JobState State, string? Detail)> States { get; } = new();

        public ConcurrentQueue<(string Type, string? Reason)> Pauses { get; } = new();

        private int _awaited;

        public async Task WaitForStoreErrorPauseAsync(int n)
        {
            while (_awaited < n)
            {
                Assert.True(await _storeErrorPauses.WaitAsync(Limit, TestContext.Current.CancellationToken), $"store-error pause {_awaited + 1} was not raised");
                _awaited++;
            }
        }

        /// <summary>Each job's last reported state is the one the store holds (a job never reported is Queued there).</summary>
        public void AssertStoreHoldsWhatWasReported(MemoryJobStore store, params long[] ids)
        {
            var last = States.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.Last().State);
            Assert.All(ids, id => Assert.Equal(last.GetValueOrDefault(id, JobState.Queued), store.Get(id).State));
        }
    }

    [Fact]
    public async Task A_job_queued_again_while_it_still_ends_runs_again()
    {
        var store = new MemoryJobStore();
        await using var jobs = new JobScheduler(store, 1);
        var runs = 0;
        jobs.Register("t", (_, _, _) => ++runs == 1 ? throw new InvalidOperationException("aside") : Task.FromResult<string?>("ok"));
        Task<bool>? again = null;
        jobs.StateChanged += (id, state, _) =>
        {
            // Raised while the scheduler still holds the job.
            if (state == JobState.Failed)
                again = jobs.RequeueAsync(() => Task.FromResult<JobRecord?>(new JobRecord(id, "t", "", JobState.Queued, null, 0, 1, null, null)));
        };

        await jobs.EnqueueAsync("t", "");
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(await again!.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, runs);
    }

}

public sealed class MemoryJobStore : IJobStore
{
    private readonly ConcurrentDictionary<long, JobRecord> _jobs = new();
    private long _next;
    public JobRecord Get(long id) => _jobs[id];
    public int Count => _jobs.Count;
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
        foreach (var j in _jobs.Values.Where(j => j.BatchId == batchId && j.State is JobState.Done or JobState.Failed or JobState.Cancelled)) _jobs.TryRemove(j.Id, out _);
        return Task.CompletedTask;
    }
}

/// <summary>Delegates to a <see cref="MemoryJobStore"/>; tests set the hooks to inject failures or pauses.</summary>
public sealed class HookedJobStore(MemoryJobStore inner) : IJobStore
{
    private int _chunks;

    public MemoryJobStore Inner => inner;

    /// <summary><see cref="AddManyAsync"/> commits 1,000 jobs per chunk, like JobStore; the chunk with this 1-based number (counted across calls) throws.</summary>
    public int? FailOnChunk { get; init; }

    /// <summary>Awaited after <see cref="LoadUnfinishedAsync"/> took its snapshot and before it returns it.</summary>
    public Func<Task>? AfterLoadUnfinished { get; set; }

    public Task<long> AddAsync(string type, string payload, int priority, long? batchId) => inner.AddAsync(type, payload, priority, batchId);

    public async Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId)
    {
        var ids = new List<long>(payloads.Count);
        foreach (var chunk in payloads.Chunk(1000))
        {
            if (Interlocked.Increment(ref _chunks) == FailOnChunk) throw new IOException("disk full");
            ids.AddRange(await inner.AddManyAsync(type, chunk, priority, batchId));
        }

        return ids;
    }

    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null) => inner.SetStateAsync(id, state, outcome, error);

    public async Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync()
    {
        var jobs = await inner.LoadUnfinishedAsync();
        if (AfterLoadUnfinished is not null) await AfterLoadUnfinished();
        return jobs;
    }

    public Task DeleteBatchAsync(long batchId) => inner.DeleteBatchAsync(batchId);
}

public sealed class CapturingTraceListener : TraceListener
{
    public ConcurrentQueue<string> Lines { get; } = new();

    public override void Write(string? message) => Lines.Enqueue(message ?? "");

    public override void WriteLine(string? message) => Lines.Enqueue(message ?? "");
}

/// <summary>Delegates to a <see cref="MemoryJobStore"/>; chosen <see cref="SetStateAsync"/> calls throw, like a full disk (SQLITE_FULL).</summary>
public sealed class FlakyJobStore(MemoryJobStore inner) : IJobStore
{
    public const string FailureMessage = "database or disk is full (flaky store 7b)";

    private readonly object _gate = new();
    private readonly Dictionary<JobState, int> _calls = [];
    private readonly HashSet<(JobState State, int Nth)> _failOn = [];
    private readonly HashSet<JobState> _broken = [];

    public MemoryJobStore Inner => inner;

    /// <summary>Called on the failing call's thread before it throws.</summary>
    public Action<long, JobState>? BeforeFailing { get; set; }

    /// <summary>Called on the calling thread at the start of every <see cref="SetStateAsync"/> call, failing or not.</summary>
    public Action<long, JobState>? BeforeWriting { get; set; }

    /// <summary>The <paramref name="nth"/> (1-based, counted per state) <see cref="SetStateAsync"/> call to <paramref name="state"/> throws.</summary>
    public FlakyJobStore FailOn(JobState state, int nth)
    {
        lock (_gate) _failOn.Add((state, nth));
        return this;
    }

    /// <summary>Every write of <paramref name="state"/> throws until <see cref="Recover"/>.</summary>
    public void Break(JobState state)
    {
        lock (_gate) _broken.Add(state);
    }

    public void Recover()
    {
        lock (_gate) { _broken.Clear(); _failOn.Clear(); }
    }

    public Task<long> AddAsync(string type, string payload, int priority, long? batchId) => inner.AddAsync(type, payload, priority, batchId);

    public Task<IReadOnlyList<long>> AddManyAsync(string type, IReadOnlyList<string> payloads, int priority, long? batchId) => inner.AddManyAsync(type, payloads, priority, batchId);

    public Task SetStateAsync(long id, JobState state, string? outcome = null, string? error = null)
    {
        BeforeWriting?.Invoke(id, state);
        bool fail;
        lock (_gate)
        {
            var n = _calls[state] = _calls.GetValueOrDefault(state) + 1;
            fail = _broken.Contains(state) || _failOn.Contains((state, n));
        }

        if (!fail) return inner.SetStateAsync(id, state, outcome, error);
        BeforeFailing?.Invoke(id, state);
        return Task.FromException(new IOException(FailureMessage));
    }

    public Task<IReadOnlyList<JobRecord>> LoadUnfinishedAsync() => inner.LoadUnfinishedAsync();

    public Task DeleteBatchAsync(long batchId) => inner.DeleteBatchAsync(batchId);
}
