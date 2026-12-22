using System.Collections.Concurrent;
using Curio.App.Services;

namespace Curio.App.Tests;

public class MaintenanceRunnerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MaintenanceStep Step(string name, Action? run = null, bool writes = false) =>
        new(name, (_, _) => { run?.Invoke(); return Task.CompletedTask; }, writes);

    /// <summary>A delay that records what it was asked for and completes at once (after a yield, so a polling loop lets others run).</summary>
    private sealed class InstantDelay
    {
        private readonly ConcurrentQueue<TimeSpan> _asked = new();

        public IReadOnlyList<TimeSpan> Asked => [.. _asked];

        public async Task Delay(TimeSpan span, CancellationToken ct)
        {
            _asked.Enqueue(span);
            ct.ThrowIfCancellationRequested();
            await Task.Yield();
        }
    }

    [Fact]
    public async Task Waits_start_delay_then_runs_steps_in_order()
    {
        var order = new ConcurrentQueue<string>();
        var startDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new ConcurrentQueue<TimeSpan>();
        Task Delay(TimeSpan span, CancellationToken ct)
        {
            asked.Enqueue(span);
            return span == MaintenanceRunner.StartDelay ? startDelay.Task.WaitAsync(ct) : Task.CompletedTask;
        }

        await using var runner = new MaintenanceRunner([Step("a", () => order.Enqueue("a")), Step("b", () => order.Enqueue("b")), Step("c", () => order.Enqueue("c"))],
            () => false, Delay);
        var busy = new ConcurrentQueue<bool>();
        runner.BusyChanged += () => busy.Enqueue(runner.IsBusy);

        runner.Start();
        await Task.Delay(100, Ct);   // the steps must not run meanwhile; this only gives a wrong implementation the time to show it

        Assert.Equal([MaintenanceRunner.StartDelay], asked);
        Assert.Empty(order);
        Assert.False(runner.IsBusy);

        startDelay.SetResult();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["a", "b", "c"], order);
        Assert.False(runner.IsBusy);
        Assert.Equal([true, false], busy);
        Assert.Equal(TimeSpan.FromSeconds(5), MaintenanceRunner.StartDelay);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Says_when_the_start_up_check_ended_also_when_it_failed(bool fails)
    {
        var order = new ConcurrentQueue<string>();
        var delay = new InstantDelay();
        await using var runner = new MaintenanceRunner(
        [
            Step("a", () => order.Enqueue("a")),
            Step(MaintenanceRunner.CheckStepName, () =>
            {
                order.Enqueue("check");
                if (fails) throw new IOException("boom");
            }),
            Step("b", () => order.Enqueue("b")),
        ], () => false, delay.Delay);
        runner.StartupChecksFinished += () => order.Enqueue("finished");

        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["a", "check", "finished", "b"], order);
    }

    [Fact]
    public async Task Yields_while_busy()
    {
        var mustYield = true;
        var polls = 0;
        var ran = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Delay(TimeSpan span, CancellationToken ct)
        {
            await Task.Yield();
            if (span != MaintenanceRunner.PollInterval) return;
            if (Interlocked.Increment(ref polls) == 3) Volatile.Write(ref mustYield, false);   // the import ends after three polls
        }

        await using var runner = new MaintenanceRunner([Step("first", () => ran.TrySetResult(Volatile.Read(ref polls)))], () => Volatile.Read(ref mustYield), Delay);

        runner.Start();

        Assert.Equal(3, await ran.Task.WaitAsync(Timeout, Ct));   // the step waited, polling every 250 ms, until the import was over
        Assert.Equal(TimeSpan.FromMilliseconds(250), MaintenanceRunner.PollInterval);
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task Yields_while_a_search_streams()
    {
        var instant = new InstantDelay();
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var runner = new MaintenanceRunner([Step("only", () => ran.TrySetResult())], () => false, instant.Delay);
        runner.SearchStarted();

        runner.Start();
        while (instant.Asked.Count(s => s == MaintenanceRunner.PollInterval) < 5) await Task.Delay(10, Ct);   // it keeps waiting

        Assert.False(ran.Task.IsCompleted);
        runner.SearchEnded();
        await ran.Task.WaitAsync(Timeout, Ct);
    }

    [Fact]
    public async Task A_step_can_wait_between_its_slices_on_the_same_terms()
    {
        var mustYield = false;
        var inSlices = new ConcurrentQueue<string>();
        var instant = new InstantDelay();
        var second = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new[]
        {
            new MaintenanceStep("sliced", async (between, ct) =>
            {
                inSlices.Enqueue("slice 1");
                Volatile.Write(ref mustYield, true);   // an import starts after the first slice
                _ = Task.Run(async () => { await Task.Delay(50, Ct); Volatile.Write(ref mustYield, false); second.TrySetResult(); }, Ct);
                await between(ct);
                inSlices.Enqueue("slice 2");
            }, Writes: true),
        };
        await using var runner = new MaintenanceRunner(steps, () => Volatile.Read(ref mustYield), instant.Delay);

        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["slice 1", "slice 2"], inSlices);
        Assert.True(second.Task.IsCompleted);   // slice 2 started only after the import was over
    }

    [Fact]
    public async Task Integrity_failure_skips_writing_steps()
    {
        var ran = new ConcurrentQueue<string>();
        var steps = new[]
        {
            Step("backup", () => ran.Enqueue("backup")),
            new MaintenanceStep("quick_check", (_, _) => { ran.Enqueue("quick_check"); throw new MaintenanceWritesBlockedException(); }, Writes: false),
            Step("purge", () => ran.Enqueue("purge"), writes: true),
            Step("evict", () => ran.Enqueue("evict")),
            Step("recompute", () => ran.Enqueue("recompute"), writes: true),
        };
        await using var runner = new MaintenanceRunner(steps, () => false, new InstantDelay().Delay);

        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["backup", "quick_check", "evict"], ran);
    }

    [Fact]
    public async Task Failing_step_does_not_stop_the_rest()
    {
        var ran = new ConcurrentQueue<string>();
        var steps = new[]
        {
            Step("a", () => ran.Enqueue("a")),
            new MaintenanceStep("boom", (_, _) => throw new InvalidOperationException("step failed"), Writes: true),
            new MaintenanceStep("async boom", async (_, _) => { await Task.Yield(); throw new IOException("step failed later"); }, Writes: false),
            Step("d", () => ran.Enqueue("d"), writes: true),
        };
        await using var runner = new MaintenanceRunner(steps, () => false, new InstantDelay().Delay);
        using var trace = Curio.TestSupport.CapturingTraceListener.Attach();

        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["a", "d"], ran);
        Assert.Contains(trace.Lines, l => l.Contains("boom", StringComparison.Ordinal) && l.Contains("step failed", StringComparison.Ordinal));
        Assert.Contains(trace.Lines, l => l.Contains("async boom", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Start_twice_runs_once()
    {
        var instant = new InstantDelay();
        var runs = 0;
        await using var runner = new MaintenanceRunner([Step("only", () => Interlocked.Increment(ref runs))], () => false, instant.Delay);

        runner.Start();
        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        runner.Start();   // also after it finished

        Assert.Equal(1, runs);
        Assert.Equal(1, instant.Asked.Count(s => s == MaintenanceRunner.StartDelay));
    }

    [Fact]
    public async Task Dispose_cancels_running_step()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var later = false;
        var steps = new[]
        {
            new MaintenanceStep("long", async (_, ct) =>
            {
                started.SetResult();
                try { await Task.Delay(System.Threading.Timeout.Infinite, ct); }
                catch (OperationCanceledException) { cancelled.SetResult(); throw; }
            }, Writes: true),
            Step("later", () => later = true),
        };
        var runner = new MaintenanceRunner(steps, () => false, new InstantDelay().Delay);
        runner.Start();
        await started.Task.WaitAsync(Timeout, Ct);

        await runner.DisposeAsync().AsTask().WaitAsync(Timeout, Ct);

        Assert.True(cancelled.Task.IsCompleted);   // dispose waited for the step to end
        Assert.False(later);
        Assert.False(runner.IsBusy);
        await runner.DisposeAsync();   // a second dispose is harmless
    }

    [Fact]
    public async Task Dispose_during_the_start_delay_runs_nothing()
    {
        var ran = false;
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Delay(TimeSpan span, CancellationToken ct)
        {
            waiting.TrySetResult();
            return Task.Delay(System.Threading.Timeout.Infinite, ct);
        }

        var runner = new MaintenanceRunner([Step("only", () => ran = true)], () => false, Delay);
        runner.Start();
        await waiting.Task.WaitAsync(Timeout, Ct);

        await runner.DisposeAsync().AsTask().WaitAsync(Timeout, Ct);

        Assert.False(ran);
    }

    [Fact]
    public async Task Drops_the_near_match_index_every_minute_once_the_steps_are_done()
    {
        var drops = 0;
        var third = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var intervals = new ConcurrentQueue<TimeSpan>();
        async Task Delay(TimeSpan span, CancellationToken ct)
        {
            intervals.Enqueue(span);
            if (span != MaintenanceRunner.IdleDropInterval) { await Task.Yield(); return; }
            if (Volatile.Read(ref drops) >= 3) { third.TrySetResult(); await Task.Delay(System.Threading.Timeout.Infinite, ct); }
            await Task.Yield();
        }

        await using var runner = new MaintenanceRunner([Step("only")], () => false, Delay, periodic: () => Interlocked.Increment(ref drops));

        runner.Start();
        await third.Task.WaitAsync(Timeout, Ct);

        Assert.Equal(3, Volatile.Read(ref drops));
        Assert.Equal(TimeSpan.FromSeconds(60), MaintenanceRunner.IdleDropInterval);
        Assert.Equal(MaintenanceRunner.StartDelay, intervals.First());
    }

    // The steps go through every file's row and leave the heap committed: the host gives the memory back once, when they are done.
    [Fact]
    public async Task Runs_the_settled_action_once_after_the_last_step()
    {
        var order = new ConcurrentQueue<string>();
        await using var runner = new MaintenanceRunner([Step("a", () => order.Enqueue("a")), Step("b", () => order.Enqueue("b"))],
            () => false, new InstantDelay().Delay, settled: () => order.Enqueue("settled"));

        runner.Start();
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["a", "b", "settled"], order);
    }

    [Fact]
    public async Task Start_racing_dispose_is_a_no_op_and_faults_no_task()
    {
        // Start used to read the token from the source Dispose had already disposed, inside a task nobody awaits.
        var unobserved = new ConcurrentQueue<Exception>();
        // The event is the whole process's: the finalizers run below also report tasks other tests (running at the same
        // time) left faulted, which made this test fail now and then. Only the runner's own failures count.
        void Record(object? _, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.ToString().Contains(nameof(MaintenanceRunner), StringComparison.Ordinal)) unobserved.Enqueue(e.Exception);
        }
        TaskScheduler.UnobservedTaskException += Record;
        try
        {
            var ran = 0;
            for (var i = 0; i < 3_000; i++)
            {
                var runner = new MaintenanceRunner([Step("a", () => Interlocked.Increment(ref ran))], () => false, (_, ct) => Task.Delay(Timeout, ct));
                var start = Task.Run(runner.Start, Ct);
                var dispose = Task.Run(() => runner.DisposeAsync().AsTask(), Ct);
                await Task.WhenAll(start, dispose).WaitAsync(Timeout, Ct);
                runner.Start();   // after the dispose: nothing
            }

            Assert.Equal(0, ran);   // the start delay never ends: no step ran
            await Task.Delay(50, Ct);
            for (var i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.Empty(unobserved);
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Record;
        }
    }

    [Fact]
    public async Task A_repeated_step_runs_after_each_interval_once_nothing_is_busy_and_stops_at_close()
    {
        var delay = new HeldDelay();
        var busy = false;
        var runs = 0;
        var runner = new MaintenanceRunner([], () => Volatile.Read(ref busy), delay.Delay,
            repeated: Step("r", () => Interlocked.Increment(ref runs), writes: true));
        var changes = 0;
        runner.BusyChanged += () => Interlocked.Increment(ref changes);
        runner.Start();
        await delay.Pass();   // the start delay
        await runner.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        var first = changes;

        await delay.Waiting();
        Assert.Equal(0, runs);
        Volatile.Write(ref busy, true);
        await delay.Pass();   // the interval
        await delay.Pass();   // a poll while busy
        await delay.Waiting();
        Assert.Equal(0, runs);
        Volatile.Write(ref busy, false);
        await delay.Pass();
        await delay.Waiting();   // the next interval
        Assert.Equal(1, runs);
        await delay.Pass();
        await delay.Waiting();
        Assert.Equal(2, runs);
        Assert.Equal(first, changes);   // no busy indicator for it

        await runner.DisposeAsync().AsTask().WaitAsync(Timeout, Ct);
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task A_repeated_step_that_writes_never_runs_after_a_failed_integrity_check()
    {
        var delay = new HeldDelay();
        var runs = 0;
        await using var runner = new MaintenanceRunner([Step("check", () => throw new MaintenanceWritesBlockedException())], () => false, delay.Delay,
            repeated: Step("r", () => Interlocked.Increment(ref runs), writes: true));
        runner.Start();
        await delay.Pass();

        await delay.Pass();
        await delay.Waiting();

        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task A_wait_for_searches_does_not_wait_for_an_import()
    {
        var delay = new HeldDelay();
        await using var runner = new MaintenanceRunner([], () => true, delay.Delay);

        await runner.WaitWhileSearchingAsync(Ct).WaitAsync(Timeout, Ct);
        runner.SearchStarted();
        var wait = runner.WaitWhileSearchingAsync(Ct);
        await delay.Waiting();
        Assert.False(wait.IsCompleted);
        runner.SearchEnded();
        await delay.Pass();
        await wait.WaitAsync(Timeout, Ct);
    }

    // ---- match counts (MatchCounter)

    [Fact]
    public async Task Written_is_raised_after_a_recount_that_succeeded_only()
    {
        var (delay, recounts) = (new HeldDelay(), new FailingRecounts { Broken = true });
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        var written = 0;
        counter.Written += () => Interlocked.Increment(ref written);

        await Assert.ThrowsAsync<IOException>(() => counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct));
        Assert.Equal(0, written);
        recounts.Broken = false;
        counter.Note([1]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);
        Assert.Equal(1, written);
        recounts.Broken = true;
        counter.Note([2]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);
        Assert.Equal(1, written);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_handler_of_Written_that_throws_neither_fails_the_recount_nor_stops_the_next(bool cancelled)
    {
        var (delay, recounts) = (new HeldDelay(), new Recounts());
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        var heard = 0;
        counter.Written += () => throw (cancelled ? new OperationCanceledException() : new InvalidOperationException("boom"));
        counter.Written += () => Interlocked.Increment(ref heard);

        await counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct);
        counter.Note([1]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);
        counter.Note([2]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "1", "2"], recounts.Runs);   // nothing counted twice
        Assert.Equal(3, heard);
    }

    /// <summary>A delay that completes when <see cref="Pass"/> is called, and records nothing else.</summary>
    private sealed class HeldDelay
    {
        private readonly ConcurrentQueue<TaskCompletionSource> _waits = new();

        public Task Delay(TimeSpan span, CancellationToken ct)
        {
            var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waits.Enqueue(wait);
            return wait.Task.WaitAsync(ct);
        }

        /// <summary>Completes once someone waits.</summary>
        public async Task Waiting()
        {
            var limit = DateTime.UtcNow + Timeout;
            while (_waits.IsEmpty && DateTime.UtcNow < limit) await Task.Delay(1, Ct);
            Assert.False(_waits.IsEmpty, "Nothing waits.");
        }

        public async Task Pass()
        {
            await Waiting();
            Assert.True(_waits.TryDequeue(out var wait));
            wait.SetResult();
        }
    }

    private sealed class Recounts
    {
        public ConcurrentQueue<string> Runs { get; } = new();

        public async Task Run(IReadOnlyCollection<long>? tags, Func<CancellationToken, Task> between, CancellationToken ct)
        {
            await between(ct);
            ct.ThrowIfCancellationRequested();
            Runs.Enqueue(tags is null ? "all" : string.Join(',', tags.Order()));
        }
    }

    private static Task Go(CancellationToken ct) => Task.CompletedTask;

    [Fact]
    public async Task Counts_follow_a_burst_of_changes_once()
    {
        var (delay, recounts) = (new HeldDelay(), new Recounts());
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        await counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct);
        Assert.Equal(["all"], recounts.Runs);

        for (var i = 0; i < 25; i++) counter.Note([i % 3]);
        await delay.Waiting();
        for (var i = 0; i < 25; i++) counter.Note([i % 4]);
        await delay.Pass();   // changes arrived while it waited: it waits again
        Assert.Equal(["all"], recounts.Runs);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "0,1,2,3"], recounts.Runs);
        Assert.Equal(TimeSpan.FromSeconds(1), MatchCounter.Debounce);
    }

    [Fact]
    public async Task Nothing_is_recounted_before_the_first_run_and_changes_are_kept_for_it()
    {
        var (delay, recounts) = (new HeldDelay(), new Recounts());
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);

        counter.Note([1]);
        counter.NoteAll();
        await Task.Delay(100, Ct);   // only gives a wrong implementation the time to show it
        Assert.Empty(recounts.Runs);

        var seen = false;
        var first = counter.StartAsync(_ =>
        {
            if (!seen) counter.Note([7]);   // a change while the first run is under way
            seen = true;
            return Task.CompletedTask;
        }, Ct);
        await first.WaitAsync(Timeout, Ct);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "7"], recounts.Runs);
    }

    [Fact]
    public async Task Closing_stops_the_work()
    {
        var recounts = new Recounts();
        var instant = new InstantDelay();
        var counter = new MatchCounter(recounts.Run, instant.Delay);
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = false;
        await counter.StartAsync(async ct =>
        {
            if (!busy) return;
            waiting.TrySetResult();
            await Task.Delay(System.Threading.Timeout.Infinite, ct);   // an import that never ends
        }, Ct).WaitAsync(Timeout, Ct);
        busy = true;
        counter.Note([1]);
        await waiting.Task.WaitAsync(Timeout, Ct);

        await counter.DisposeAsync().AsTask().WaitAsync(Timeout, Ct);
        counter.Note([2]);   // nothing more after closing

        Assert.Equal(["all"], recounts.Runs);
    }

    /// <summary>A recount that fails while <see cref="Broken"/>, after telling what it was asked for.</summary>
    private sealed class FailingRecounts
    {
        private readonly Recounts _inner = new();

        public volatile bool Broken;
        public ConcurrentQueue<string> Runs => _inner.Runs;
        public Action? Failing { get; set; }

        public async Task Run(IReadOnlyCollection<long>? tags, Func<CancellationToken, Task> between, CancellationToken ct)
        {
            await _inner.Run(tags, between, ct);
            if (!Broken) return;
            Failing?.Invoke();
            throw new IOException("The disk is full.");
        }
    }

    [Fact]
    public async Task The_tags_of_a_failed_recount_are_counted_with_the_next_change()
    {
        var (delay, recounts) = (new HeldDelay(), new FailingRecounts());
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        await counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct);
        recounts.Broken = true;
        counter.Note([1, 2]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);   // not tried again by itself
        Assert.Equal(["all", "1,2"], recounts.Runs);

        recounts.Broken = false;
        counter.Note([3]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "1,2", "1,2,3"], recounts.Runs);
    }

    [Fact]
    public async Task A_change_during_a_failing_recount_takes_its_tags_along_once()
    {
        var (delay, recounts) = (new HeldDelay(), new FailingRecounts());
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        await counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct);
        recounts.Broken = true;
        recounts.Failing = () =>
        {
            recounts.Failing = null;
            recounts.Broken = false;
            counter.Note([3]);
        };
        counter.Note([1]);
        await delay.Pass();
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "1", "1,3"], recounts.Runs);
    }

    [Fact]
    public async Task A_failed_first_run_is_made_up_for_with_the_next_change()
    {
        var (delay, recounts) = (new HeldDelay(), new FailingRecounts { Broken = true });
        await using var counter = new MatchCounter(recounts.Run, delay.Delay);
        await Assert.ThrowsAsync<IOException>(() => counter.StartAsync(Go, Ct).WaitAsync(Timeout, Ct));
        await counter.WhenIdle.WaitAsync(Timeout, Ct);
        Assert.Equal(["all"], recounts.Runs);

        recounts.Broken = false;
        counter.Note([5]);
        await delay.Pass();
        await counter.WhenIdle.WaitAsync(Timeout, Ct);

        Assert.Equal(["all", "all"], recounts.Runs);
    }
}
