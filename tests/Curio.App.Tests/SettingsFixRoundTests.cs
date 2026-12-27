using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A move under an open settings window, a half-failed save, and a settings file with a number nobody knows.</summary>
public class SettingsFixRoundTests
{
    [Fact]
    public async Task A_backup_folder_typed_before_a_move_into_the_new_files_root_is_refused_after_it()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var target = Path.Combine(f.Library.Tmp.Path, "new-root");
        vm.BackupFolder = Path.Combine(target, "backups");
        Assert.Empty(vm.Errors);
        f.Dialogs.FolderAnswers.Enqueue(target);
        f.Dialogs.ConfirmAnswer = true;

        await vm.MoveFilesRootCommand.ExecuteAsync(null);

        Assert.Equal(target, vm.FilesRoot);
        Assert.Equal(Strings.SettingsBackupReserved, vm.BackupFolderError);
        await SettingsFixture.AssertRefusedAsync(vm, "BackupFolder");
    }

    // The move runs from somewhere else: the window hears nothing of it.
    [Fact]
    public async Task A_save_checks_the_backup_folder_against_the_files_root_of_now()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var target = Path.Combine(f.Library.Tmp.Path, "new-root");
        vm.BackupFolder = Path.Combine(target, "backups");
        vm.TrashDays = "7";
        await f.Host.Move.RunAsync(target, new Progress<double>(), TestContext.Current.CancellationToken);
        var closed = false;
        vm.CloseRequested += () => closed = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(Strings.SettingsBackupReserved, vm.BackupFolderError);
        Assert.False(closed);
        Assert.Null(f.Host.Session.Settings.BackupFolder);
        Assert.Equal(30, f.Host.Session.Settings.TrashDays);
    }

    [Fact]
    public async Task A_save_whose_app_settings_part_fails_still_announces_the_library_part()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var raised = 0;
        var closed = false;
        f.Host.SettingsChanged += () => raised++;
        vm.CloseRequested += () => closed = true;
        vm.TrashDays = "7";
        vm.PlayInGrid = PlayInGrid.Off;
        Directory.CreateDirectory(Path.Combine(f.Library.Tmp.Path, "settings.json.tmp"));   // the save cannot write

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(7, f.Host.Session.Settings.TrashDays);
        Assert.Equal(1, raised);
        Assert.False(closed);
        Assert.StartsWith(string.Format(CultureInfo.CurrentCulture, Strings.SettingsPlaySaveFailed, ""), vm.StatusText);

        // What the library took is no longer a change; the play setting still is.
        vm.PlayInGrid = null;
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task An_unknown_play_setting_number_in_the_file_is_the_default()
    {
        await using var f = await SettingsFixture.CreateAsync();
        f.AppSettings.Save(new AppSettings { PlayInGrid = (PlayInGrid)7, DeleteOriginals = true });

        Assert.Null(f.AppSettings.Load().PlayInGrid);
        Assert.True(f.AppSettings.Load().DeleteOriginals);
        var vm = await f.OpenAsync();
        Assert.Equal(Strings.SettingsPlayFollowWindows, vm.SelectedPlayOption.Text);
    }
}
