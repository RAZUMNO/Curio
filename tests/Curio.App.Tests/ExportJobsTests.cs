using System.Globalization;
using System.Security.Cryptography;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Jobs;
using Curio.Data.Export;
using Curio.Data.Import;
using Curio.Data.Sql;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Free space that can be taken away, or that holds the export at one of its files.</summary>
internal sealed class GatedSpace : IFreeSpace
{
    private int _asked;

    public long Bytes { get; set; } = long.MaxValue;

    /// <summary>The question (counted from 1) that waits for <see cref="Release"/>; 0: none.</summary>
    public int HoldAt { get; set; }

    public ManualResetEventSlim Release { get; } = new();

    public long AvailableBytes(string directory)
    {
        if (Interlocked.Increment(ref _asked) == HoldAt) Release.Wait(TimeSpan.FromSeconds(30));
        return Bytes;
    }
}

/// <summary>An open library with exportable files, a target folder and the Jobs panel's view-model over it.</summary>
internal sealed class ExportPanelFixture : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly List<JobsViewModel> _panels = [];

    public GatedSpace Space { get; } = new();

    public LibraryHost Host { get; private set; } = null!;

    public FakeToastService Toasts { get; } = new();

    public RightPaneViewModel RightPane { get; } = new();

    public List<string> Revealed { get; } = [];

    public long[] Files { get; private set; } = [];

    public string Target { get; private set; } = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<ExportPanelFixture> OpenAsync(int files = 2)
    {
        var f = new ExportPanelFixture();
        f.Host = await f.StartAsync(create: true);
        f.Target = Directory.CreateDirectory(Path.Combine(f._fixture.Tmp.Path, "Holiday")).FullName;
        f.Files = await f.SeedAsync(files);
        return f;
    }

    private Task<LibraryHost> StartAsync(bool create) => LibraryHost.OpenAsync(new HostOpenRequest(_fixture.Root, create),
        _fixture.Platform() with { FreeSpace = Space }, new RecordingProgress(), Ct, _fixture.Options());

    public async Task ReopenAsync()
    {
        foreach (var panel in _panels) await panel.CloseAsync();
        await Host.DisposeAsync();
        Host = await StartAsync(create: false);
    }

    private async Task<long[]> SeedAsync(int count)
    {
        var ids = new long[count];
        for (var i = 0; i < count; i++)
        {
            var content = System.Text.Encoding.UTF8.GetBytes($"picture {i}");
            var sha = Hash256.FromBytes(SHA256.HashData(content));
            var path = Host.Session.Layout.StoredPath(sha, "png");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, content, Ct);
            ids[i] = await Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.Cmd("""
                    INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, status, imported_at, modified_at, disk_mtime)
                    VALUES ($sha, 'store', 'png', randomblob(16), $size, 'image/png', 1, 1, 'inbox', 1, 1, 1) RETURNING id
                    """, tx).P("$sha", sha.ToArray()).P("$size", (long)content.Length);
                return (long)cmd.ExecuteScalar()!;
            }, Ct);
        }

        return ids;
    }

    public JobsViewModel Panel(IUiDispatcher? dispatcher = null, IToastService? toasts = null)
    {
        var ui = new UiContext(dispatcher ?? new CountingDispatcher(), new FakeDialogService(), toasts ?? Toasts,
            new AppSettingsStore(Path.Combine(_fixture.Tmp.Path, "settings.json")));
        var panel = new JobsViewModel(Host, ui, RightPane) { Reveal = path => { lock (Revealed) Revealed.Add(path); } };
        _panels.Add(panel);
        return panel;
    }

    public async Task<long> ExportAsync(params long[] files)
    {
        var start = await Host.ExportAsync(new ExportRequest(Target, files.Length == 0 ? Files : files, null, false, "{number}", false));
        Assert.Null(start.Problem);
        // As the page does after the dialog: a job that only waits says nothing by itself.
        foreach (var panel in _panels.Where(p => !p.IsClosed)) panel.ExportStarted(start.BatchId!.Value);
        return start.BatchId!.Value;
    }

    /// <summary>An export whose rows are written as given, by (outcome, detail, text file): the job only has to end.</summary>
    public async Task<long> ExportedAsync(params (string? Done, string? Detail, string? Text)[] rows)
    {
        long batch;
        await using (await Host.Scheduler.HoldAsync(ExportJob.JobType, Ct))
        {
            batch = await ExportAsync();
            var job = long.Parse(Assert.Single(Rows($"SELECT id FROM jobs WHERE batch_id = {batch}")), CultureInfo.InvariantCulture);
            await Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                for (var i = 0; i < rows.Length; i++)
                {
                    using var cmd = c.Cmd("INSERT INTO export_items(job_id, seq, file_id, rel_path, done, detail, text_file) " +
                                          "VALUES ($job, $seq, 1, $path, $done, $detail, $text)", tx)
                        .P("$job", job).P("$seq", i).P("$path", $"{i + 1}.png").P("$done", rows[i].Done)
                        .P("$detail", rows[i].Detail).P("$text", rows[i].Text);
                    cmd.ExecuteNonQuery();
                }

                return 0;
            }, Ct);
        }

        return batch;
    }

    public List<string> Rows(string sql)
    {
        using var c = Host.Session.Db.OpenReader();
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture)!);
        return rows;
    }

    public async ValueTask DisposeAsync()
    {
        Space.Release.Set();
        foreach (var panel in _panels) await panel.CloseAsync();
        await Host.DisposeAsync();
        _fixture.Dispose();
    }
}

public class ExportJobsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    private static ExportBatchViewModel? Find(JobsViewModel panel, long id) =>
        panel.Batches.ToArray().OfType<ExportBatchViewModel>().FirstOrDefault(b => b.BatchId == id);

    private static async Task<ExportBatchViewModel> FinishedAsync(JobsViewModel panel, long id)
    {
        await JobsFixture.WaitAsync(() => Find(panel, id) is { Finished: true }, $"export {id} to finish");
        return Find(panel, id)!;
    }

    [Fact]
    public async Task A_running_export_shows_how_far_it_is_and_where_to()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Space.HoldAt = 2;
        var panel = f.Panel();
        var id = await f.ExportAsync();

        await JobsFixture.WaitAsync(() => Find(panel, id) is { Done: 1, Total: 2 }, "the first file");
        var batch = Find(panel, id)!;
        Assert.Equal(F(Strings.ExportRunning, 1, 2), batch.RunningText);
        Assert.Equal("Holiday", batch.TargetName);
        Assert.False(batch.Finished);
        Assert.Null(batch.StateText);
        Assert.Null(panel.ActivityText);

        f.Space.Release.Set();
        await FinishedAsync(panel, id);
    }

    [Fact]
    public async Task Progress_is_read_at_most_twice_a_second()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Space.HoldAt = 2;
        var now = 1_000L;
        var reads = 0;
        var panel = f.Panel();
        panel.Now = () => Interlocked.Read(ref now);
        panel.StoreStepForTests = (step, _) =>
        {
            if (step == "progress") Interlocked.Increment(ref reads);
        };
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => Volatile.Read(ref reads) == 1, "the first read");

        // Many turns of the panel, no time passed.
        for (var i = 0; i < 6; i++)
        {
            panel.ExportStarted(id);
            await Task.Delay(120, Ct);
        }

        Assert.Equal(1, Volatile.Read(ref reads));
        Interlocked.Add(ref now, 499);
        await Task.Delay(250, Ct);
        Assert.Equal(1, Volatile.Read(ref reads));
        Interlocked.Add(ref now, 1);
        await JobsFixture.WaitAsync(() => Volatile.Read(ref reads) == 2, "the second read, with nothing else changing");
        f.Space.Release.Set();
    }

    // An export whose target folder is gone when it starts: set aside.
    private static async Task<long> SetAsideAsync(ExportPanelFixture f, JobsViewModel panel)
    {
        long id;
        await using (await f.Host.Scheduler.HoldAsync(ExportJob.JobType, Ct))
        {
            id = await f.ExportAsync();
            Directory.Delete(f.Target);
        }

        await JobsFixture.WaitAsync(() => Find(panel, id) is { IsSetAside: true }, "the export to be set aside");
        return id;
    }

    private static Task ContinueAsync(ExportBatchViewModel batch) => batch.ContinueCommand.ExecuteAsync(null);

    private static Task CancelAsync(ExportBatchViewModel batch) =>
        ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)batch.CancelCommand).ExecuteAsync(null);

    [Fact]
    public async Task An_export_without_room_is_set_aside_the_next_one_runs_and_Continue_finishes_it()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Space.Bytes = 0;
        var panel = f.Panel();
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => Find(panel, id) is { IsSetAside: true }, "the export to be set aside");
        var batch = Find(panel, id)!;
        Assert.Equal(Strings.ExportPausedDiskFull, batch.StateText);
        Assert.False(batch.Finished);
        Assert.False(panel.HasFinished);
        Assert.False(f.Host.Scheduler.IsPaused(ExportJob.JobType));
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(F(Strings.ExportToastPausedDiskFull, "Holiday"), toast.Text);
        var action = Assert.Single(toast.Actions);
        Assert.Equal(Strings.ToastShowJobs, action.Label);
        f.RightPane.SelectedTab = RightPaneTab.Review;
        await action.Run();
        Assert.Equal(RightPaneTab.Jobs, f.RightPane.SelectedTab);
        var jobs = f.Rows($"SELECT id FROM jobs WHERE batch_id = {id}");

        f.Space.Bytes = long.MaxValue;
        await FinishedAsync(panel, await f.ExportAsync());
        Assert.True(batch.IsSetAside);

        await ContinueAsync(batch);

        await FinishedAsync(panel, id);
        Assert.False(batch.IsSetAside);
        Assert.Null(batch.StateText);
        Assert.Equal(jobs, f.Rows($"SELECT id FROM jobs WHERE batch_id = {id}"));
        Assert.Single(f.Toasts.Shown, t => t.Text == F(Strings.ExportToastPausedDiskFull, "Holiday"));
    }

    [Fact]
    public async Task Continue_that_is_set_aside_again_says_so_again()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var id = await SetAsideAsync(f, panel);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 1, "the toast");
        await Task.Delay(300, Ct);
        Assert.Single(f.Toasts.Shown);   // once, however often the panel looks

        await ContinueAsync(Find(panel, id)!);

        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count == 2, "the second toast");
        Assert.False(f.Toasts.IsPending(f.Toasts.Shown[0]));
        Assert.All(f.Toasts.Shown, t => Assert.Equal(F(Strings.ExportToastPausedTargetMissing, "Holiday"), t.Text));
    }

    // The real queue, whose timers never run out: what was not closed or withdrawn is still there.
    private static ToastService RealToasts() =>
        new(ImmediateUiDispatcher.Instance, (_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));

    // Closes one toast after the other: the texts of all that were still to be seen.
    private static List<string> Drain(ToastService toasts)
    {
        var texts = new List<string>();
        while (toasts.Current is { } toast)
        {
            texts.Add(toast.Text);
            toasts.Close(toast);
        }

        return texts;
    }

    [Fact]
    public async Task The_notice_of_a_paused_export_outlasts_later_reports()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        using var toasts = RealToasts();
        f.Space.Bytes = 0;
        var panel = f.Panel(toasts: toasts);
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => toasts.Current is not null, "the toast");

        f.Space.Bytes = long.MaxValue;
        await FinishedAsync(panel, await f.ExportAsync());
        await FinishedAsync(panel, await f.ExportAsync());
        await Task.Delay(300, Ct);

        Assert.True(Find(panel, id)!.IsSetAside);
        var texts = Drain(toasts);
        Assert.Equal(2, texts.Count);   // the newest report only, and the notice
        Assert.Single(texts, t => t == F(Strings.ExportToastPausedDiskFull, "Holiday"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_notice_of_a_paused_export_goes_when_it_is_continued_or_cancelled(bool cancel)
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        using var toasts = RealToasts();
        var panel = f.Panel(toasts: toasts);
        var id = await SetAsideAsync(f, panel);
        await JobsFixture.WaitAsync(() => toasts.Current is not null, "the toast");
        Directory.CreateDirectory(f.Target);

        // Held, so that nothing of a continued export ends and brings a toast of its own.
        await using var hold = cancel ? null : await f.Host.Scheduler.HoldAsync(ExportJob.JobType, Ct);
        if (cancel)
        {
            await CancelAsync(Find(panel, id)!);
            await FinishedAsync(panel, id);
        }
        else
        {
            await ContinueAsync(Find(panel, id)!);
        }

        await JobsFixture.WaitAsync(() => !Find(panel, id)!.IsSetAside, "the export to go on");
        await Task.Delay(300, Ct);

        Assert.DoesNotContain(F(Strings.ExportToastPausedTargetMissing, "Holiday"), Drain(toasts));
    }

    [Fact]
    public async Task Two_exports_set_aside_both_tell_of_it_when_the_library_opens()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var first = f.Panel();
        long a, b;
        await using (await f.Host.Scheduler.HoldAsync(ExportJob.JobType, Ct))
        {
            a = await f.ExportAsync();
            b = await f.ExportAsync();
            Directory.Delete(f.Target);
        }

        await JobsFixture.WaitAsync(() => Find(first, a) is { IsSetAside: true } && Find(first, b) is { IsSetAside: true }, "both set aside");
        await f.ReopenAsync();
        using var toasts = RealToasts();
        var panel = f.Panel(toasts: toasts);
        await JobsFixture.WaitAsync(() => Find(panel, a) is { IsSetAside: true } && Find(panel, b) is { IsSetAside: true }
                                          && toasts.Current is not null, "both again");
        await Task.Delay(300, Ct);

        var text = F(Strings.ExportToastPausedTargetMissing, "Holiday");
        Assert.Equal([text, text], Drain(toasts));
    }

    [Fact]
    public async Task An_export_set_aside_is_still_there_after_a_restart()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var id = await SetAsideAsync(f, f.Panel());

        await f.ReopenAsync();
        var panel = f.Panel();

        await JobsFixture.WaitAsync(() => Find(panel, id) is { IsSetAside: true, Total: 2 }, "the export");
        var batch = Find(panel, id)!;
        Assert.Equal(F(Strings.ExportRunning, 0, 2), batch.RunningText);
        Assert.Equal(Strings.ExportPausedTargetMissing, batch.StateText);
        Assert.Equal("Holiday", batch.TargetName);
        // The first look after the library opened tells of it.
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count(t => t.Text == F(Strings.ExportToastPausedTargetMissing, "Holiday")) == 2,
            "the toast of the new panel");
        Directory.CreateDirectory(f.Target);
        await ContinueAsync(batch);
        await FinishedAsync(panel, id);
        Assert.Equal(2, Directory.GetFiles(f.Target).Length);
    }

    [Fact]
    public async Task Cancel_of_an_export_set_aside_removes_its_temporary_file_and_reports_it_cancelled()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var id = await SetAsideAsync(f, panel);
        var token = Assert.Single(f.Rows($"SELECT json_extract(payload, '$.' || (SELECT key FROM json_each(payload) WHERE lower(key) = 'token')) FROM jobs WHERE batch_id = {id}"));
        Directory.CreateDirectory(f.Target);
        var part = Path.Combine(f.Target, $"~curio-{token}-0.part");
        await File.WriteAllTextAsync(part, "half", Ct);

        await CancelAsync(Find(panel, id)!);

        var batch = await FinishedAsync(panel, id);
        Assert.Equal(Strings.ExportCancelled, batch.Headline[0]);
        await JobsFixture.WaitAsync(() => !File.Exists(part), "the temporary file to go");
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 1, "the toast");
        Assert.Equal([F(Strings.ExportToastPausedTargetMissing, "Holiday"), Strings.ExportToastCancelledNone],
            f.Toasts.Shown.Select(t => t.Text));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_export_that_does_not_run_is_not_read_again_and_again(bool setAside)
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var now = 1_000L;
        var reads = 0;
        var panel = f.Panel();
        panel.Now = () => Interlocked.Read(ref now);
        panel.StoreStepForTests = (step, _) =>
        {
            if (step == "progress") Interlocked.Increment(ref reads);
        };
        if (setAside)
        {
            await SetAsideAsync(f, panel);
        }
        else
        {
            f.Host.Scheduler.Pause(ExportJob.JobType, JobScheduler.StoreErrorReason);
            var waiting = await f.ExportAsync();
            await JobsFixture.WaitAsync(() => Find(panel, waiting)?.StateText is not null, "the pause");
        }

        await Task.Delay(300, Ct);
        var before = Volatile.Read(ref reads);
        Interlocked.Add(ref now, 10_000);
        await Task.Delay(400, Ct);

        Assert.Equal(before, Volatile.Read(ref reads));
    }

    [Theory]
    [InlineData(null, 0, true)]
    [InlineData("state", 0, false)]
    [InlineData("state", 3, true)]
    public void Nothing_is_being_prepared_while_it_waits(string? state, int total, bool shown)
    {
        var batch = new ExportBatchViewModel(1, "/t", _ => Task.CompletedTask, _ => Task.CompletedTask, _ => Task.CompletedTask,
            _ => Task.CompletedTask)
        {
            Total = total,
        };
        var changed = new List<string?>();
        batch.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        batch.StateText = state;

        Assert.Equal(shown, batch.RunningText is not null);
        if (state is not null) Assert.Contains(nameof(ExportBatchViewModel.RunningText), changed);
    }

    [Fact]
    public async Task A_paused_export_says_why_itself_and_goes_on_when_resumed()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Host.Scheduler.Pause(ExportJob.JobType, JobScheduler.StoreErrorReason);
        var panel = f.Panel();
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => Find(panel, id)?.StateText == Strings.ExportPausedStoreError, "the pause");
        Assert.False(Find(panel, id)!.IsSetAside);
        Assert.Null(Find(panel, id)!.RunningText);

        f.Host.Scheduler.Resume(ExportJob.JobType);

        var batch = await FinishedAsync(panel, id);
        Assert.Null(batch.StateText);
    }

    [Theory]
    [InlineData(JobScheduler.StoreErrorReason, nameof(Strings.ExportPausedStoreError))]
    [InlineData("files_root_unavailable", nameof(Strings.ExportPausedFilesMissing))]
    public async Task Every_reason_of_a_pause_has_its_words(string reason, string key)
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Host.Scheduler.Pause(ExportJob.JobType, reason);
        var panel = f.Panel();
        var id = await f.ExportAsync();

        var expected = Strings.ResourceManager.GetString(key, Strings.Culture);
        await JobsFixture.WaitAsync(() => Find(panel, id)?.StateText == expected, "the pause text");
    }

    [Fact]
    public async Task An_export_of_a_folder_that_is_gone_says_so()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var start = await f.Host.ExportAsync(new ExportRequest(f.Target, null, 999, false, "{number}", false));

        var batch = await FinishedAsync(panel, start.BatchId!.Value);

        Assert.Equal([Strings.ExportFolderGone], batch.Headline);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        Assert.Equal(Strings.ExportFolderGone, Assert.Single(f.Toasts.Shown).Text);
    }

    [Fact]
    public async Task A_file_that_was_gone_before_the_export_started_is_named_as_such()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var id = await f.ExportAsync(f.Files[0], 9999);

        var batch = await FinishedAsync(panel, id);

        Assert.Equal((Strings.ExportGoneName, Strings.ExportReasonGone), (batch.Problems[0].Name, batch.Problems[0].Text));
    }

    [Fact]
    public async Task The_start_of_an_export_says_what_it_waits_for()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var request = new ExportRequest(f.Target, f.Files, null, false, "{number}", false);
        f.Space.HoldAt = 1;

        Assert.Equal(ExportWait.None, (await f.Host.ExportAsync(request)).Wait);
        Assert.Equal(ExportWait.Running, (await f.Host.ExportAsync(request)).Wait);
        f.Host.Scheduler.Pause(ExportJob.JobType, JobScheduler.StoreErrorReason);
        Assert.Equal(ExportWait.Database, (await f.Host.ExportAsync(request)).Wait);
        f.Host.Scheduler.Resume(ExportJob.JobType);
        f.Host.Scheduler.Pause(ExportJob.JobType, "files_root_unavailable");
        Assert.Equal(ExportWait.FilesFolder, (await f.Host.ExportAsync(request)).Wait);
        f.Space.Release.Set();
    }

    [Fact]
    public async Task A_finished_export_lists_only_what_happened_and_the_first_100_problems_in_words()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var rows = new List<(string?, string?, string?)>
        {
            (ExportJob.Exported, null, ExportJob.TextWritten),
            (ExportJob.Exported, null, ExportJob.TextWritten),
            (ExportJob.Exported, null, ExportJob.TextLeftAlone),
            (ExportJob.AlreadyThere, null, null),
            (ExportJob.Renamed, "4 (2).png", null),
            (ExportJob.Exported, null, ExportJob.TextFailed),
        };
        rows.AddRange(Enumerable.Repeat<(string?, string?, string?)>((ExportJob.Missing, null, null), 119));
        var panel = f.Panel();
        var id = await f.ExportedAsync([.. rows]);

        var batch = await FinishedAsync(panel, id);

        Assert.Equal(
            [
                F(Strings.ExportLineExported, 4), F(Strings.ExportLineAlreadyThere, 1), F(Strings.ExportLineRenamed, 1),
                F(Strings.ExportLineMissing, 119), F(Strings.ExportLineTextWrittenMany, 2), Strings.ExportLineTextLeftOne,
            ],
            batch.Headline);
        Assert.Equal(100, batch.Problems.Count);
        Assert.Equal(F(Strings.JobsProblemsHeader, 120), batch.ProblemsHeader);
        Assert.Equal(F(Strings.ExportMoreProblems, 20), batch.MoreProblems);
        Assert.Equal(("6.png", Strings.ExportReasonTextFailed), (batch.Problems[0].Name, batch.Problems[0].Text));
        Assert.Equal(("7.png", Strings.ExportReasonMissing), (batch.Problems[1].Name, batch.Problems[1].Text));
        Assert.False(batch.Problems[1].CanReview);
    }

    [Theory]
    [InlineData(ExportJob.Missing, null)]
    [InlineData(ExportJob.Damaged, null)]
    [InlineData(ExportJob.InTrash, null)]
    [InlineData(ExportJob.Gone, null)]
    [InlineData("text_failed", null)]
    [InlineData(ExportJob.Failed, ExportJob.OutsideTarget)]
    [InlineData(ExportJob.Failed, ExportJob.NotAFolder)]
    [InlineData(ExportJob.Failed, ExportJob.NameTaken)]
    [InlineData(ExportJob.Failed, ExportJob.BadName)]
    [InlineData(ExportJob.Failed, ExportJob.AccessDenied)]
    [InlineData(ExportJob.Failed, ExportJob.IoFailed)]
    [InlineData(ExportJob.Failed, ExportJob.TooLarge)]
    [InlineData(ExportJob.Failed, ExportPlanner.PathTooLong)]
    public void Every_failure_has_plain_words(string outcome, string? detail)
    {
        var words = ExportReportText.Reason(outcome, detail);

        Assert.NotEqual(Strings.ExportReasonOther, words);
        Assert.EndsWith(".", words, StringComparison.Ordinal);
        Assert.DoesNotContain("_", words, StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_toast_at_the_end_offers_the_folder()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var id = await f.ExportAsync();
        var batch = await FinishedAsync(panel, id);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        await Task.Delay(300, Ct);

        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(F(Strings.ExportToast, F(Strings.ExportLineExported, 2)), toast.Text);
        var action = Assert.Single(toast.Actions);
        Assert.Equal(Strings.ExportOpenFolder, action.Label);
        await action.Run();
        await batch.OpenFolderCommand.ExecuteAsync(null);
        Assert.Equal([f.Target, f.Target], f.Revealed);
    }

    [Fact]
    public async Task A_cancelled_export_says_how_many_were_finished()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Space.HoldAt = 2;
        var panel = f.Panel();
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => Find(panel, id) is { Done: 1 }, "the first file");

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)Find(panel, id)!.CancelCommand).ExecuteAsync(null);
        f.Space.Release.Set();
        var batch = await FinishedAsync(panel, id);

        Assert.Equal(Strings.ExportCancelled, batch.Headline[0]);
        Assert.Contains(F(Strings.ExportLineExported, 1), batch.Headline);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        Assert.Equal(Strings.ExportToastCancelledOne, Assert.Single(f.Toasts.Shown).Text);
    }

    // A tag group the pattern names was deleted before the names were planned.
    [Fact]
    public async Task An_export_whose_pattern_no_longer_works_says_so()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var start = await f.Host.ExportAsync(new ExportRequest(f.Target, f.Files, null, false, "{nope}", false));

        var batch = await FinishedAsync(panel, start.BatchId!.Value);

        Assert.Equal([Strings.ExportPatternGone], batch.Headline);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        Assert.Equal(Strings.ExportPatternGone, Assert.Single(f.Toasts.Shown).Text);
    }

    [Fact]
    public async Task A_failed_export_says_so_without_the_error_text()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        // Neither files nor a folder: a failure without a reason of its own.
        var start = await f.Host.ExportAsync(new ExportRequest(f.Target, null, null, false, "{number}", false));

        var batch = await FinishedAsync(panel, start.BatchId!.Value);

        Assert.Equal([Strings.ExportFailed], batch.Headline);
        await JobsFixture.WaitAsync(() => f.Toasts.Shown.Count > 0, "the toast");
        Assert.Equal(Strings.ExportFailed, Assert.Single(f.Toasts.Shown).Text);
    }

    [Fact]
    public async Task Dismissing_an_export_deletes_the_batch_and_its_rows()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel();
        var batch = await FinishedAsync(panel, await f.ExportAsync());
        Assert.Equal(["2"], f.Rows("SELECT count(*) FROM export_items"));

        await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)batch.DismissCommand).ExecuteAsync(null);

        Assert.Empty(panel.Batches);
        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM jobs WHERE type = 'export'"));
        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM export_items"));
    }

    [Fact]
    public async Task Clear_finished_takes_finished_imports_and_exports_and_leaves_running_ones()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var import = await f.Host.Jobs.NextBatchIdAsync();
        await f.Host.Scheduler.EnqueueAsync(ImportPipeline.JobType, JobsFixture.Payload("/nowhere/a.png"), batchId: import);
        var panel = f.Panel();
        await FinishedAsync(panel, await f.ExportAsync());
        await f.Host.Scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        f.Host.Scheduler.Pause(ExportJob.JobType, JobScheduler.StoreErrorReason);
        var waiting = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => panel.Batches.Count == 3 && panel.Batches.Count(b => b.Finished) == 2, "the three batches");
        Assert.True(panel.HasFinished);

        await panel.ClearFinishedCommand.ExecuteAsync(null);

        Assert.Equal([waiting], panel.Batches.Select(b => b.BatchId));
        Assert.False(panel.HasFinished);
        Assert.Equal([waiting.ToString(CultureInfo.InvariantCulture)], f.Rows("SELECT batch_id FROM jobs"));
    }

    [Fact]
    public async Task Imports_count_as_before_with_exports_in_the_list()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var release = new TaskCompletionSource();
        f.Space.HoldAt = 1;
        var panel = f.Panel();
        var progressed = 0;
        panel.Progressed += () => Interlocked.Increment(ref progressed);
        var finishedBatches = new List<long>();
        panel.BatchFinished += id => { lock (finishedBatches) finishedBatches.Add(id); };
        var export = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => Find(panel, export) is { Total: 2 }, "the export");
        Assert.Null(panel.ActivityText);
        var import = await f.Host.Jobs.NextBatchIdAsync();
        await using (await f.Host.Scheduler.HoldAsync(ImportPipeline.JobType, Ct))
        {
            await f.Host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType,
                [JobsFixture.Payload("/nowhere/a.png"), JobsFixture.Payload("/nowhere/b.png")], batchId: import);
            await JobsFixture.WaitAsync(() => panel.ActivityText == F(Strings.StatusImporting, 0, 2), "only the import's counts");
            Assert.Equal([import, export], panel.Batches.Select(b => b.BatchId));
        }

        await JobsFixture.WaitAsync(() => panel.Batches.Single(b => b.BatchId == import).Finished, "the import");
        var batch = panel.Batches.Single(b => b.BatchId == import);
        Assert.IsNotType<ExportBatchViewModel>(batch);
        Assert.NotNull(batch.Report);
        Assert.Null(panel.ActivityText);
        f.Space.Release.Set();
        await FinishedAsync(panel, export);
        lock (finishedBatches) Assert.Equal([import], finishedBatches);
    }

    [AvaloniaFact]
    public async Task Jobs_export_snapshot()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        var panel = f.Panel(AvaloniaUiDispatcher.Instance);
        var finished = await f.ExportedAsync(
            (ExportJob.Exported, null, ExportJob.TextWritten), (ExportJob.Damaged, null, null),
            (ExportJob.Failed, ExportJob.NameTaken, null));
        await f.Host.Scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        f.Space.Bytes = 0;
        var paused = await f.ExportAsync();
        await f.Host.Scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        foreach (var (name, variant) in new[] { ("jobs-export", ThemeVariant.Dark), ("jobs-export-light", ThemeVariant.Light) })
        {
            var window = new Window { Width = 320, Height = 640, RequestedThemeVariant = variant, Content = new JobsPanel { DataContext = panel } };
            window.Show();
            try
            {
                await PumpAsync(() => Find(panel, finished) is { Finished: true } && Find(panel, paused) is { StateText: not null });
                Find(panel, finished)!.IsExpanded = true;
                await PumpAsync(() => Texts(window).Contains("2.png"));
                var texts = Texts(window);
                Assert.Contains(F(Strings.ExportLineDamaged, 1), texts);
                Assert.Contains(Strings.ExportPausedDiskFull, texts);
                Assert.Contains(F(Strings.ExportRunning, 0, 2), texts);
                Assert.Contains("Holiday", texts);
                var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).Select(b => b.Content);
                Assert.Contains(Strings.ExportContinue, buttons);
                Assert.Contains(Strings.CommonCancel, buttons);
                var frame = Snapshots.Capture(window, name);
                Assert.True(Snapshots.DistinctColors(frame) >= 3);
            }
            finally
            {
                window.Close();
            }
        }
    }

    private static List<string?> Texts(Window window) =>
        [.. window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text)];

    private static async Task PumpAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, Ct);
        }

        Assert.Fail("timed out");
    }
}
