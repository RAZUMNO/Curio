using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Views;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Thumbs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// A library with three stored files, one of them trashed and imported again (so it waits in Import review), whose files
/// folder was then moved away by hand (ts-ahp.15).
/// </summary>
internal sealed class UnpluggedFixture : IAsyncDisposable
{
    private readonly TempDir _tmp = new();
    private LibraryHost? _host;

    public HostFixture Fixture { get; } = new();

    public FakeDialogService Dialogs { get; } = new();

    public FakeToastService Toasts { get; } = new();

    public ShellViewModel Shell { get; private set; } = null!;

    public PlatformServices Platform { get; private set; } = null!;

    public string Away => Path.Combine(Fixture.Tmp.Path, "moved-by-hand");

    public string FilesRoot => Fixture.FilesRoot;

    public LibraryPageViewModel Page => (LibraryPageViewModel)Shell.CurrentPage!;

    public LibraryHost Host => _host ?? Page.Host!;

    public long Trashed { get; private set; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static async Task<UnpluggedFixture> CreateAsync(BlockingStore? store = null)
    {
        var f = new UnpluggedFixture();
        f.Platform = f.Fixture.Platform(store);
        await using (var host = await f.Fixture.OpenAsync(create: true))
        {
            for (var i = 0; i < 3; i++)
            {
                var id = (await host.Pipeline.ImportAsync(new ImportRequest(await f.SourceAsync($"{i}.txt", "file " + i), $"{i}.txt", false), Ct)).FileId!.Value;
                if (i == 2) f.Trashed = id;
            }

            await host.Trash.TrashAsync(f.Trashed);
            var again = await host.Pipeline.ImportAsync(new ImportRequest(await f.SourceAsync("again.txt", "file 2"), "again.txt", false), Ct);
            Assert.Equal(ImportOutcomeKind.HeldForReview, again.Kind);
        }

        Directory.Move(f.FilesRoot, f.Away);
        return f;
    }

    public async Task<string> SourceAsync(string name, string text)
    {
        var path = Path.Combine(_tmp.Path, name);
        await File.WriteAllTextAsync(path, text, Ct);
        return path;
    }

    public void PlugIn() => Directory.Move(Away, FilesRoot);

    public async Task<LibraryHost> OpenHostAsync(HostOptions? options = null) => _host = await Fixture.OpenAsync(options: options);

    public async Task OpenShellAsync()
    {
        Shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(_tmp.Path, "settings.json")), Platform, Dialogs, Toasts);
        Shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, Platform, p, ct, Fixture.Options());
        await Shell.OpenLibraryAsync(new HostOpenRequest(Fixture.Root, false));
    }

    public async Task<long> EnqueueImportAsync(string name)
    {
        var source = await SourceAsync(name, "new " + name);
        var payload = System.Text.Json.JsonSerializer.Serialize(new ImportJobPayload(source, name, false), JobJson.Default.ImportJobPayload);
        return await Host.Scheduler.EnqueueAsync(ImportPipeline.JobType, payload);
    }

    public BannerViewModel Banner => Shell.Banners.Single(b => b.Actions.Count == 3 && b.Actions[1].Label == Strings.BannerFilesRootLocate);

    public bool HasBanner => Shell.Banners.Any(b => b.Actions.Count == 3 && b.Actions[1].Label == Strings.BannerFilesRootLocate);

    public List<string> Rows(string sql) => Fixture.Rows(sql);

    public async ValueTask DisposeAsync()
    {
        if (Shell is not null)
        {
            await Shell.CloseLibraryAsync();
            Shell.Dispose();
        }

        if (_host is not null) await _host.DisposeAsync();
        Fixture.Dispose();
        _tmp.Dispose();
    }
}

public class FilesRootBannerTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    // ---- the host

    [AvaloniaFact]
    public void An_abandoned_target_that_could_not_be_listed_is_not_called_cleared_up() =>
        Assert.Equal(Format(Strings.BannerAbandonUnchecked, "there"), HostNoticeText.Abandoned("there", unreachable: false, kept: null));

    [AvaloniaFact]
    public async Task A_folder_lost_again_while_coming_back_stays_held()
    {
        using var store = new BlockingStore();
        await using var f = await UnpluggedFixture.CreateAsync(store);
        var target = Path.Combine(f.Fixture.Tmp.Path, "target");
        f.Fixture.Sql($"INSERT INTO settings(key, value) VALUES('files_root_move_pending', '{target}')");
        await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Fixture.Root, false), f.Platform, new RecordingProgress(), Ct,
            f.Fixture.Options());
        f.PlugIn();
        var copies = 0;
        store.BeforeRead = path =>
        {
            // The resumed move reads back the last of its four copies: the drive is swapped for an empty one.
            if (!path.Contains(".move-tmp", StringComparison.Ordinal) || ++copies != 4) return;
            Directory.Move(f.FilesRoot, f.Away);
            Directory.CreateDirectory(Path.Combine(f.FilesRoot, ".staging"));
            Directory.CreateDirectory(Path.Combine(f.FilesRoot, ".trash"));
        };

        var back = await host.RecheckFilesRootAsync(Ct);

        Assert.Equal(4, copies);
        Assert.False(back);
        Assert.False(host.Session.FilesRootAvailable);
        Assert.True(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.True(host.Scheduler.IsPaused(ThumbnailService.RebuildJobType));
    }

    [AvaloniaFact]
    public async Task Unreachable_root_pauses_imports_and_raises_notice()
    {
        await using var f = await UnpluggedFixture.CreateAsync();

        var host = await f.OpenHostAsync();

        Assert.False(host.Session.FilesRootAvailable);
        Assert.Contains(new FilesRootUnavailableNotice(f.FilesRoot), host.StartupNotices);
        Assert.True(host.Scheduler.IsPaused(ImportPipeline.JobType));
        var job = await f.EnqueueImportAsync("later.txt");
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(["queued"], f.Rows($"SELECT state FROM jobs WHERE id = {job}"));
        Assert.False(Directory.Exists(f.FilesRoot));
    }

    [AvaloniaFact]
    public async Task Recheck_resumes_when_reachable()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        var temp = Path.Combine(f.Away, ".staging", $"{Guid.NewGuid():N}.part");
        await File.WriteAllTextAsync(temp, "half a copy", Ct);
        var host = await f.OpenHostAsync();
        var job = await f.EnqueueImportAsync("later.txt");

        Assert.False(await host.RecheckFilesRootAsync(Ct));
        Assert.True(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.True(host.Scheduler.IsPaused(PreviewLoopJob.JobType));

        f.PlugIn();
        Assert.True(await host.RecheckFilesRootAsync(Ct));

        Assert.False(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.False(host.Scheduler.IsPaused(PreviewLoopJob.JobType));
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(["done"], f.Rows($"SELECT state FROM jobs WHERE id = {job}"));
        Assert.False(File.Exists(Path.Combine(f.FilesRoot, ".staging", Path.GetFileName(temp))), "staging was not repaired");
    }

    [AvaloniaFact]
    public async Task Maintenance_skips_file_steps_when_degraded()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        // A foreign folder stands where the drive was: a step that looked into it would report every file missing.
        Directory.CreateDirectory(Path.Combine(f.FilesRoot, ".trash"));
        f.Fixture.Clock.Advance(TimeSpan.FromDays(400));   // the trashed file is due for the purge
        var options = f.Fixture.Options() with
        {
            MaintenanceDelay = (span, ct) =>
                span == MaintenanceRunner.IdleDropInterval ? Task.Delay(System.Threading.Timeout.Infinite, ct) : Task.CompletedTask,
        };
        var host = await f.OpenHostAsync(options);

        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM findings"));
        Assert.Equal(["3"], f.Rows("SELECT count(*) FROM files"));
        Assert.Equal(["ok"], f.Rows("SELECT DISTINCT decode_state FROM files").Select(s => s == "unsupported" ? "ok" : s).ToList());
        Assert.NotEmpty(Directory.GetFiles(Path.Combine(f.Fixture.Root, "backups")));
        Assert.Equal([".trash"], Directory.EnumerateFileSystemEntries(f.FilesRoot).Select(Path.GetFileName));
    }

    [AvaloniaFact]
    public async Task Relocating_through_the_host_resumes_imports()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        var host = await f.OpenHostAsync();
        var job = await f.EnqueueImportAsync("later.txt");

        var report = await host.RelocateFilesRootAsync(f.Away, verifyAll: false, new Progress<double>(), Ct);

        Assert.Equal(RelocateResult.Switched, report.Result);
        Assert.True(host.Session.FilesRootAvailable);
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(["done"], f.Rows($"SELECT state FROM jobs WHERE id = {job}"));
    }

    // Once the switch is made the library comes back, whatever is cancelled after it (T21-2).
    [AvaloniaFact]
    public async Task A_cancel_after_the_switch_still_resumes_imports()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        var host = await f.OpenHostAsync();
        using var cancel = new CancellationTokenSource();
        var full = 0;
        var progress = new Then(value =>
        {
            if (value >= 1 && ++full == 2) cancel.Cancel();   // 1 once when everything was hashed, again after the switch
        });

        var report = await host.RelocateFilesRootAsync(f.Away, verifyAll: false, progress, cancel.Token);

        Assert.Equal(RelocateResult.Switched, report.Result);
        Assert.True(cancel.IsCancellationRequested);
        Assert.False(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.False(host.Scheduler.IsPaused(PreviewLoopJob.JobType));
    }

    // A drive pulled while the library is open (T21-a).
    [AvaloniaFact]
    public async Task A_files_folder_lost_while_open_pauses_and_says_so()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        f.PlugIn();
        var host = await f.OpenHostAsync();
        var notices = new List<HostNotice>();
        host.Notice += notices.Add;
        Directory.Move(f.FilesRoot, f.Away);
        Directory.CreateDirectory(Path.Combine(f.FilesRoot, ".trash"));
        f.Fixture.Clock.Advance(TimeSpan.FromDays(400));

        Assert.Equal(0, await host.Trash.PurgeAsync(Ct));

        Assert.False(host.Session.FilesRootAvailable);
        Assert.True(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.Contains(new FilesRootUnavailableNotice(f.FilesRoot), notices);
        Assert.Equal(["3"], f.Rows("SELECT count(*) FROM files"));
    }

    // Most files deleted outside the app: the recorded folder can be taken on the user's word (T21-b).
    [AvaloniaFact]
    public async Task Use_anyway_takes_the_recorded_folder_and_deletes_and_forgets_nothing()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        f.PlugIn();
        foreach (var file in Directory.GetFiles(f.FilesRoot, "*", SearchOption.AllDirectories)) File.Delete(file);
        foreach (var shard in Directory.GetDirectories(f.FilesRoot).Where(d => Path.GetFileName(d).Length == 2)) Directory.Delete(shard);
        var temp = Path.Combine(f.FilesRoot, ".staging", $"{Guid.NewGuid():N}.part");
        await File.WriteAllTextAsync(temp, "half a copy", Ct);
        f.Fixture.Clock.Advance(TimeSpan.FromDays(400));
        var host = await f.OpenHostAsync();
        Assert.False(host.Session.FilesRootAvailable);
        Assert.Equal((4, 4), await host.CountMissingFilesAsync(Ct));

        Assert.True(await host.UseFilesRootAnywayAsync(Ct));

        Assert.True(host.Session.FilesRootAvailable);
        Assert.False(host.Scheduler.IsPaused(ImportPipeline.JobType));
        Assert.True(File.Exists(temp), "nothing is deleted from staging on this attach");
        Assert.Equal(0, await host.Trash.PurgeAsync(Ct));
        Assert.Equal(["3"], f.Rows("SELECT count(*) FROM files"));

        await host.Check.RunStartupSlicesAsync(Ct);
        Assert.True(host.Session.FilesRootAvailable);
        Assert.Equal(["3"], f.Rows("SELECT count(*) FROM findings WHERE kind='missing' AND file_id IS NOT NULL"));
    }

    // Another library's mark: said so, and not to be taken on the user's word.
    [AvaloniaFact]
    public async Task Another_librarys_folder_is_said_so_and_cannot_be_used_anyway()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        f.PlugIn();
        await File.WriteAllTextAsync(Path.Combine(f.FilesRoot, ".curio-library"), $$"""{"library":"{{Guid.NewGuid():N}}"}""", Ct);

        await f.OpenShellAsync();

        var banner = f.Shell.Banners.Single(b => b.Text == Format(Strings.BannerFilesRootForeign, f.FilesRoot));
        Assert.Equal([Strings.BannerFilesRootRetry, Strings.BannerFilesRootLocate], banner.Actions.Select(a => a.Label));
    }

    [AvaloniaFact]
    public async Task Use_anyway_refuses_a_folder_that_cannot_be_reached()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        var host = await f.OpenHostAsync();

        Assert.Null(await host.CountMissingFilesAsync(Ct));
        Assert.False(await host.UseFilesRootAnywayAsync(Ct));

        Assert.False(host.Session.FilesRootAvailable);
        Assert.False(Directory.Exists(f.FilesRoot));
    }

    [AvaloniaFact]
    public async Task Banner_use_anyway_asks_with_the_number_of_missing_files()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        f.PlugIn();
        foreach (var file in Directory.GetFiles(f.FilesRoot, "*", SearchOption.AllDirectories)) File.Delete(file);
        foreach (var shard in Directory.GetDirectories(f.FilesRoot).Where(d => Path.GetFileName(d).Length == 2)) Directory.Delete(shard);
        await f.OpenShellAsync();
        f.Dialogs.ConfirmAnswer = false;

        await f.Banner.Actions[2].RunCommand.ExecuteAsync(null);

        Assert.Equal((Strings.ConfirmUseAnywayTitle, Format(Strings.ConfirmUseAnywayMessage, 4, 4, f.FilesRoot), Strings.ConfirmUseAnywayButton),
            f.Dialogs.Confirms[^1]);
        Assert.True(f.HasBanner);

        f.Dialogs.ConfirmAnswer = true;
        await f.Banner.Actions[2].RunCommand.ExecuteAsync(null);

        Assert.False(f.HasBanner);
        Assert.Equal(Strings.ToastFilesAnyway, f.Toasts.Shown[^1].Text);
    }

    [AvaloniaFact]
    public async Task Banner_use_anyway_says_when_the_folder_cannot_be_reached()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();

        await f.Banner.Actions[2].RunCommand.ExecuteAsync(null);

        Assert.Empty(f.Dialogs.Confirms);
        Assert.Equal(Format(Strings.ToastFilesAnywayUnreachable, f.FilesRoot), f.Toasts.Shown[^1].Text);
    }

    // With no file there is nothing to protect: "Try again" makes the folder again, an existing one is left alone (T21-c).
    [AvaloniaFact]
    public async Task Try_again_recreates_the_folder_of_an_empty_library()
    {
        using var fixture = new HostFixture();
        await fixture.CreateAndCloseAsync();
        Directory.Delete(fixture.FilesRoot, recursive: true);
        await using var host = await fixture.OpenAsync();
        Assert.False(host.Session.FilesRootAvailable);

        Assert.True(await host.RecheckFilesRootAsync(Ct));

        Assert.True(Directory.Exists(Path.Combine(fixture.FilesRoot, ".staging")));
    }

    [AvaloniaFact]
    public async Task Try_again_takes_over_no_existing_folder_for_an_empty_library()
    {
        using var fixture = new HostFixture();
        await fixture.CreateAndCloseAsync();
        Directory.Delete(fixture.FilesRoot, recursive: true);
        Directory.CreateDirectory(fixture.FilesRoot);
        await using var host = await fixture.OpenAsync();

        Assert.False(await host.RecheckFilesRootAsync(Ct));

        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.FilesRoot));
    }

    // The start-up check and purge were skipped while the folder was away: they run once it is back (T21-d).
    [AvaloniaFact]
    public async Task Coming_back_runs_the_skipped_startup_check_and_purge()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        f.Fixture.Clock.Advance(TimeSpan.FromDays(400));
        var options = f.Fixture.Options() with
        {
            MaintenanceDelay = (span, ct) =>
                span == MaintenanceRunner.IdleDropInterval ? Task.Delay(System.Threading.Timeout.Infinite, ct) : Task.CompletedTask,
        };
        var host = await f.OpenHostAsync(options);
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        Assert.Equal(["3"], f.Rows("SELECT count(*) FROM files"));
        var live = Directory.GetFiles(f.Away, "*.txt", SearchOption.AllDirectories).First(p => !p.Contains(".trash") && !p.Contains(".staging"));
        File.Delete(live);

        f.PlugIn();
        Assert.True(await host.RecheckFilesRootAsync(Ct));
        await host.Maintenance.WhenRunAgainFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Equal(["1"], f.Rows("SELECT count(*) FROM findings WHERE kind='missing'"));
        Assert.Equal(["2"], f.Rows("SELECT count(*) FROM files"));
    }

    // A-3: an abandon finished at open says what it came to; an unreachable target is tried again.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_abandoned_move_finished_at_open_says_so(bool reachable)
    {
        using var fixture = new HostFixture();
        await fixture.CreateAndCloseAsync();
        var drive = Path.Combine(fixture.Tmp.Path, "drive");
        var target = Path.Combine(drive, "files");
        if (reachable) Directory.CreateDirectory(Path.Combine(target, ".trash"));
        fixture.Sql($"INSERT INTO settings(key, value) VALUES('files_root_move_pending', '{target}'), ('files_root_move_abandon', '1')");
        if (reachable) fixture.MarkAsMoveTarget(target);

        await using var host = await fixture.OpenAsync();

        var notice = new MoveAbandonedNotice(target, !reachable, 0);
        Assert.Contains(notice, host.StartupNotices);
        Assert.Equal(Format(reachable ? Strings.BannerAbandonDone : Strings.BannerAbandonUnreachable, target), HostNoticeText.Text(notice));
        Assert.Equal(reachable ? null : target, host.Move.PendingTarget);
    }

    private sealed class Then(Action<double> then) : IProgress<double>
    {
        public void Report(double value) => then(value);
    }

    // ---- the banner

    [AvaloniaFact]
    public async Task Banner_try_again()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();
        var banner = f.Banner;
        Assert.Equal(Format(Strings.BannerFilesRoot, f.FilesRoot), banner.Text);
        Assert.Equal([Strings.BannerFilesRootRetry, Strings.BannerFilesRootLocate, Strings.BannerFilesRootAnyway], banner.Actions.Select(a => a.Label));
        Assert.False(banner.Dismissable);

        await banner.Actions[0].RunCommand.ExecuteAsync(null);
        Assert.True(f.HasBanner);
        Assert.Equal(Format(Strings.ToastFilesStillUnavailable, f.FilesRoot), f.Toasts.Shown[^1].Text);

        f.PlugIn();
        await f.Banner.Actions[0].RunCommand.ExecuteAsync(null);

        Assert.False(f.HasBanner);
        Assert.Equal(Strings.ToastFilesBack, f.Toasts.Shown[^1].Text);
        Assert.False(f.Host.Scheduler.IsPaused(ImportPipeline.JobType));
    }

    [AvaloniaFact]
    public async Task A_folders_cover_is_read_again_when_the_files_folder_is_back()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();
        var back = false;
        var reads = 0;
        f.Page.Covers!.Loader.Read = (_, _) =>
        {
            Interlocked.Increment(ref reads);
            return Task.FromResult<EncodedThumb?>(Volatile.Read(ref back) ? new EncodedThumb(FakeTileSource.Webp(32, 24), 32, 24) : null);
        };
        var art = (await f.Host.Folders.CreateAsync(null, "Art", Ct)).Folder!.Value;
        await f.Host.Folders.AddFilesAsync(art, [f.Trashed == 1 ? 2 : 1], null, Ct);
        // The rows come with a layout, which a shell without a window does not have.
        var tree = f.Page.Folders!;
        await UntilAsync(() => tree.Rows.Count == 1, "the folder");
        tree.ShowRows([.. tree.Rows]);
        await UntilAsync(() => Volatile.Read(ref reads) > 0 && tree.Rows[0].CoverFile is not null, "the first reading");
        Assert.Null(tree.Rows[0].Cover);

        Volatile.Write(ref back, true);
        f.PlugIn();
        await f.Banner.Actions[0].RunCommand.ExecuteAsync(null);

        await UntilAsync(() => tree.Rows[0].Cover is not null, "the cover");
    }

    private static async Task UntilAsync(Func<bool> condition, string what)
    {
        for (var i = 0; i < 3000 && !condition(); i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, Ct);
        }

        Assert.True(condition(), "Timed out waiting for " + what + ".");
    }

    [AvaloniaFact]
    public async Task Banner_locate_relocates()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();
        f.Dialogs.FolderAnswers.Enqueue(f.Away);
        string? said = null;
        f.Dialogs.RelocateDialog = async vm =>
        {
            await vm.StartCommand.ExecuteAsync(null);
            said = vm.ResultText;
        };

        await f.Banner.Actions[1].RunCommand.ExecuteAsync(null);

        Assert.Equal(Strings.RelocateSwitched, said);
        Assert.False(f.HasBanner);
        Assert.Equal(f.Away, f.Host.Session.Layout.FilesRoot);
        Assert.True(f.Host.Session.FilesRootAvailable);
        Assert.Contains(Strings.RelocatePickTitle, f.Dialogs.FolderTitles);
    }

    [AvaloniaFact]
    public async Task Banner_locate_says_what_is_wrong_with_the_folder()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        var copy = Path.Combine(f.Fixture.Tmp.Path, "half-copy");
        Directory.CreateDirectory(Path.Combine(copy, ".trash"));
        await f.OpenShellAsync();
        f.Dialogs.FolderAnswers.Enqueue(copy);
        string? said = null;
        f.Dialogs.RelocateDialog = async vm =>
        {
            await vm.StartCommand.ExecuteAsync(null);
            said = vm.ResultText;
        };

        await f.Banner.Actions[1].RunCommand.ExecuteAsync(null);

        // two stored or trashed files and the held copy
        Assert.Equal(Format(Strings.RelocateMissing, 4, 4), said);
        Assert.True(f.HasBanner);
        Assert.Equal(f.FilesRoot, f.Host.Session.Layout.FilesRoot);
    }

    [AvaloniaFact]
    public async Task Closing_cancels_and_awaits_a_relocation_and_nothing_changes()
    {
        using var store = new BlockingStore();
        await using var f = await UnpluggedFixture.CreateAsync(store);
        await f.OpenShellAsync();
        f.Dialogs.FolderAnswers.Enqueue(f.Away);
        var dialog = new TaskCompletionSource<RelocateViewModel>(TaskCreationOptions.RunContinuationsAsynchronously);
        var open = new TaskCompletionSource();
        f.Dialogs.RelocateDialog = vm =>
        {
            dialog.SetResult(vm);
            return open.Task;
        };
        var locating = f.Banner.Actions[1].RunCommand.ExecuteAsync(null);
        var vm = await dialog.Task.WaitAsync(Timeout, Ct);
        store.BlockOnRead = "moved-by-hand";
        var running = vm.StartCommand.ExecuteAsync(null);
        await store.Blocked.Task.WaitAsync(Timeout, Ct);

        var closing = f.Shell.CloseLibraryAsync();
        await Task.Delay(100, Ct);
        Assert.False(closing.IsCompleted, "the library closed under a running relocation");
        store.Release();
        await closing.WaitAsync(Timeout, Ct);
        await running;
        open.SetResult();
        await locating;

        Assert.Empty(f.Shell.Banners);
        Assert.DoesNotContain(f.Rows("SELECT value FROM settings WHERE key = 'files_root'"), v => v.Contains("moved-by-hand", StringComparison.Ordinal));
    }

    // ---- what needs the files refuses

    [AvaloniaFact]
    public async Task Actions_that_need_the_files_refuse_and_change_nothing()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();
        var page = f.Page;
        var grid = page.Grid!;
        var before = f.Rows("SELECT id || status FROM files");

        // Del
        await JobsFixture.WaitAsync(() => grid.Items.Count == 2, "the inbox");
        grid.Selection.Select(0);
        await grid.Commands.TrashSelectedAsync();
        Assert.Equal(Strings.ToastFilesUnavailable, f.Toasts.Shown[^1].Text);
        Assert.Equal(2, grid.Items.Count);

        // Restore
        page.Search!.View = Curio.Core.Search.LibraryView.Trash;
        await JobsFixture.WaitAsync(() => grid.IsTrashView && grid.Items.Count == 1, "the Trash");
        grid.Selection.Select(0);
        var shown = f.Toasts.Shown.Count;
        await grid.Commands.RestoreSelectedAsync();
        Assert.Equal(shown + 1, f.Toasts.Shown.Count);
        Assert.Equal(Strings.ToastFilesUnavailable, f.Toasts.Shown[^1].Text);

        // Import review
        var review = page.Review!;
        await review.RefreshAsync();
        var held = long.Parse(f.Rows("SELECT id FROM import_review").Single(), CultureInfo.InvariantCulture);
        shown = f.Toasts.Shown.Count;
        await review.RestoreAsync([held]);
        await review.DiscardAsync([held]);
        Assert.Equal(shown + 2, f.Toasts.Shown.Count);
        Assert.Equal(Strings.ToastFilesUnavailable, f.Toasts.Shown[^1].Text);

        // Check library
        await page.CheckPanel!.CheckCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ToastFilesUnavailable, page.CheckPanel.StatusText);

        // Show in folder: it would open some folder above the missing one
        var revealed = new List<string>();
        page.CheckPanel.Reveal = revealed.Add;
        shown = f.Toasts.Shown.Count;
        await page.CheckPanel.ShowInFolderCommand.ExecuteAsync(new FindingViewModel("a", "b", "c", Path.Combine(f.FilesRoot, "ab", "a.txt")));
        Assert.Empty(revealed);
        Assert.Equal(shown + 1, f.Toasts.Shown.Count);
        Assert.Equal(Strings.ToastFilesUnavailable, f.Toasts.Shown[^1].Text);

        // Settings: move and rebuild
        var settings = new SettingsViewModel(f.Host, page.Ui);
        await settings.SettledAsync();
        await settings.MoveFilesRootCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ToastFilesUnavailable, settings.StatusText);
        Assert.Empty(f.Dialogs.FolderTitles);
        await settings.RebuildThumbnailsCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ToastFilesUnavailable, settings.StatusText);
        await settings.CloseAsync();

        Assert.Equal(before, f.Rows("SELECT id || status FROM files"));
        Assert.Equal(["1"], f.Rows("SELECT count(*) FROM import_review"));
        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM jobs WHERE type = 'thumbs_rebuild'"));
        Assert.False(Directory.Exists(f.FilesRoot));
    }

    [AvaloniaFact]
    public async Task Snapshots_of_the_banner_and_the_locate_window()
    {
        await using var f = await UnpluggedFixture.CreateAsync();
        await f.OpenShellAsync();
        var window = new MainWindow { DataContext = f.Shell };
        window.Show();
        await JobsFixture.WaitAsync(() => f.Page.Grid!.Items.Count == 2, "the inbox");
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(window, "files-root-banner");

        var vm = new RelocateViewModel(f.Away, (_, _, _, _) => Task.FromResult(new RelocateReport(RelocateResult.MissingFiles, 4000, 12, 1)),
            () => false, ImmediateUiDispatcher.Instance);
        var dialog = new RelocateDialog { DataContext = vm };
        dialog.Show();
        await vm.StartCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        var frame = Snapshots.Capture(dialog, "files-root-locate");
        Assert.True(Snapshots.DistinctColors(frame) >= 3);
        dialog.Close();
        // The library first: closing the window starts its own close, which the fixture could not wait for.
        await f.Shell.CloseLibraryAsync();
        window.Close();
    }

    // ---- forget the old files folder

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Forgetting_the_old_folder_is_offered_only_while_a_cleanup_is_pending(bool fromSettings)
    {
        await using var f = await CheckFixture.CreateAsync();
        var dialogs = (FakeDialogService)f.Ui.Dialogs;
        var panel = fromSettings ? null : await f.PanelAsync();
        var without = new SettingsViewModel(f.Host, f.Ui);
        await without.SettledAsync();
        Assert.False(fromSettings ? without.CanForgetOldFolder : panel!.CanForgetOldFolder);
        await without.CloseAsync();

        var old = Path.Combine(f.Tmp, "old-files");   // deleted by the user already
        await f.SqlAsync($"INSERT INTO settings(key, value) VALUES ('files_root_move_cleanup', '{old}')");
        await f.SqlAsync($"INSERT INTO findings(kind, detail, found_at) VALUES ('move_leftovers', '{old}', 1)");
        var settings = new SettingsViewModel(f.Host, f.Ui);
        await settings.SettledAsync();
        if (panel is not null) await panel.RefreshAsync();
        Assert.True(fromSettings ? settings.CanForgetOldFolder : panel!.CanForgetOldFolder);
        var forget = fromSettings ? settings.ForgetOldFolderCommand : panel!.ForgetOldFolderCommand;

        dialogs.ConfirmAnswer = false;
        await forget.ExecuteAsync(null);
        Assert.NotNull(f.Host.Move.PendingCleanupRoot);
        dialogs.ConfirmAnswer = true;
        await forget.ExecuteAsync(null);

        Assert.Equal(Strings.ForgetOldFolderMessage, dialogs.Confirms[^1].Message);
        Assert.Null(f.Host.Move.PendingCleanupRoot);
        Assert.False(fromSettings ? settings.CanForgetOldFolder : panel!.CanForgetOldFolder);
        if (panel is not null) Assert.Equal(0, panel.Count);
        await settings.CloseAsync();
    }
}
