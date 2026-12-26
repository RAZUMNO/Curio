using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Tests;
using Curio.Data.Thumbs;
using Curio.Core.Thumbs;
using Xunit;

namespace Curio.App.Tests;

/// <summary>An open temp library with a settings view-model on it.</summary>
internal sealed class SettingsFixture : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly List<SettingsViewModel> _models = [];

    public LibraryHost Host { get; private set; } = null!;

    public FakeDialogService Dialogs { get; } = new();

    public AppSettingsStore AppSettings { get; private set; } = null!;

    public UiContext Ui { get; private set; } = null!;

    public HostFixture Library => _fixture;

    public static async Task<SettingsFixture> CreateAsync()
    {
        var f = new SettingsFixture();
        f.Host = await f._fixture.OpenAsync(create: true);
        f.AppSettings = new AppSettingsStore(Path.Combine(f._fixture.Tmp.Path, "settings.json"));
        f.Ui = new UiContext(ImmediateUiDispatcher.Instance, f.Dialogs, new FakeToastService(), f.AppSettings);
        return f;
    }

    public async Task<SettingsViewModel> OpenAsync()
    {
        var vm = new SettingsViewModel(Host, Ui);
        _models.Add(vm);
        await vm.SettledAsync();
        return vm;
    }

    /// <summary>Save saves nothing, stays open and names <paramref name="field"/> to be shown.</summary>
    public static async Task AssertRefusedAsync(SettingsViewModel vm, string field)
    {
        var refused = new List<string>();
        var closed = false;
        void Refused(string name) => refused.Add(name);
        void Close() => closed = true;
        vm.FieldRefused += Refused;
        vm.CloseRequested += Close;
        try
        {
            await vm.SaveCommand.ExecuteAsync(null);
        }
        finally
        {
            vm.FieldRefused -= Refused;
            vm.CloseRequested -= Close;
        }

        Assert.Equal([field], refused);
        Assert.False(closed);
    }

    public Task SaveAsync(Func<Curio.Core.Library.LibrarySettings, Curio.Core.Library.LibrarySettings> change) =>
        Host.Session.SaveSettingsAsync(change(Host.Session.Settings));

    public async ValueTask DisposeAsync()
    {
        foreach (var model in _models) await model.CloseAsync();
        await Host.DisposeAsync();
        _fixture.Dispose();
    }
}

public class SettingsViewModelTests
{
    private static string F(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    // Final review J-M4: an exception that leaves a command ends the app.
    [Fact]
    public async Task A_command_that_fails_says_so_instead_of_throwing()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        f.Dialogs.PickError = new IOException("no picker");

        await vm.BrowseBackupCommand.ExecuteAsync(null);
        Assert.Equal(F(Strings.ToastActionFailed, "no picker"), vm.StatusText);

        f.Dialogs.PickError = new UnauthorizedAccessException("no access");
        await vm.MoveFilesRootCommand.ExecuteAsync(null);
        Assert.Equal(F(Strings.ToastActionFailed, "no access"), vm.StatusText);
    }

    [Fact]
    public async Task Loads_current_values()
    {
        await using var f = await SettingsFixture.CreateAsync();
        await f.SaveAsync(s => s with { TrashDays = 12, RememberDeleted = false, NearMatchDistance = 5 });
        f.AppSettings.Save(new AppSettings { PlayInGrid = PlayInGrid.GifsOnly });

        var vm = await f.OpenAsync();

        Assert.Equal(f.Host.Session.Layout.FilesRoot, vm.FilesRoot);
        Assert.Equal("", vm.BackupFolder);
        Assert.Equal("12", vm.TrashDays);
        Assert.False(vm.RememberDeleted);
        Assert.Equal("5", vm.NearMatchThreshold);
        Assert.Equal("268", vm.PixelLimitMegapixels);
        Assert.Equal("2", vm.ThumbCacheCapGb);
        Assert.Equal(PlayInGrid.GifsOnly, vm.PlayInGrid);
        Assert.Equal(Strings.SettingsPlayGifsOnly, vm.SelectedPlayOption.Text);
        Assert.Equal([null, PlayInGrid.Off, PlayInGrid.GifsOnly, PlayInGrid.GifsAndVideos], vm.PlayOptions.Select(o => o.Value).OrderBy(v => v is null ? -1 : (int)v));
        var size = f.Host.Session.Thumbs.Size();
        Assert.Equal(F(Strings.SettingsCacheSizes, InspectorViewModel.Size(size.SmallBytes), InspectorViewModel.Size(size.CachedBytes),
            InspectorViewModel.Size(size.FileBytes)), vm.CacheSizesText);
        Assert.Empty(vm.Errors);
        Assert.False(vm.IsDirty);
    }

    [Theory]
    [InlineData("TrashDays", "0")]
    [InlineData("TrashDays", "3651")]
    [InlineData("TrashDays", "1.5")]
    [InlineData("TrashDays", "")]
    [InlineData("NearMatchThreshold", "-1")]
    [InlineData("NearMatchThreshold", "21")]
    [InlineData("NearMatchThreshold", "abc")]
    [InlineData("PixelLimitMegapixels", "0.5")]
    [InlineData("PixelLimitMegapixels", "2001")]
    [InlineData("PixelLimitMegapixels", "NaN")]
    [InlineData("PixelLimitMegapixels", "Infinity")]
    [InlineData("ThumbCacheCapGb", "0.2")]
    [InlineData("ThumbCacheCapGb", "65")]
    [InlineData("ThumbCacheCapGb", "1e400")]
    public async Task Range_validation_per_field(string field, string text)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();

        Set(vm, field, text);

        var expected = field switch
        {
            "TrashDays" => Strings.SettingsTrashDaysRange,
            "NearMatchThreshold" => Strings.SettingsNearMatchRange,
            "PixelLimitMegapixels" => Strings.SettingsPixelLimitRange,
            _ => "Enter a number from 0.25 to 64.",
        };
        Assert.Equal(expected, vm.Errors[field]);
        Assert.Single(vm.Errors);
        await SettingsFixture.AssertRefusedAsync(vm, field);
    }

    [Theory]
    [InlineData("TrashDays", "1")]
    [InlineData("TrashDays", "3650")]
    [InlineData("NearMatchThreshold", "0")]
    [InlineData("NearMatchThreshold", "20")]
    [InlineData("PixelLimitMegapixels", "1")]
    [InlineData("PixelLimitMegapixels", "2000")]
    [InlineData("ThumbCacheCapGb", "0.25")]
    [InlineData("ThumbCacheCapGb", "64")]
    public async Task Range_ends_are_valid(string field, string text)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        Set(vm, field, "junk");

        Set(vm, field, text);

        Assert.Empty(vm.Errors);
        Assert.True(vm.SaveCommand.CanExecute(null));
    }

    private static void Set(SettingsViewModel vm, string field, string text)
    {
        switch (field)
        {
            case "TrashDays": vm.TrashDays = text; break;
            case "NearMatchThreshold": vm.NearMatchThreshold = text; break;
            case "PixelLimitMegapixels": vm.PixelLimitMegapixels = text; break;
            default: vm.ThumbCacheCapGb = text; break;
        }
    }

    [Fact]
    public async Task Values_the_user_did_not_edit_are_not_changed()
    {
        await using var f = await SettingsFixture.CreateAsync();
        // Not round in GB or MP, and a near-match distance the window does not offer.
        await f.SaveAsync(s => s with { ThumbCacheCapBytes = 1_234_567_891, PixelLimit = 268_435_456, NearMatchDistance = 40 });
        var vm = await f.OpenAsync();
        Assert.Equal("268.435456", vm.PixelLimitMegapixels);
        Assert.Empty(vm.Errors);

        vm.TrashDays = "7";
        await vm.SaveCommand.ExecuteAsync(null);

        var saved = f.Host.Session.Settings;
        Assert.Equal((7, 1_234_567_891L, 268_435_456L, 40), (saved.TrashDays, saved.ThumbCacheCapBytes, saved.PixelLimit, saved.NearMatchDistance));
    }

    [Fact]
    public async Task A_save_keeps_what_was_saved_meanwhile_in_other_fields()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        await f.SaveAsync(s => s with { TrashDays = 99 });
        f.AppSettings.Save(new AppSettings { DeleteOriginals = true });

        vm.NearMatchThreshold = "3";
        vm.PlayInGrid = PlayInGrid.Off;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal((99, 3), (f.Host.Session.Settings.TrashDays, f.Host.Session.Settings.NearMatchDistance));
        Assert.Equal(new AppSettings { DeleteOriginals = true, PlayInGrid = PlayInGrid.Off }, f.AppSettings.Load());
    }

    [Fact]
    public async Task Numbers_follow_the_current_culture()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var before = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        try
        {
            await f.SaveAsync(s => s with { ThumbCacheCapBytes = 3L << 29 });
            var vm = await f.OpenAsync();
            Assert.Equal("1,5", vm.ThumbCacheCapGb);

            vm.ThumbCacheCapGb = "2.5";
            Assert.Equal("Enter a number from 0,25 to 64.", vm.Errors["ThumbCacheCapGb"]);   // as it must be typed
            vm.ThumbCacheCapGb = "0,25";
            await vm.SaveCommand.ExecuteAsync(null);

            Assert.Equal(256L << 20, f.Host.Session.Settings.ThumbCacheCapBytes);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Backup_folder_validated_before_save(bool reserved)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();

        vm.BackupFolder = reserved ? Path.Combine(f.Host.Session.Layout.FilesRoot, "backups") : "not-a-full-path";

        Assert.Equal(reserved ? Strings.SettingsBackupReserved : Strings.SettingsBackupInvalid, vm.Errors["BackupFolder"]);
        Assert.Equal(vm.Errors["BackupFolder"], vm.BackupFolderError);
        await SettingsFixture.AssertRefusedAsync(vm, "BackupFolder");
        Assert.Null(f.Host.Session.Settings.BackupFolder);
    }

    [Fact]
    public async Task Sync_folder_backup_is_info_only()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var folder = Path.Combine(f.Library.Tmp.Path, "Dropbox", "curio");
        f.Library.Sync.Hits[folder] = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        f.Dialogs.FolderAnswers.Enqueue(folder);
        var vm = await f.OpenAsync();

        await vm.BrowseBackupCommand.ExecuteAsync(null);
        await vm.SettledAsync();

        Assert.Equal(folder, vm.BackupFolder);
        Assert.Equal(F(Strings.SettingsBackupSynced, "Dropbox"), vm.BackupFolderInfo);
        Assert.Empty(vm.Errors);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(folder, f.Host.Session.Settings.BackupFolder);
        Assert.Equal(folder, f.Host.Session.Layout.BackupFolder);

        var again = await f.OpenAsync();
        again.BackupFolder = "";
        await again.SettledAsync();
        Assert.Null(again.BackupFolderInfo);
        await again.SaveCommand.ExecuteAsync(null);
        Assert.Null(f.Host.Session.Settings.BackupFolder);
    }

    [Fact]
    public async Task Save_writes_library_and_app_settings()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var changed = 0;
        var closed = 0;
        f.Host.SettingsChanged += () => changed++;
        vm.CloseRequested += () => closed++;
        var root = f.Host.Session.Layout.FilesRoot;

        vm.TrashDays = "45";
        vm.RememberDeleted = false;
        vm.NearMatchThreshold = "4";
        vm.PixelLimitMegapixels = "100";
        vm.ThumbCacheCapGb = "0.5";
        vm.PlayInGrid = PlayInGrid.GifsAndVideos;
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);

        var saved = f.Host.Session.Settings;
        Assert.Equal((45, false, 4, 100_000_000L, 512L << 20),
            (saved.TrashDays, saved.RememberDeleted, saved.NearMatchDistance, saved.PixelLimit, saved.ThumbCacheCapBytes));
        Assert.Equal(root, f.Host.Session.Layout.FilesRoot);
        Assert.Equal(PlayInGrid.GifsAndVideos, f.AppSettings.Load().PlayInGrid);
        Assert.Equal((1, 1), (changed, closed));
        Assert.True(await vm.CanCloseAsync());
        Assert.Empty(f.Dialogs.Confirms);
    }

    [Fact]
    public async Task Play_while_scrolling_is_loaded_and_saved_with_the_app_settings()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        Assert.True(vm.PlayWhileScrolling);
        Assert.False(vm.IsDirty);
        f.AppSettings.Save(new AppSettings { PlayInGrid = PlayInGrid.GifsOnly });   // saved meanwhile

        vm.PlayWhileScrolling = false;
        Assert.True(vm.IsDirty);
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(new AppSettings { PlayInGrid = PlayInGrid.GifsOnly, PlayWhileScrolling = false }, f.AppSettings.Load());
        Assert.False((await f.OpenAsync()).PlayWhileScrolling);
    }

    [Fact]
    public async Task Play_while_scrolling_has_nothing_to_do_with_play_in_grid_off()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.True(vm.CanPlayWhileScrolling);

        vm.PlayInGrid = PlayInGrid.Off;

        Assert.False(vm.CanPlayWhileScrolling);
        Assert.Contains(nameof(vm.CanPlayWhileScrolling), told);
    }

    [Fact]
    public async Task Busy_library_message()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var closed = 0;
        vm.CloseRequested += () => closed++;
        vm.TrashDays = "45";
        vm.PlayInGrid = PlayInGrid.Off;

        using (await f.Host.Session.Maintenance.EnterExclusiveAsync(TestContext.Current.CancellationToken))
        {
            await vm.SaveCommand.ExecuteAsync(null);
        }

        Assert.Equal(Strings.SettingsBusy, vm.StatusText);
        Assert.Equal(30, f.Host.Session.Settings.TrashDays);
        Assert.Null(f.AppSettings.Load().PlayInGrid);
        Assert.Equal(0, closed);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task Argument_key_maps_to_field()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var target = Path.Combine(f.Library.Tmp.Path, "moving");
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO settings(key, value) VALUES ('files_root_move_pending', $t)";
            cmd.Parameters.AddWithValue("$t", target);
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        var vm = await f.OpenAsync();

        vm.BackupFolder = Path.Combine(target, "backups");
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(Strings.SettingsBackupInMove, vm.Errors["BackupFolder"]);
        Assert.Null(f.Host.Session.Settings.BackupFolder);
        await SettingsFixture.AssertRefusedAsync(vm, "BackupFolder");
        vm.BackupFolder = "";
        Assert.Empty(vm.Errors);
    }

    [Fact]
    public async Task Rebuild_enqueues_once()
    {
        await using var f = await SettingsFixture.CreateAsync();
        f.Host.Scheduler.Pause(ThumbnailService.RebuildJobType, "test");   // stays queued
        var vm = await f.OpenAsync();
        Assert.True(vm.RebuildThumbnailsCommand.CanExecute(null));

        await vm.RebuildThumbnailsCommand.ExecuteAsync(null);
        await vm.RebuildThumbnailsCommand.ExecuteAsync(null);

        Assert.False(vm.RebuildThumbnailsCommand.CanExecute(null));
        Assert.Single(f.Library.Rows("SELECT id FROM jobs WHERE type = 'thumbs_rebuild'"));
        var again = await f.OpenAsync();
        Assert.False(again.RebuildThumbnailsCommand.CanExecute(null));

        f.Host.Scheduler.Resume(ThumbnailService.RebuildJobType);
        await JobsFixture.WaitAsync(() => again.RebuildThumbnailsCommand.CanExecute(null), "the rebuild to finish");
    }

    [Fact]
    public async Task Escape_with_changes_asks()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        Assert.True(await vm.CanCloseAsync());
        Assert.Empty(f.Dialogs.Confirms);

        vm.TrashDays = "31";
        f.Dialogs.ConfirmAnswer = false;
        Assert.False(await vm.CanCloseAsync());
        f.Dialogs.ConfirmAnswer = true;
        Assert.True(await vm.CanCloseAsync());

        Assert.Equal(2, f.Dialogs.Confirms.Count);
        Assert.Equal(Strings.SettingsDiscardMessage, f.Dialogs.Confirms[0].Message);
        vm.TrashDays = "30";   // back to what it was
        Assert.False(vm.IsDirty);
    }

    // T20-a: a lowered cap applies at the save.
    [Fact]
    public async Task Lowering_the_cache_cap_evicts_at_once()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var store = f.Host.Session.Thumbs;
        var blob = new EncodedThumb(new byte[10 * 1024 * 1024], 768, 768);
        for (var i = 1; i <= 28; i++) await store.PutAsync(i, ThumbKind.T768, blob, "k");
        Assert.True(store.CachedBytes > 256L * 1024 * 1024);
        var vm = await f.OpenAsync();
        vm.ThumbCacheCapGb = 0.25m.ToString(CultureInfo.CurrentCulture);

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.InRange(store.CachedBytes, 1, 256L * 1024 * 1024);
    }

    // T20-d: a move that switched but left old copies says where they are.
    [Fact]
    public async Task A_move_with_cleanup_pending_names_the_old_folder()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var old = f.Library.FilesRoot;
        var vm = new MoveFilesRootViewModel(f.Host, Path.Combine(f.Library.Tmp.Path, "new"),
            (_, _, _, _) => Task.FromResult(new MoveResult(MoveOutcome.MovedCleanupPending, 1, old)), ImmediateUiDispatcher.Instance);

        await vm.RunAsync(TestContext.Current.CancellationToken);

        Assert.Equal(F(Strings.ToastMoveCleanupPending, old), vm.ResultText);
    }

    // T20-d: a rebuild that cannot be queued says so and can be tried again.
    [Fact]
    public async Task A_rebuild_that_cannot_be_queued_says_so()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        f.Library.Sql("CREATE TRIGGER no_rebuild BEFORE INSERT ON jobs BEGIN SELECT RAISE(ABORT, 'no room'); END");

        await vm.RebuildThumbnailsCommand.ExecuteAsync(null);

        Assert.StartsWith(F(Strings.ToastActionFailed, ""), vm.StatusText);
        Assert.Contains("no room", vm.StatusText, StringComparison.Ordinal);
        Assert.True(vm.RebuildThumbnailsCommand.CanExecute(null));
    }
}
