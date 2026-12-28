using Avalonia.Headless.XUnit;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Maintenance;
using Xunit;

namespace Curio.App.Tests;

public class MoveFilesRootViewModelTests
{
    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    /// <summary>A shell with a library that has one file in its files root.</summary>
    private sealed class ShellFixture : IAsyncDisposable
    {
        private readonly HostFixture _host = new();

        public BlockingStore Store { get; } = new();

        public FakeDialogService Dialogs { get; } = new();

        public FakeToastService Toasts { get; } = new();

        public ShellViewModel Shell { get; private set; } = null!;

        public LibraryPageViewModel Page => (LibraryPageViewModel)Shell.CurrentPage!;

        public string Tmp => _host.Tmp.Path;

        public string Target => Path.Combine(_host.Tmp.Path, "new-files");

        public string Source => Path.Combine(_host.FilesRoot, "ab", "stray.bin");

        public FakeSyncDetector Sync => _host.Sync;

        public static async Task<ShellFixture> CreateAsync()
        {
            var f = new ShellFixture();
            await f._host.CreateAndCloseAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(f.Source)!);
            await File.WriteAllTextAsync(f.Source, "bytes", TestContext.Current.CancellationToken);
            var platform = f._host.Platform(f.Store);
            f.Shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(f.Tmp, "settings.json")), platform, f.Dialogs, f.Toasts);
            f.Shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, platform, p, ct, f._host.Options());
            await f.Shell.OpenLibraryAsync(new HostOpenRequest(f._host.Root, false));
            return f;
        }

        public async ValueTask DisposeAsync()
        {
            Store.Release();
            await Shell.CloseLibraryAsync();
            Shell.Dispose();
            Store.Dispose();
            _host.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Confirm_then_move_succeeds()
    {
        await using var f = await ShellFixture.CreateAsync();
        f.Sync.Hits[f.Target] = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        f.Dialogs.FolderAnswers.Enqueue(f.Target);
        string? shown = null;
        f.Dialogs.SettingsDialog = async vm =>
        {
            await vm.MoveFilesRootCommand.ExecuteAsync(null);
            shown = vm.FilesRoot;
        };

        await f.Page.OpenSettingsCommand.ExecuteAsync(null);

        var confirm = Assert.Single(f.Dialogs.Confirms);
        Assert.Equal((Strings.SettingsMoveConfirmTitle, Strings.SettingsMoveConfirmMessage, Strings.SettingsMoveConfirmButton), confirm);
        var move = Assert.Single(f.Dialogs.MoveDialogs);
        Assert.Equal(Strings.ToastMoveResumed, move.ResultText);
        Assert.False(move.IsRunning);
        Assert.Equal(1, move.Progress);
        Assert.Equal(f.Target, shown);
        Assert.Equal(f.Target, f.Page.Host!.Session.Layout.FilesRoot);
        Assert.True(File.Exists(Path.Combine(f.Target, "ab", "stray.bin")));
        Assert.False(File.Exists(f.Source));
        await JobsFixture.WaitAsync(() => f.Shell.Banners.Any(b => b.Text == F(Strings.BannerSyncFilesRootClient, "Dropbox")),
            "the sync banner of the new folder");
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Declined_or_cancelled_picker_moves_nothing(bool picked)
    {
        await using var f = await ShellFixture.CreateAsync();
        if (picked) f.Dialogs.FolderAnswers.Enqueue(f.Target);
        f.Dialogs.ConfirmAnswer = false;
        f.Dialogs.SettingsDialog = vm => vm.MoveFilesRootCommand.ExecuteAsync(null);

        await f.Page.OpenSettingsCommand.ExecuteAsync(null);

        Assert.Equal(picked ? 1 : 0, f.Dialogs.Confirms.Count);
        Assert.Empty(f.Dialogs.MoveDialogs);
        Assert.Null(f.Page.Host!.Move.PendingTarget);
    }

    [AvaloniaFact]
    public async Task Cancel_during_move()
    {
        await using var f = await ShellFixture.CreateAsync();
        var root = f.Page.Host!.Session.Layout.FilesRoot;
        f.Dialogs.FolderAnswers.Enqueue(f.Target);
        f.Store.BlockOnRead = "stray.bin";
        f.Dialogs.MoveDialog = async vm =>
        {
            await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.True(vm.IsRunning);
            vm.CancelCommand.Execute(null);
            f.Store.Release();
            await vm.Done;
        };
        f.Dialogs.SettingsDialog = vm => vm.MoveFilesRootCommand.ExecuteAsync(null);

        await f.Page.OpenSettingsCommand.ExecuteAsync(null);

        Assert.Equal(Strings.MoveCancelledPending, Assert.Single(f.Dialogs.MoveDialogs).ResultText);
        Assert.Equal(root, f.Page.Host!.Session.Layout.FilesRoot);
        Assert.Equal(f.Target, f.Page.Host.Move.PendingTarget);
        var banner = Assert.Single(f.Shell.Banners, b => b.Actions.Count == 2);
        Assert.Equal(F(Strings.BannerMovePending, Strings.MoveCancelledReason), banner.Text);

        // Continuing from the banner finishes the move and takes the banner away; a later cancel brings one again.
        await banner.Actions[0].RunCommand.ExecuteAsync(null);
        Assert.Equal(f.Target, f.Page.Host.Session.Layout.FilesRoot);
        Assert.DoesNotContain(f.Shell.Banners, b => b.Actions.Count == 2);
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Closing_waits_for_a_move_from_the_settings_and_closes_its_windows(bool window)
    {
        await using var f = await ShellFixture.CreateAsync();
        f.Dialogs.FolderAnswers.Enqueue(f.Target);
        f.Store.BlockOnRead = "stray.bin";
        SettingsViewModel? settings = null;
        var closeRequests = 0;
        var moveCloseRequests = 0;
        var dismissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Dialogs.MoveDialog = async vm =>
        {
            vm.CloseRequested += () => moveCloseRequests++;
            await vm.Done;
        };
        f.Dialogs.SettingsDialog = async vm =>
        {
            settings = vm;
            vm.CloseRequested += () =>
            {
                closeRequests++;
                dismissed.TrySetResult();
            };
            var move = vm.MoveFilesRootCommand.ExecuteAsync(null);
            await dismissed.Task;
        };
        var open = f.Page.OpenSettingsCommand.ExecuteAsync(null);
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        var closing = window ? f.Shell.RequestCloseAsync() : f.Shell.CloseLibraryAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted, "the library closed under a running move");

        f.Store.Release();
        await closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await open.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var calls = f.Store.Calls;
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(calls, f.Store.Calls);
        Assert.Equal((1, 1), (closeRequests, moveCloseRequests));
        Assert.Empty(f.Shell.Banners);
        Assert.True(File.Exists(f.Source));
        Assert.False(settings!.MoveFilesRootCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_second_move_while_one_runs_is_not_started()
    {
        await using var f = await ShellFixture.CreateAsync();
        var host = f.Page.Host!;
        f.Store.BlockOnRead = "stray.bin";
        var token = TestContext.Current.CancellationToken;
        var first = f.Shell.StartMove(host, f.Target, new NoMoveProgress(), token);
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
        var vm = new MoveFilesRootViewModel(host, Path.Combine(f.Tmp, "other"), f.Shell.StartMove, ImmediateUiDispatcher.Instance);

        await vm.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Strings.MoveAlreadyRunning, vm.ResultText);
        f.Store.Release();
        Assert.Equal(MoveOutcome.Moved, (await first!).Outcome);
    }

    [AvaloniaFact]
    public async Task A_move_that_waits_for_an_export_says_so()
    {
        await using var f = await ExportPanelFixture.OpenAsync();
        f.Space.HoldAt = 1;
        var panel = f.Panel();
        var id = await f.ExportAsync();
        await JobsFixture.WaitAsync(() => panel.Batches.Any(b => b.BatchId == id && b.Total == 2), "the export to run");
        var target = Path.Combine(Path.GetDirectoryName(f.Target)!, "new-files");
        var vm = new MoveFilesRootViewModel(f.Host, target, (h, t, p, ct) => Task.Run(() => h.Move.RunAsync(t, p, ct), ct),
            ImmediateUiDispatcher.Instance);
        Assert.Null(vm.WaitingText);

        var run = vm.RunAsync(TestContext.Current.CancellationToken);
        await JobsFixture.WaitAsync(() => vm.WaitingText == Strings.MoveWaitingForExport, "the move to say it waits");
        f.Space.Release.Set();
        await run.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Null(vm.WaitingText);
        Assert.Equal(Strings.ToastMoveResumed, vm.ResultText);
    }

    [AvaloniaFact]
    public async Task Refused_target_shows_reason()
    {
        await using var f = await ShellFixture.CreateAsync();
        var host = f.Page.Host!;
        var vm = new MoveFilesRootViewModel(host, Path.Combine(host.Session.Layout.FilesRoot, "inside"), f.Shell.StartMove,
            ImmediateUiDispatcher.Instance);

        await vm.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(F(Strings.MoveFailed, Strings.MoveErrorNested), vm.ResultText);
        Assert.Null(host.Move.PendingTarget);
        Assert.DoesNotContain(f.Shell.Banners, b => b.Actions.Count == 2);
    }

    public static TheoryData<string> MoveKeys => ShellMoveTests.MoveKeys;

    [AvaloniaTheory]
    [MemberData(nameof(MoveKeys))]
    public void Every_move_key_has_text(string key)
    {
        var text = MoveFilesRootViewModel.FailureText(new ArgumentException(key, "newRoot").Message);

        Assert.Equal(F(Strings.MoveFailed, MoveErrorText.For(key)), text);
        Assert.NotEqual(F(Strings.MoveFailed, Strings.MoveErrorOther), text);
        Assert.DoesNotContain("move_files_root", text, StringComparison.Ordinal);
    }

    private sealed class NoMoveProgress : IProgress<double>
    {
        public void Report(double value) { }
    }
}
