using Avalonia.Headless.XUnit;
using System.Diagnostics;
using System.Text.Json;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Counts posts and runs them inline, one at a time (they come from the panel's worker).</summary>
internal sealed class CountingDispatcher : IUiDispatcher
{
    private readonly object _lock = new();
    private int _posts;

    public int Posts => Volatile.Read(ref _posts);

    public void Post(Action action)
    {
        lock (_lock)
        {
            Interlocked.Increment(ref _posts);
            action();
        }
    }
}

/// <summary>A temp library whose import jobs run a fake handler, and the Jobs panel's view-model over it.</summary>
internal sealed class JobsFixture : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly List<JobsViewModel> _panels = [];

    public LibraryHost Host { get; private set; } = null!;

    public CountingDispatcher Dispatcher { get; } = new();

    public FakeToastService Toasts { get; } = new();

    public RightPaneViewModel RightPane { get; } = new();

    /// <summary>Jobs whose source path contains "hold" wait for this.</summary>
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public static async Task<JobsFixture> CreateAsync()
    {
        var f = new JobsFixture();
        f.Host = await f._fixture.OpenAsync(create: true);
        f.Host.Scheduler.Register(ImportPipeline.JobType, async (job, _, ct) =>
        {
            var p = JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)!;
            if (p.SourcePath.Contains("hold", StringComparison.Ordinal)) await f.Release.Task.WaitAsync(ct);
            var result = p.SourcePath.Contains("bad", StringComparison.Ordinal)
                ? new ImportJobResult("Failed", ImportReasons.SourceMissing, null, "None")
                : p.SourcePath.Contains("gone", StringComparison.Ordinal)
                    ? new ImportJobResult("Imported", null, 1, "DeletedPermanently")
                    : p.SourcePath.Contains("near", StringComparison.Ordinal)
                    ? new ImportJobResult("HeldForReview", ImportReasons.NearMatch, null, "None")
                    : p.SourcePath.Contains("kept", StringComparison.Ordinal)
                        ? new ImportJobResult("Imported", null, 1, "KeptNoRecycleBin")
                        : new ImportJobResult("Imported", null, 1, "None");
            return result.ToJson();
        });
        return f;
    }

    public JobsViewModel Panel(IUiDispatcher? dispatcher = null, Task? firstLook = null)
    {
        var ui = new UiContext(dispatcher ?? Dispatcher, new FakeDialogService(), Toasts,
            new AppSettingsStore(Path.Combine(_fixture.Tmp.Path, "settings.json")));
        var panel = new JobsViewModel(Host, ui, RightPane, firstLook);
        _panels.Add(panel);
        return panel;
    }

    public static string Payload(string path) =>
        JsonSerializer.Serialize(new ImportJobPayload(path, Path.GetFileName(path), false), JobJson.Default.ImportJobPayload);

    /// <summary>The first column of every row of <paramref name="sql"/>, once the library is closed.</summary>
    public async Task<List<string>> RowsAfterCloseAsync(string sql)
    {
        await Host.DisposeAsync();
        return _fixture.Rows(sql);
    }

    public async Task<long> EnqueueAsync(params string[] names)
    {
        var batch = await Host.Jobs.NextBatchIdAsync();
        await Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [.. names.Select(n => Payload("/in/" + n))], batchId: batch);
        return batch;
    }

    public static async Task WaitAsync(Func<bool> condition, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), "timed out waiting for " + what);
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var panel in _panels) await panel.CloseAsync();
        Release.TrySetResult();
        await Host.DisposeAsync();
        _fixture.Dispose();
    }
}

public class JobsViewModelTests
{
    private static BatchViewModel? Find(JobsViewModel panel, long id) => panel.Batches.ToArray().FirstOrDefault(b => b.BatchId == id);

    // The limit counts from the last job that ended: how long a batch takes says only how fast the machine's disk is.
    private static async Task FinishedAsync(JobsViewModel panel, long id)
    {
        var (watch, done) = (Stopwatch.StartNew(), -1);
        while (Find(panel, id) is not { Finished: true })
        {
            var (now, total) = Find(panel, id) is { } batch ? (batch.Done, batch.Total) : (-1, 0);
            if (now != done) watch.Restart();
            done = now;
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"batch {id} stands still at {done} of {total}");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task Problem_rows_show_sanitized_names()
    {
        await using var f = await JobsFixture.CreateAsync();
        var batch = await f.EnqueueAsync("bad\u202Egnp.exe");
        var panel = f.Panel();
        await FinishedAsync(panel, batch);

        Assert.Equal("badgnp.exe", Assert.Single(Find(panel, batch)!.Problems).Name);
    }

    [Fact]
    public async Task Lists_open_batches_at_open()
    {
        await using var f = await JobsFixture.CreateAsync();
        var done = await f.EnqueueAsync("a", "bad");
        await f.Host.Scheduler.WhenIdleAsync();
        var running = await f.EnqueueAsync("b", "hold");

        var panel = f.Panel();
        await FinishedAsync(panel, done);
        await JobsFixture.WaitAsync(() => Find(panel, running) is { Done: 1, Total: 2 }, "the running batch");

        Assert.Equal([running, done], panel.Batches.Select(b => b.BatchId));
        var finished = Find(panel, done)!;
        Assert.Equal([string.Format(Strings.ReportImported, 1), string.Format(Strings.ReportFailed, 1)], finished.Headline);
        Assert.NotNull(finished.Report);
        var row = Assert.Single(finished.Problems);
        Assert.Equal("bad", row.Name);
        Assert.Equal(ReasonText.For("Failed", ImportReasons.SourceMissing), row.Text);
        Assert.False(row.CanReview);
        Assert.False(Find(panel, running)!.Finished);
        Assert.Equal(string.Format(Strings.JobsProgress, 1, 2), Find(panel, running)!.ProgressText);
        Assert.Empty(f.Toasts.Shown);   // finished before the panel existed: no toast
    }

    [Fact]
    public async Task Finished_batch_has_report_and_toast()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var finishedIds = new List<long>();
        panel.BatchFinished += finishedIds.Add;

        var id = await f.EnqueueAsync("a", "kept", "near");
        await FinishedAsync(panel, id);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the toast");

        var batch = Find(panel, id)!;
        Assert.Equal(3, batch.Done);
        Assert.Equal([string.Format(Strings.ReportKeptNoRecycleBin, 1)], batch.KeptLines);
        var held = Assert.Single(batch.Problems, r => r.CanReview);
        Assert.Equal("near", held.Name);
        held.Review!.Execute(null);
        Assert.Equal(RightPaneTab.Review, f.RightPane.SelectedTab);
        Assert.Equal([id], finishedIds);
        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(ImportReportText.Toast(batch.Report!), toast.Text);
        var show = Assert.Single(toast.Actions);
        Assert.Equal(Strings.ToastShowReport, show.Label);
        await show.Run();
        Assert.Equal(RightPaneTab.Jobs, f.RightPane.SelectedTab);
        Assert.True(batch.IsExpanded);
    }

    [Fact]
    public async Task A_batch_that_ends_before_the_first_look_is_still_announced()
    {
        await using var f = await JobsFixture.CreateAsync();
        var batch = await f.Host.Jobs.NextBatchIdAsync();
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/hold")], batchId: batch);
        var look = new TaskCompletionSource();
        var panel = f.Panel(firstLook: look.Task);

        f.Release.SetResult();
        await f.Host.Scheduler.WhenIdleAsync();
        look.SetResult();
        await FinishedAsync(panel, batch);

        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the toast");
    }

    [Fact]
    public async Task A_batch_still_being_enqueued_is_not_finished()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.Host.Jobs.NextBatchIdAsync();

        var enqueuing = panel.TrackEnqueue(id, 3);
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/a")], batchId: id);
        await JobsFixture.WaitAsync(() => Find(panel, id) is { Done: 1 }, "the first slice");
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(Find(panel, id)!.Finished);
        Assert.Equal(3, Find(panel, id)!.Total);
        Assert.Empty(f.Toasts.Shown);

        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType,
            [JobsFixture.Payload("/in/b"), JobsFixture.Payload("/in/c")], batchId: id);
        enqueuing.Dispose();
        await FinishedAsync(panel, id);

        Assert.Equal([string.Format(Strings.ReportImported, 3)], Find(panel, id)!.Headline);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        Assert.Single(f.Toasts.Shown);
    }

    [Fact]
    public async Task Progress_is_throttled()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var watch = Stopwatch.StartNew();

        var id = await f.EnqueueAsync([.. Enumerable.Range(0, 1000).Select(i => "f" + i)]);
        await FinishedAsync(panel, id);
        var elapsed = watch.Elapsed;

        Assert.Equal(1000, Find(panel, id)!.Done);
        Assert.InRange(f.Dispatcher.Posts, 1, (int)(elapsed.TotalMilliseconds / 100) + 3);
    }

    [Fact]
    public async Task Cancel_cancels_queued_jobs()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.EnqueueAsync([.. Enumerable.Range(0, 200).Select(i => "hold" + i)]);
        await JobsFixture.WaitAsync(() => Find(panel, id) is { Total: 200 }, "the batch");

        await Find(panel, id)!.CancelCommand.ExecuteAsync(null);
        await FinishedAsync(panel, id);

        var jobs = await f.Host.Jobs.ListBatchAsync(id);
        Assert.All(jobs, j => Assert.Equal(JobState.Cancelled, j.State));
        Assert.Equal([string.Format(Strings.ReportSkipped, 200)], Find(panel, id)!.Headline);
    }

    [Fact]
    public async Task Cancel_during_enqueue_also_cancels_the_slices_still_to_come()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.Host.Jobs.NextBatchIdAsync();
        var enqueuing = panel.TrackEnqueue(id, 2);
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/hold1")], batchId: id);
        await JobsFixture.WaitAsync(() => Find(panel, id) is not null, "the batch");

        await Find(panel, id)!.CancelCommand.ExecuteAsync(null);
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/hold2")], batchId: id);
        enqueuing.Dispose();
        await FinishedAsync(panel, id);

        Assert.All(await f.Host.Jobs.ListBatchAsync(id), j => Assert.Equal(JobState.Cancelled, j.State));
    }

    [AvaloniaFact]
    public async Task Closing_the_library_closes_the_panel()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var page = f.Page;
        var jobs = page.Jobs!;
        await f.Import.ImportPathsAsync([f.Write("a.png")]);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the report toast");
        var report = f.Toasts.Shown[0];
        page.RightPane.SelectedTab = RightPaneTab.Info;

        await f.Shell.CloseLibraryAsync();

        Assert.True(jobs.IsClosed);
        Assert.False(f.Toasts.IsPending(report));
        await report.Actions[0].Run();   // a click that was on its way: nothing of the closed library moves
        Assert.Equal(RightPaneTab.Info, page.RightPane.SelectedTab);   // not the Jobs tab the report offers
    }

    [Fact]
    public async Task Dismiss_deletes_batch()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.EnqueueAsync("a", "bad");
        await FinishedAsync(panel, id);

        await Find(panel, id)!.DismissCommand.ExecuteAsync(null);
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Empty(panel.Batches);
        Assert.Empty(await f.Host.Jobs.ListBatchAsync(id));
    }

    [Fact]
    public async Task Activity_text_sums_running_batches()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        Assert.Null(panel.ActivityText);

        await f.EnqueueAsync("a", "hold1");
        await f.EnqueueAsync("b", "c", "hold2");
        await JobsFixture.WaitAsync(() => panel.ActivityText == string.Format(Strings.StatusImporting, 3, 5), "the sum");

        f.Release.SetResult();
        await JobsFixture.WaitAsync(() => panel.ActivityText is null, "idle");
    }

    [Fact]
    public async Task A_closed_panel_changes_nothing()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.EnqueueAsync("hold");
        await JobsFixture.WaitAsync(() => Find(panel, id) is not null, "the batch");

        await panel.CloseAsync();
        var posts = f.Dispatcher.Posts;
        f.Release.SetResult();
        await f.Host.Scheduler.WhenIdleAsync();
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Equal(posts, f.Dispatcher.Posts);
        Assert.False(Find(panel, id)!.Finished);
        Assert.Empty(f.Toasts.Shown);
    }

    [Fact]
    public async Task A_failed_read_of_one_batch_does_not_lose_another_batchs_end()
    {
        await using var f = await JobsFixture.CreateAsync();
        var look = new TaskCompletionSource();
        var panel = f.Panel(firstLook: look.Task);
        var finishedIds = new List<long>();
        panel.BatchFinished += finishedIds.Add;
        var first = await f.EnqueueAsync("a");
        var second = await f.EnqueueAsync("b");
        await f.Host.Scheduler.WhenIdleAsync();
        var failures = 0;
        panel.StoreStepForTests = (step, id) =>
        {
            if (step == "report" && id == second && failures++ == 0) throw new IOException("test: read failed");
        };

        look.SetResult();
        await FinishedAsync(panel, second);
        await FinishedAsync(panel, first);

        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 2, "both toasts");
        Assert.Equal([first, second], finishedIds.Order());
    }

    [Fact]
    public async Task A_failed_dismiss_does_not_announce_the_batch_again()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var finishedIds = new List<long>();
        panel.BatchFinished += finishedIds.Add;
        var id = await f.EnqueueAsync("a");
        await FinishedAsync(panel, id);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the toast");
        long other = 0;
        panel.StoreStepForTests = (step, _) =>
        {
            if (step != "dismiss") return;
            other = f.EnqueueAsync("b").GetAwaiter().GetResult();   // the panel reads while the batch counts as dismissed
            JobsFixture.WaitAsync(() => Find(panel, other) is { Finished: true }, "the other batch").GetAwaiter().GetResult();
            throw new IOException("test: delete failed");
        };

        await Find(panel, id)!.DismissCommand.ExecuteAsync(null);
        var after = await f.EnqueueAsync("c");
        await FinishedAsync(panel, after);

        Assert.Contains(f.Toasts.Shown, t => t.Text.Contains("delete failed", StringComparison.Ordinal));
        Assert.Equal([id, other, after], finishedIds);
        Assert.NotNull(Find(panel, id));
    }

    [Fact]
    public async Task Jobs_that_end_after_the_first_look_are_not_remembered()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var warmUp = await f.EnqueueAsync("a");
        await FinishedAsync(panel, warmUp);

        var id = await f.EnqueueAsync("b", "c");
        await FinishedAsync(panel, id);

        Assert.Equal(0, panel.RememberedEndedJobs);
    }

    [Fact]
    public async Task A_cancel_is_finished_even_when_the_library_closes_right_after()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.EnqueueAsync([.. Enumerable.Range(0, 500).Select(i => "hold" + i)]);
        await JobsFixture.WaitAsync(() => Find(panel, id) is { Total: 500 }, "the batch");
        using var hold = new ManualResetEventSlim();
        panel.StoreStepForTests = (step, _) =>
        {
            if (step == "cancel") hold.Wait(TimeSpan.FromSeconds(30));
        };

        var cancel = Find(panel, id)!.CancelCommand.ExecuteAsync(null);
        var closing = panel.CloseAsync();
        hold.Set();
        await closing;
        await cancel;

        Assert.Equal(["cancelled"], (await f.RowsAfterCloseAsync("SELECT DISTINCT state FROM jobs")));
    }

    [Fact]
    public async Task A_cancel_during_an_enqueue_holds_the_close_until_every_slice_is_cancelled()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();
        var id = await f.Host.Jobs.NextBatchIdAsync();
        var enqueuing = panel.TrackEnqueue(id, 2);
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/hold1")], batchId: id);
        await JobsFixture.WaitAsync(() => Find(panel, id) is not null, "the batch");
        await Find(panel, id)!.CancelCommand.ExecuteAsync(null);

        var closing = panel.CloseAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted, "the close did not wait for the slices still to come");
        await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [JobsFixture.Payload("/in/hold2")], batchId: id);
        enqueuing.Dispose();
        await closing;

        Assert.Equal(["cancelled"], (await f.RowsAfterCloseAsync("SELECT DISTINCT state FROM jobs")));
    }

    [Fact]
    public async Task A_permanently_deleted_original_is_a_warning_of_its_own()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel();

        var id = await f.EnqueueAsync("gone", "kept");
        await FinishedAsync(panel, id);

        var batch = Find(panel, id)!;
        Assert.Equal(Strings.ReportDeletedPermanentlyOne, batch.Warning);
        Assert.Equal([string.Format(Strings.ReportKeptNoRecycleBin, 1)], batch.KeptLines);
    }

    [AvaloniaFact]
    public async Task The_shell_shows_the_activity_in_the_status_bar_and_imports_report()
    {
        await using var f = new ImportFixture();
        await f.OpenAsync();
        var a = f.Write("a.png");

        await f.Import.ImportPathsAsync([a]);   // not a real image: the pipeline still ends the job
        var page = f.Page;
        await JobsFixture.WaitAsync(() => page.Jobs!.Batches.ToArray() is [{ Finished: true }] && page.ActivityText.Length == 0,
            "the import to finish");

        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the toast");
    }
}
