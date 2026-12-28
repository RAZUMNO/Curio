using Avalonia.Headless.XUnit;
using Curio.Data.Thumbs;
using System.Collections.Concurrent;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Tests;
using Curio.Media.Files;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A real store that records every call and can hold the first read of a path until the test lets it go.</summary>
internal sealed class BlockingStore : IFileStore, IDisposable
{
    private readonly FileStore _inner = new();
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly ManualResetEventSlim _go = new();

    public string? BlockOnRead { get; set; }

    /// <summary>Runs with the path before each <see cref="OpenRead"/>.</summary>
    public Action<string>? BeforeRead { get; set; }

    /// <summary>Runs with the folder before each <see cref="Enumerate"/>.</summary>
    public Action<string>? BeforeList { get; set; }

    /// <summary>Runs with the path before each <see cref="Delete"/>.</summary>
    public Action<string>? BeforeDelete { get; set; }

    /// <summary>Runs with the source path before each <see cref="MoveAtomic"/> (it may throw).</summary>
    public Action<string>? BeforeMove { get; set; }

    public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>True on the thread and for the time of a call whose stack a move must not run on.</summary>
    public ThreadLocal<bool> Calling { get; } = new();

    public bool BlockedInline { get; private set; }

    public int Calls => _calls.Count;

    public void Release() => _go.Set();

    public Stream OpenRead(string path)
    {
        Record("read " + path);
        BeforeRead?.Invoke(path);
        if (BlockOnRead is { } part && path.Contains(part, StringComparison.Ordinal))
        {
            BlockOnRead = null;
            BlockedInline = Calling.Value;
            Blocked.TrySetResult();
            _go.Wait(TimeSpan.FromSeconds(30));
        }

        return _inner.OpenRead(path);
    }

    public Stream CreateNew(string path) { Record("create " + path); return _inner.CreateNew(path); }
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) { Record("move " + to); BeforeMove?.Invoke(from); _inner.MoveAtomic(from, to); }
    public void Delete(string path) { Record("delete " + path); BeforeDelete?.Invoke(path); _inner.Delete(path); }
    public bool Exists(string path) { Record("exists " + path); return _inner.Exists(path); }
    public FileStat? Stat(string path) { Record("stat " + path); return _inner.Stat(path); }
    public IEnumerable<FileStat> Enumerate(string directory) { Record("list " + directory); BeforeList?.Invoke(directory); return _inner.Enumerate(directory); }
    public IEnumerable<string> EnumerateEntries(string directory) { Record("list " + directory); return _inner.EnumerateEntries(directory); }
    public bool IsLink(string path) => _inner.IsLink(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    public void Dispose()
    {
        _go.Dispose();
        Calling.Dispose();
    }

    private void Record(string call) => _calls.Enqueue(call);
}

public class ShellMoveTests
{
    /// <summary>A library with one file in its files root and, once it is open, an unfinished move of it to <see cref="Target"/>.</summary>
    private sealed class MoveFixture : IAsyncDisposable
    {
        private readonly HostFixture _host = new();
        private readonly TempDir _tmp = new();

        public BlockingStore Store { get; } = new();

        public FakeDialogService Dialogs { get; } = new();

        public ToastService Toasts { get; } = new(ImmediateUiDispatcher.Instance);

        public ShellViewModel Shell { get; private set; } = null!;

        public string Target => Path.Combine(_host.Tmp.Path, "new-files");

        public string OtherRoot => Path.Combine(_host.Tmp.Path, "other-lib");

        public string Source => Path.Combine(_host.FilesRoot, "ab", "stray.bin");

        public LibraryHost Host => ((LibraryPageViewModel)Shell.CurrentPage!).Host!;

        public BannerViewModel Banner => Shell.Banners.Single(b => b.Actions.Count == 2);

        public async Task OpenAsync()
        {
            await _host.CreateAndCloseAsync();
            Directory.CreateDirectory(Path.GetDirectoryName(Source)!);
            await File.WriteAllTextAsync(Source, "bytes", TestContext.Current.CancellationToken);
            var platform = _host.Platform(Store);
            Shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(_tmp.Path, "settings.json")), platform, Dialogs, Toasts);
            Shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, platform, p, ct, _host.Options());
            await Shell.OpenLibraryAsync(new HostOpenRequest(_host.Root, false));
            await Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO settings(key, value) VALUES ('files_root_move_pending', $t)";
                cmd.Parameters.AddWithValue("$t", Target);
                return cmd.ExecuteNonQuery();
            }, TestContext.Current.CancellationToken);
            _host.MarkAsMoveTarget(Target);
            Shell.AddBanner(new MovePendingNotice(Target, MoveFilesRoot.UnreachableRoot));
        }

        public List<string> Setting(string key) => _host.Rows($"SELECT value FROM settings WHERE key = '{key}'");

        public async Task<LibraryHost> ReopenAsync() => await _host.OpenAsync();

        public async ValueTask DisposeAsync()
        {
            Store.Release();
            await Shell.CloseLibraryAsync();
            Shell.Dispose();
            Toasts.Dispose();
            Store.Dispose();
            _host.Dispose();
            _tmp.Dispose();
        }
    }

    [AvaloniaTheory]
    [InlineData(0)]   // Try again
    [InlineData(1)]   // Abandon the move
    public async Task Closing_waits_for_the_move_and_no_file_is_touched_afterwards(int action)
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();
        if (action == 1)
        {
            // The abandon compares the target's copy with the original: give it one to read.
            Directory.CreateDirectory(Path.Combine(f.Target, "ab"));
            File.Copy(f.Source, Path.Combine(f.Target, "ab", "stray.bin"));
        }

        f.Store.BlockOnRead = "stray.bin";

        var running = f.Banner.Actions[action].RunCommand.ExecuteAsync(null);
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var closing = f.Shell.CloseLibraryAsync();
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(closing.IsCompleted, "the library closed under a running move");

        f.Store.Release();
        await closing.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var calls = f.Store.Calls;
        await running;
        await Task.Delay(100, TestContext.Current.CancellationToken);

        Assert.Equal(calls, f.Store.Calls);
        Assert.True(File.Exists(f.Source));
        Assert.Empty(f.Shell.Banners);
        Assert.Null(f.Toasts.Current);
        Assert.IsType<StartPageViewModel>(f.Shell.CurrentPage);
    }

    [AvaloniaFact]
    public async Task An_abandon_cut_short_by_closing_is_finished_at_the_next_open_not_the_move()
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();
        Directory.CreateDirectory(Path.Combine(f.Target, "ab"));
        File.Copy(f.Source, Path.Combine(f.Target, "ab", "stray.bin"));
        f.Store.BlockOnRead = "stray.bin";
        var running = f.Banner.Actions[1].RunCommand.ExecuteAsync(null);
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        var closing = f.Shell.CloseLibraryAsync();
        f.Store.Release();
        await closing;
        await running;

        await using (var host = await f.ReopenAsync())
        {
            Assert.Null(host.Move.PendingTarget);
            Assert.NotEqual(f.Target, host.Session.Layout.FilesRoot);
        }

        Assert.True(File.Exists(f.Source));
        Assert.False(File.Exists(Path.Combine(f.Target, "ab", "stray.bin")));
    }

    [AvaloniaFact]
    public async Task A_move_runs_off_the_calling_thread_and_one_at_a_time()
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();
        f.Store.BlockOnRead = "stray.bin";

        f.Store.Calling.Value = true;
        var first = f.Banner.Actions[0].RunCommand.ExecuteAsync(null);
        f.Store.Calling.Value = false;
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(f.Store.BlockedInline, "the move ran on the UI thread");
        var banner = f.Banner;
        await banner.Actions[1].RunCommand.ExecuteAsync(null).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Single(f.Dialogs.Confirms);   // asked, and refused: a move runs already
        var refused = f.Toasts.Current!;
        Assert.Equal(Strings.RelocateBusy, refused.Text);   // and says so (A-1)
        f.Toasts.Close(refused);

        f.Store.Release();
        await first;

        Assert.Equal(Strings.ToastMoveResumed, f.Toasts.Current!.Text);
        Assert.DoesNotContain(banner, f.Shell.Banners);
        Assert.Equal(f.Target, f.Host.Session.Layout.FilesRoot);
    }

    [AvaloniaFact]
    public async Task Closing_the_library_leaves_none_of_its_toasts()
    {
        using var host = new HostFixture();
        using var tmp = new TempDir();
        using var toasts = new ToastService(ImmediateUiDispatcher.Instance);
        var dialogs = new FakeDialogService { ImportAnswer = true };
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), host.Platform(), dialogs, toasts);
        await shell.OpenLibraryAsync(new HostOpenRequest(host.Root, true));
        var page = (LibraryPageViewModel)shell.CurrentPage!;
        var picture = Path.Combine(tmp.Path, "a.png");
        await File.WriteAllTextAsync(picture, "not really", TestContext.Current.CancellationToken);
        await page.Import!.ImportPathsAsync([picture]);
        await JobsFixture.WaitAsync(() => toasts.Current is { IsReport: true }, "the report toast");
        page.Ui.Toasts.Show(new ToastMessage("an offer", [new ToastAction("Undo", () => Task.CompletedTask)]));
        Assert.Equal("an offer", toasts.Current!.Text);   // over the report

        await shell.CloseLibraryAsync();

        Assert.Null(toasts.Current);
        page.Ui.Toasts.Show(new ToastMessage("late", []));
        Assert.Null(toasts.Current);
    }

    public static TheoryData<string> MoveKeys =>
    [
        .. typeof(MoveFilesRoot).GetFields()
            .Where(f => f is { IsLiteral: true } && f.GetRawConstantValue() is string v && v.StartsWith("move_files_root.", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!),
    ];

    [AvaloniaTheory]
    [MemberData(nameof(MoveKeys))]
    public void Every_move_key_has_its_own_sentence(string key)
    {
        var text = MoveErrorText.For(new ArgumentException(key, "newRoot").Message);

        Assert.Equal(MoveErrorText.For(key), text);
        Assert.DoesNotContain("move_files_root", text, StringComparison.Ordinal);
        Assert.DoesNotContain("newRoot", text, StringComparison.Ordinal);
        Assert.NotEqual(Strings.MoveErrorOther, text);
        Assert.Equal(MoveKeys.Count, MoveKeys.Select(k => MoveErrorText.For(k.Data)).Distinct().Count());
        var banner = HostNoticeText.Text(new MovePendingNotice("x", key));
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.BannerMovePending, text), banner);
    }

    [AvaloniaFact]
    public void The_unreachable_sentence_says_to_reconnect_the_drive()
    {
        Assert.Contains("Reconnect the drive", MoveErrorText.For(MoveFilesRoot.UnreachableRoot), StringComparison.Ordinal);
        Assert.Equal(Strings.MoveErrorOther, MoveErrorText.For("move_files_root.something_new"));
        Assert.Equal("The disk is full.", MoveErrorText.For("The disk is full."));
    }

    // A-4: closing the window while one library is let go for the next: the next one's opening page says "Closing" too.
    [AvaloniaFact]
    public async Task A_close_while_opening_another_library_still_says_closing()
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();
        f.Store.BlockOnRead = "stray.bin";
        var move = f.Banner.Actions[0].RunCommand.ExecuteAsync(null);   // the close has to wait for it
        await f.Store.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        string? stage = null;
        f.Shell.PropertyChanged += (_, e) =>
        {
            if (f.Shell.CurrentPage is OpeningPageViewModel opening) stage ??= opening.StageText;
        };

        var opening2 = f.Shell.OpenLibraryAsync(new HostOpenRequest(f.OtherRoot, true));
        var closing = f.Shell.RequestCloseAsync();
        f.Store.Release();
        Assert.True(await closing.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        await opening2;
        await move;

        Assert.Equal(Strings.StatusClosing, stage);
    }

    // T20-c: closing the main window with unsaved settings asks what closing the settings window asks.
    [AvaloniaFact]
    public async Task Closing_the_window_with_unsaved_settings_asks()
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();
        var page = (LibraryPageViewModel)f.Shell.CurrentPage!;
        var open = new TaskCompletionSource();
        SettingsViewModel? settings = null;
        f.Dialogs.SettingsDialog = vm =>
        {
            settings = vm;
            vm.CloseRequested += () => open.TrySetResult();
            return open.Task;
        };
        var showing = page.OpenSettingsCommand.ExecuteAsync(null);
        settings!.TrashDays = "7";
        f.Dialogs.ConfirmAnswer = false;

        Assert.False(await f.Shell.RequestCloseAsync());

        Assert.Equal(Strings.SettingsDiscardTitle, f.Dialogs.Confirms[^1].Title);
        Assert.True(f.Shell.HasLibrary);

        f.Dialogs.ConfirmAnswer = true;
        Assert.True(await f.Shell.RequestCloseAsync());
        await showing;
        Assert.False(f.Shell.HasLibrary);
    }

    // T20-b: a rebuild that fails is told, not only shown by the button coming back.
    [AvaloniaFact]
    public async Task A_failed_rebuild_is_told()
    {
        await using var f = new MoveFixture();
        await f.OpenAsync();

        await f.Host.Scheduler.EnqueueAsync(ThumbnailService.RebuildJobType, "not a payload");
        await f.Host.Scheduler.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await JobsFixture.WaitAsync(() => f.Toasts.Current?.Text == Strings.ToastRebuildFailed, "the failure toast");
    }
}
