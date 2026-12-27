using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public sealed class RestoreBackupDialogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static long At(int day, int hour) => new DateTimeOffset(2026, 3, day, hour, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();

    private static readonly BackupFile[] Files =
    [
        new("/lib/backups/library-20260304-093000.db", At(4, 9), 3_500_000, BackupKind.Backup),
        new("/lib/library-replaced-20260303-183000.db", At(3, 18), 3_400_000, BackupKind.Replaced),
        new("/lib/backups/library-20260301-093000.db", At(1, 9), 900, BackupKind.Backup),
    ];

    private static string Local(long ms) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"))
            .ToString("g", System.Globalization.CultureInfo.CurrentCulture);

    private static (RestoreBackupDialog Dialog, Task<BackupFile?> Result) Show(IReadOnlyList<BackupFile> files)
    {
        var owner = new Window();
        owner.Show();
        var vm = new RestoreBackupViewModel(files, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        var dialog = new RestoreBackupDialog { DataContext = vm };
        var result = dialog.ShowDialog<BackupFile?>(owner);
        Dispatcher.UIThread.RunJobs();
        return (dialog, result);
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    [Fact]
    public void Rows_show_local_date_size_and_what_was_replaced()
    {
        var vm = new RestoreBackupViewModel(Files, TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));

        Assert.Equal([Local(At(4, 9)), $"Replaced on {Local(At(3, 18))}", Local(At(1, 9))], vm.Rows.Select(r => r.Title));
        Assert.Equal([InspectorViewModel.Size(3_500_000), InspectorViewModel.Size(3_400_000), InspectorViewModel.Size(900)], vm.Rows.Select(r => r.Size));
        Assert.Equal($"Replaced on {Local(At(3, 18))}, {InspectorViewModel.Size(3_400_000)}", vm.Rows[1].Name);
        Assert.Same(Files[0], vm.Selected!.File);
        Assert.False(vm.IsEmpty);
    }

    [AvaloniaFact]
    public void The_restore_list_says_which_version()
    {
        var (dialog, _) = Show([new("/lib/backups/library-before-0.2.0-20260304-093000.db", At(4, 9), 900, BackupKind.BeforeUpdate, "0.2.0")]);

        Assert.Contains(dialog.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == $"Before Curio 0.2.0, {Local(At(4, 9))}");
        dialog.Close();
    }

    [AvaloniaFact]
    public async Task The_dialog_says_what_is_lost_and_returns_the_chosen_backup()
    {
        var (dialog, result) = Show(Files);

        Assert.Equal(Strings.RestoreDialogTitle, dialog.Title);
        var warning = Named<TextBlock>(dialog, "WarningText").Text!;
        foreach (var said in new[] { "tags and settings", "without their tags and names", "No picture or video is deleted", "can be chosen here again",
                     "Imports still waiting are cancelled", "stay there for the full period again" })
            Assert.Contains(said, warning, StringComparison.Ordinal);
        var list = Named<ListBox>(dialog, "BackupList");
        Assert.Equal(3, list.ItemCount);
        Snapshots.Capture(dialog, "restore-backup");

        list.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var restore = Named<Button>(dialog, "RestoreButton");
        restore.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Same(Files[1], await result.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [AvaloniaFact]
    public async Task Restore_is_not_the_default_button_and_Enter_cancels()
    {
        var (dialog, result) = Show(Files);
        dialog.Enter.Now = () => Environment.TickCount64 + 10_000;   // not the key that opened it

        Assert.False(Named<Button>(dialog, "RestoreButton").IsDefault);
        Assert.True(Named<Button>(dialog, "CancelButton").IsDefault);
        dialog.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Dispatcher.UIThread.RunJobs();

        Assert.Null(await result.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    [AvaloniaFact]
    public async Task An_empty_list_says_so_and_has_no_Restore_button()
    {
        var (dialog, result) = Show([]);

        Assert.False(Named<TextBlock>(dialog, "WarningText").IsVisible);
        Assert.True(Named<TextBlock>(dialog, "EmptyText").IsVisible);
        Assert.Equal("No backups yet.", Named<TextBlock>(dialog, "EmptyText").Text);
        Assert.False(Named<Button>(dialog, "RestoreButton").IsVisible);
        Assert.False(Named<ListBox>(dialog, "BackupList").IsVisible);
        dialog.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(await result.WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    // ---- from the Library menu, with a real library

    private sealed class Library : IDisposable
    {
        public HostFixture F { get; } = new();
        public TempDir Tmp { get; } = new();
        public FakeDialogService Dialogs { get; } = new();
        public FakeToastService Toasts { get; } = new();
        public ShellViewModel Shell { get; private set; } = null!;

        public LibraryPageViewModel Page => Assert.IsType<LibraryPageViewModel>(Shell.CurrentPage);

        /// <summary>A library with one backup (7 trash days) and 9 days in the database now.</summary>
        public static async Task<Library> OpenAsync(Curio.Core.Files.IFileStore? files = null)
        {
            var l = new Library();
            var platform = l.F.Platform(files);
            l.Shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(l.Tmp.Path, "settings.json")), platform, l.Dialogs, l.Toasts);
            l.Shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, platform, p, ct, l.F.Options());
            await l.Shell.OpenLibraryAsync(new HostOpenRequest(l.F.Root, true));
            var session = l.Page.Host!.Session;
            await session.SaveSettingsAsync(session.Settings with { TrashDays = 7 });
            await session.Backups.CreateAsync("test");
            l.F.Clock.Advance(TimeSpan.FromHours(1));
            await session.SaveSettingsAsync(session.Settings with { TrashDays = 9 });
            return l;
        }

        public string Backup => Assert.Single(Directory.GetFiles(Path.Combine(F.Root, "backups")));

        public string[] Replaced => Directory.GetFiles(F.Root, "library-replaced-*.db");

        public async Task CloseAsync() => await Shell.CloseLibraryAsync();

        public void Dispose()
        {
            Shell.Dispose();
            F.Dispose();
            Tmp.Dispose();
        }
    }

    [AvaloniaFact]
    public async Task Restore_menu_closes_restores_and_reopens()
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;
        l.Dialogs.BackupDialog = vm => Task.FromResult<BackupFile?>(Assert.Single(vm.Rows).File);
        var view = new LibraryPage { DataContext = page };
        var window = new Window { Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        var menu = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "LibraryMenuButton");
        var flyout = Assert.IsType<MenuFlyout>(menu.Flyout);
        var item = Assert.Single(flyout.Items.OfType<MenuItem>(), i => i.Name == "RestoreBackupMenuItem");
        Assert.Equal("Restore a backup…", item.Header);
        flyout.ShowAt(menu);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(page.RestoreBackupCommand, item.Command);
        flyout.Hide();
        window.Close();
        var name = Path.GetFileName(l.Backup);

        await page.RestoreBackupCommand.ExecuteAsync(null);

        Assert.NotSame(page, l.Page);
        Assert.Equal(7, l.Page.Host!.Session.Settings.TrashDays);
        Assert.Single(l.Replaced);
        Assert.Contains(l.Toasts.Shown, t => t.Text == $"Restored the backup {name}.");
        await l.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Cancel_changes_nothing()
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;

        await page.RestoreBackupCommand.ExecuteAsync(null);

        Assert.Single(l.Dialogs.BackupDialogs);
        Assert.Same(page, l.Page);
        Assert.Equal(9, page.Host!.Session.Settings.TrashDays);
        Assert.Empty(l.Replaced);
        Assert.Empty(l.Toasts.Shown);
        await l.CloseAsync();
    }

    [AvaloniaTheory]
    [InlineData("damaged", "That backup is damaged or is not a Curio library, so nothing was changed.")]
    [InlineData("newer", "That backup was made by a newer version of Curio, so nothing was changed.")]
    [InlineData("gone", "That backup is no longer there, so nothing was changed.")]
    [InlineData("early", "This backup is from an early test version of Curio and can't be restored any more.")]
    public async Task Refused_backup_reopens_the_library(string what, string said)
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;
        l.Dialogs.BackupDialog = vm =>
        {
            var file = Assert.Single(vm.Rows).File;
            if (what == "gone") File.Delete(file.Path);
            else if (what == "damaged") File.WriteAllText(file.Path, new string('x', 5000));
            else
            {
                using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={file.Path};Pooling=False");
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = what == "early" ? "PRAGMA user_version = 6" : "PRAGMA user_version = 999";
                cmd.ExecuteNonQuery();
            }

            return Task.FromResult<BackupFile?>(file);
        };

        await page.RestoreBackupCommand.ExecuteAsync(null);

        Assert.NotSame(page, l.Page);
        Assert.Equal(9, l.Page.Host!.Session.Settings.TrashDays);
        Assert.Empty(l.Replaced);
        Assert.Equal(said, Assert.Single(l.Toasts.Shown).Text);
        await l.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Backups_that_cannot_be_listed_are_told_and_the_library_stays_open()
    {
        using var files = new BlockingStore();
        using var l = await Library.OpenAsync(files);
        var page = l.Page;
        files.BeforeList = folder =>
        {
            if (folder.EndsWith("backups", StringComparison.Ordinal)) throw new IOException("The drive is gone.");
        };

        await Within(page.RestoreBackupCommand.ExecuteAsync(null));

        Assert.Empty(l.Dialogs.BackupDialogs);
        Assert.Same(page, l.Page);
        Assert.Equal("The backups could not be read: The drive is gone.", Assert.Single(l.Toasts.Shown).Text);
        files.BeforeList = null;
        await l.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_library_closed_while_the_dialog_is_open_is_not_restored()
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;
        var answer = new TaskCompletionSource<BackupFile?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var asked = new TaskCompletionSource<BackupFile>(TaskCreationOptions.RunContinuationsAsynchronously);
        l.Dialogs.BackupDialog = vm =>
        {
            asked.SetResult(vm.Rows[0].File);
            return answer.Task;
        };
        var restore = page.RestoreBackupCommand.ExecuteAsync(null);
        var file = await Within(asked.Task);
        await page.RestoreRequested!();   // a second time: no second dialog
        Assert.Single(l.Dialogs.BackupDialogs);

        await l.Shell.CloseLibraryAsync();
        answer.SetResult(file);
        await Within(restore);

        Assert.IsType<StartPageViewModel>(l.Shell.CurrentPage);
        Assert.Empty(l.Replaced);
    }

    [AvaloniaFact]
    public async Task Restore_stops_running_work_the_way_closing_does()
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;
        var stopped = false;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.CheckPanel!.Verify = async (_, ct) =>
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
        var check = page.CheckPanel.CheckCommand.ExecuteAsync(null);
        await Within(started.Task);
        l.Dialogs.BackupDialog = vm => Task.FromResult<BackupFile?>(vm.Rows[0].File);

        await Within(page.RestoreBackupCommand.ExecuteAsync(null));
        await Within(check);

        Assert.True(stopped);
        Assert.Single(l.Replaced);
        await l.CloseAsync();
    }

    // The last rename and the put-back fail; then nothing is wrong any more, or it stays so for a while.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_restore_that_could_not_be_put_back_is_told_as_it_ends(bool stillHeld)
    {
        var armed = false;
        var files = new MoveFaultStore((from, to) =>
        {
            if (!armed) return null;
            var last = from.EndsWith(".restore-tmp", StringComparison.Ordinal);
            var back = Path.GetFileName(to) == "library.db" && Path.GetFileName(from).StartsWith("library-replaced-", StringComparison.Ordinal);
            if (!last && !back) return null;
            if (back && !stillHeld) armed = false;
            return new IOException("The file is held.");
        });
        using var l = await Library.OpenAsync(files);
        var page = l.Page;
        var name = Path.GetFileName(l.Backup);
        l.Dialogs.BackupDialog = vm => Task.FromResult<BackupFile?>(vm.Rows[0].File);
        armed = true;

        await Within(page.RestoreBackupCommand.ExecuteAsync(null));

        if (stillHeld)
        {
            Assert.IsType<StartPageViewModel>(l.Shell.CurrentPage);
            Assert.Equal("The restore is not finished: a file could not be renamed. Curio finishes it the next time the library is opened.",
                Assert.Single(l.Toasts.Shown).Text);
            armed = false;
            await l.Shell.OpenLibraryAsync(new HostOpenRequest(l.F.Root, false));
        }
        else
        {
            Assert.Equal($"Restored the backup {name}.", Assert.Single(l.Toasts.Shown).Text);
        }

        Assert.Equal(7, l.Page.Host!.Session.Settings.TrashDays);
        await l.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_chosen_backup_that_does_not_open_does_not_make_the_offer_skip_to_older_ones()
    {
        using var l = await Library.OpenAsync();
        var page = l.Page;
        l.Dialogs.BackupDialog = vm => Task.FromResult<BackupFile?>(vm.Rows[0].File);
        l.Shell.OpenForTests = (_, _, _) => Task.FromException<LibraryHost>(new LibraryOpenException(OpenFailure.Unreadable, "malformed",
            new Microsoft.Data.Sqlite.SqliteException("malformed", 11)));

        await Within(page.RestoreBackupCommand.ExecuteAsync(null));

        var start = Assert.IsType<StartPageViewModel>(l.Shell.CurrentPage);
        Assert.Equal(Strings.BannerRestoreBackup, start.RestoreText);
    }

    private static async Task<T> Within<T>(Task<T> task)
    {
        await Within((Task)task);
        return await task;
    }

    private static async Task Within(Task task)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!task.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline, "timed out");
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5, Ct);
        }

        await task;
    }
}
