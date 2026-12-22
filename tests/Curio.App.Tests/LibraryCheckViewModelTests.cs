using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Maintenance;
using Curio.Data.Sql;

namespace Curio.App.Tests;

public class LibraryCheckViewModelTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    private static FindingGroupViewModel Group(LibraryCheckViewModel vm, string kind) => vm.Groups.Single(g => g.Kind == kind);

    private static async Task<(string Gone, string Changed)> DamageAsync(CheckFixture f)
    {
        var gone = await f.ImportAsync("gone.png", 11);
        var changed = await f.ImportAsync("changed.png", 21);
        File.Delete(gone);
        await File.WriteAllTextAsync(changed, "other bytes", TestContext.Current.CancellationToken);
        return (gone, changed);
    }

    // Ticks the panel's timer only when the test says so.
    private sealed class Ticker
    {
        private readonly object _lock = new();
        private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _waits;

        public List<TimeSpan> Asked { get; } = [];

        public Task Delay(TimeSpan span, CancellationToken ct)
        {
            lock (_lock)
            {
                Asked.Add(span);
                _waits++;
                return _next.Task.WaitAsync(ct);
            }
        }

        public async Task TickAsync()
        {
            var before = Waits;
            TaskCompletionSource now;
            lock (_lock)
            {
                now = _next;
                _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            now.SetResult();
            await UntilAsync(() => Waits > before);
        }

        public int Waits
        {
            get { lock (_lock) return _waits; }
        }
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 2000; i++)
        {
            if (condition()) return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Fail("timed out");
    }

    [Fact]
    public async Task A_folder_with_unknown_files_is_taken_as_the_librarys_on_the_users_word()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var f = await CheckFixture.CreateAsync();
        await f.ImportAsync("a.png", 11);
        var folder = Path.Combine(f.Tmp, "drive");
        await f.Host.Move.RunAsync(folder, new Progress<double>(), ct);
        File.Delete(Path.Combine(folder, ".curio-library"));
        var bytes = System.Text.Encoding.UTF8.GetBytes("not in the library");
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(bytes));
        var stray = f.Host.Session.Layout.StoredPath(sha, "txt");
        Directory.CreateDirectory(Path.GetDirectoryName(stray)!);
        await File.WriteAllBytesAsync(stray, bytes, ct);
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), ct);
        var dialogs = (FakeDialogService)f.Ui.Dialogs;
        var vm = await f.PanelAsync();
        Assert.True(vm.CanConfirmFolder);
        Assert.Equal(Strings.CheckFolderNotProven, Assert.Single(Group(vm, "check_failed").Items).Explanation);

        // J-M4: a failure is told, never passed on to the UI thread.
        dialogs.Confirm = () => Task.FromException<bool>(new IOException("no dialog"));
        await vm.ConfirmFolderCommand.ExecuteAsync(null);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ToastActionFailed, "no dialog"),
            ((FakeToastService)f.Ui.Toasts).Shown[^1].Text);
        dialogs.Confirm = null;

        dialogs.ConfirmAnswer = false;
        await vm.ConfirmFolderCommand.ExecuteAsync(null);
        Assert.False(File.Exists(Path.Combine(folder, ".curio-library")));

        dialogs.ConfirmAnswer = true;
        await vm.ConfirmFolderCommand.ExecuteAsync(null);

        var asked = dialogs.Confirms[^1];
        Assert.Equal(Strings.ConfirmOwnFolderTitle, asked.Title);
        Assert.Contains(folder, asked.Message);
        Assert.True(File.Exists(Path.Combine(folder, ".curio-library")));
        Assert.False(vm.CanConfirmFolder);
        Assert.Equal(0, vm.Count);
        using var c = f.Host.Session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT count(*) FROM files");
        Assert.Equal(2L, cmd.ExecuteScalar());
    }

    [Fact]
    public async Task Groups_findings_by_kind()
    {
        await using var f = await CheckFixture.CreateAsync();
        var (gone, changed) = await DamageAsync(f);
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), TestContext.Current.CancellationToken);

        var vm = await f.PanelAsync();

        Assert.Equal(2, vm.Count);
        Assert.Equal(["missing", "hash_mismatch"], vm.Groups.Select(g => g.Kind));
        var missing = Group(vm, "missing");
        Assert.Equal(F(Strings.CheckGroupHeader, Strings.CheckTitleMissing, 1), missing.Header);
        var item = Assert.Single(missing.Items);
        Assert.Equal("gone.png", item.Name);
        Assert.Equal(Strings.CheckMissing, item.Explanation);
        Assert.Equal(gone, item.RevealPath);
        Assert.Equal(changed, Assert.Single(Group(vm, "hash_mismatch").Items).RevealPath);
        // What the list shows: each header, then its findings.
        Assert.Equal([missing, missing.Items[0], vm.Groups[1], vm.Groups[1].Items[0]], vm.Rows);
    }

    [Fact]
    public async Task Names_are_sanitized_and_a_finding_without_a_row_is_named_by_its_file()
    {
        await using var f = await CheckFixture.CreateAsync();
        File.Delete(await f.ImportAsync("a.png", 11));
        await f.SqlAsync("UPDATE file_names SET name='holiday\u202Egnp.exe'");
        var stray = Path.Combine(f.Host.Session.Layout.TrashDir, "stray\u202E.bin");
        await f.SqlAsync($"INSERT INTO findings(kind, path, found_at) VALUES ('unknown_in_trash', '{stray}', 1)");
        await f.Host.Check.CheckShardAsync(0, TestContext.Current.CancellationToken);
        for (var shard = 1; shard < 256; shard++) await f.Host.Check.CheckShardAsync((byte)shard, TestContext.Current.CancellationToken);

        var vm = await f.PanelAsync();

        Assert.Equal("holidaygnp.exe", Assert.Single(Group(vm, "missing").Items).Name);
        var item = Assert.Single(Group(vm, "unknown_in_trash").Items);
        Assert.Equal("stray.bin", item.Name);
        Assert.DoesNotContain('\u202E', item.Path);
        Assert.Equal(stray, item.RevealPath);
    }

    [Fact]
    public async Task A_row_finding_without_a_path_reveals_the_stored_file()
    {
        await using var f = await CheckFixture.CreateAsync();
        var stored = await f.ImportAsync("a.png", 11);
        await f.SqlAsync("INSERT INTO findings(kind, file_id, found_at) SELECT 'hash_mismatch', id, 1 FROM files");

        var vm = await f.PanelAsync();

        Assert.Equal(stored, Assert.Single(Group(vm, "hash_mismatch").Items).RevealPath);
    }

    [Fact]
    public async Task Check_runs_and_refreshes()
    {
        await using var f = await CheckFixture.CreateAsync();
        await DamageAsync(f);
        var vm = await f.PanelAsync();
        var finished = 0;
        vm.Finished += () => finished++;
        Assert.Equal(0, vm.Count);
        Assert.Equal(Strings.CheckNothingFound, vm.EmptyText);

        await vm.CheckCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.Count);
        Assert.False(vm.IsChecking);
        Assert.Null(vm.Progress);
        Assert.Equal(Strings.CheckDone, vm.StatusText);
        Assert.Equal(1, finished);
        Assert.True(vm.CheckCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task A_check_that_adopts_a_file_says_the_library_changed()
    {
        await using var f = await CheckFixture.CreateAsync();
        var path = Path.Combine(f.Tmp, "found.png");
        using (var img = ReviewFixture.Photo(400, 300, 31)) img.WriteToFile(path);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)));
        var stored = f.Host.Session.Layout.StoredPath(sha, "png");
        var vm = await f.PanelAsync();
        var changed = 0;
        vm.LibraryChanged += () => changed++;
        await vm.CheckCommand.ExecuteAsync(null);
        Assert.Equal(0, changed);

        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(path, stored);
        await vm.CheckCommand.ExecuteAsync(null);

        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task Progress_is_throttled()
    {
        await using var f = await CheckFixture.CreateAsync();
        var ticker = new Ticker();
        var vm = await f.PanelAsync(f.Ui with { Delay = ticker.Delay });
        IProgress<double>? report = null;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Verify = (p, ct) =>
        {
            report = p;
            return release.Task.WaitAsync(ct);
        };
        var shown = new List<double?>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Progress)) shown.Add(vm.Progress);
        };

        var run = vm.CheckCommand.ExecuteAsync(null);
        await UntilAsync(() => report is not null && ticker.Waits == 1);
        for (var i = 1; i <= 500; i++) report!.Report(i / 1000.0);
        Assert.Equal([0.0], shown);   // nothing moves between two ticks
        await ticker.TickAsync();
        await ticker.TickAsync();   // unchanged: not posted again
        report!.Report(0.75);
        await ticker.TickAsync();
        release.SetResult();
        await run;

        Assert.Equal([0.0, 0.5, 0.75, null], shown);
        Assert.All(ticker.Asked, span => Assert.Equal(TimeSpan.FromMilliseconds(100), span));
    }

    [Fact]
    public async Task While_the_tags_are_counted_the_tab_says_so_and_the_bar_is_full()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Verify = (_, ct) =>
        {
            Assert.NotNull(f.Host.Check.CountingTags);
            f.Host.Check.CountingTags();
            return release.Task.WaitAsync(ct);
        };

        var run = vm.CheckCommand.ExecuteAsync(null);
        await UntilAsync(() => vm.StatusText == Strings.CheckCountingTags);

        Assert.True(vm.IsChecking);
        Assert.Equal(1.0, vm.ProgressValue);
        release.SetResult();
        await run;
        Assert.Equal(Strings.CheckDone, vm.StatusText);
    }

    [Fact]
    public async Task Cancel_stops_check()
    {
        await using var f = await CheckFixture.CreateAsync();
        var (gone, _) = await DamageAsync(f);
        var vm = await f.PanelAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        vm.Verify = async (_, ct) =>
        {
            await f.SqlAsync($"INSERT INTO findings(kind, path, found_at) VALUES ('unknown_in_trash', '{gone}', 1)");
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                stopped = true;
            }
        };
        var run = vm.CheckCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(vm.IsChecking);
        Assert.False(vm.CheckCommand.CanExecute(null));

        vm.CancelCommand.Execute(null);
        await run;

        Assert.True(stopped);
        Assert.False(vm.IsChecking);
        Assert.Equal(Strings.CheckCancelled, vm.StatusText);
        Assert.Equal(1, vm.Count);   // refreshed also after a cancel
    }

    [Fact]
    public async Task A_failed_check_says_so()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync();
        vm.Verify = (_, _) => throw new IOException("boom");

        await vm.CheckCommand.ExecuteAsync(null);

        Assert.Equal(Strings.CheckStopped, vm.StatusText);
        Assert.False(vm.IsChecking);
    }

    // Final review L-3: never "Check finished" while a restore's look at the files is incomplete.
    [Fact]
    public async Task A_check_a_restore_holds_up_says_why_and_what_to_do()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync();
        vm.Verify = (_, _) => throw new RestorePendingException();

        await vm.CheckCommand.ExecuteAsync(null);

        Assert.Equal(Strings.CheckRestorePending, vm.StatusText);
        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task No_check_starts_while_the_files_folder_moves()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync();
        var runs = 0;
        vm.Verify = (_, _) =>
        {
            runs++;
            return Task.CompletedTask;
        };
        using (await f.Host.Session.Maintenance.EnterExclusiveAsync(TestContext.Current.CancellationToken))
        {
            await vm.CheckCommand.ExecuteAsync(null);
        }

        Assert.Equal(0, runs);
        Assert.Equal(Strings.ToastLibraryBusy, Assert.Single(f.Toasts.Shown).Text);
    }

    [Fact]
    public async Task Refreshes_after_startup_slices()
    {
        var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // The periodic wait must be a real one: a delay that is already over never looks at the token, so the dispose would hang.
        await using var f = await CheckFixture.CreateAsync(new HostOptions
        {
            MaintenanceDelay = (span, ct) => span == MaintenanceRunner.IdleDropInterval ? Task.Delay(Timeout.Infinite, ct) : go.Task.WaitAsync(ct),
        });
        File.Delete(await f.ImportAsync("gone.png", 11));
        var vm = await f.PanelAsync();
        Assert.Equal(0, vm.Count);

        f.Host.Maintenance.Start();
        go.SetResult();

        await UntilAsync(() => vm.Count == 1);
    }

    [Fact]
    public async Task Show_in_folder_reveals_the_path_and_a_failure_is_told()
    {
        await using var f = await CheckFixture.CreateAsync();
        var gone = await f.ImportAsync("gone.png", 11);
        File.Delete(gone);
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), TestContext.Current.CancellationToken);
        var vm = await f.PanelAsync();
        var item = Assert.Single(Group(vm, "missing").Items);
        var shown = new List<string>();
        vm.Reveal = shown.Add;

        await vm.ShowInFolderCommand.ExecuteAsync(item);
        Assert.Equal([gone], shown);
        Assert.Empty(f.Toasts.Shown);

        vm.Reveal = _ => throw new System.ComponentModel.Win32Exception(2);
        await vm.ShowInFolderCommand.ExecuteAsync(item);
        Assert.Equal(Strings.ToastRevealFailed, Assert.Single(f.Toasts.Shown).Text);
    }

    [Fact]
    public async Task Close_cancels_a_running_check()
    {
        await using var f = await CheckFixture.CreateAsync();
        var vm = await f.PanelAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = false;
        vm.Verify = async (_, ct) =>
        {
            started.SetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            finally
            {
                stopped = true;
            }
        };
        var run = vm.CheckCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        await vm.CloseAsync();

        Assert.True(stopped);
        await run;
        Assert.Null(vm.StatusText);   // nothing of a closing library is told
        Assert.False(vm.CheckCommand.CanExecute(null));
        Assert.Empty(f.Toasts.Shown);
    }
}
