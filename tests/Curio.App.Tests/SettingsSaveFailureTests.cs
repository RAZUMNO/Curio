using System.Globalization;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>A light or dark that was saved stays saved, and a settings file that cannot be read or written says so.</summary>
public sealed class SettingsSaveFailureTests
{
    [AvaloniaFact]
    public async Task A_mode_saved_stays_when_the_library_closes_during_the_save()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var themes = await Themes(f);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        await vm.SettledAsync();
        try
        {
            vm.Appearance!.Mode = ThemeMode.Light;
            vm.TrashDays = "7";

            var save = vm.SaveCommand.ExecuteAsync(null);
            var close = vm.CloseAsync();   // before the library answers
            await save;
            await close;

            Assert.Equal(ThemeMode.Light, themes.Mode);
            Assert.Equal("light", f.AppSettings.Load().ThemeMode);
        }
        finally
        {
            await vm.CloseAsync();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public async Task A_mode_that_cannot_be_written_keeps_Settings_open_and_says_so()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var themes = await Themes(f);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        await vm.SettledAsync();
        var closed = false;
        vm.CloseRequested += () => closed = true;
        var blocked = Path.Combine(f.Library.Tmp.Path, "settings.json.tmp");
        try
        {
            vm.Appearance!.Mode = ThemeMode.Light;
            Directory.CreateDirectory(blocked);   // the save cannot write

            await vm.SaveCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(closed);
            Assert.StartsWith(string.Format(CultureInfo.CurrentCulture, Strings.SettingsSaveFailed, ""), vm.StatusText);
            Assert.True(vm.Appearance.IsDirty);

            Directory.Delete(blocked);
            await vm.SaveCommand.ExecuteAsync(null);

            Assert.True(closed);
            Assert.Equal("light", f.AppSettings.Load().ThemeMode);
        }
        finally
        {
            await vm.CloseAsync();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public async Task A_header_button_save_that_fails_keeps_the_mode_and_is_not_announced_as_saved()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var themes = new ThemeService(Application.Current!, new AppSettingsStore(path));
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            await themes.SaveAsync();
            Directory.CreateDirectory(path + ".tmp");

            themes.Toggle();
            await themes.Written;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(ThemeMode.Light, themes.Mode);
            Assert.Equal(("curio", ThemeMode.Dark), themes.Stored);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // The header's button could not write light: Settings, opened after that, still has it to write.
    [AvaloniaFact]
    public async Task A_mode_the_header_button_could_not_write_is_saved_from_Settings()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var themes = await Themes(f);
        var blocked = Path.Combine(f.Library.Tmp.Path, "settings.json.tmp");
        Directory.CreateDirectory(blocked);
        SettingsViewModel? vm = null;
        try
        {
            themes.Toggle();
            await themes.Written;
            Dispatcher.UIThread.RunJobs();
            Directory.Delete(blocked);

            vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
            await vm.SettledAsync();
            Assert.True(vm.Appearance.IsDirty);

            await vm.SaveCommand.ExecuteAsync(null);

            Assert.Equal("light", f.AppSettings.Load().ThemeMode);
            Assert.False(vm.Appearance.IsDirty);
        }
        finally
        {
            if (vm is not null) await vm.CloseAsync();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // Stored is what the file holds: what was read, then the last write that worked.
    [AvaloniaFact]
    public async Task What_is_stored_follows_the_reads_and_the_writes_that_worked()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var store = new AppSettingsStore(path);
        store.Save(new AppSettings { ThemeMode = "dark" });
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.ApplyStored();
            Assert.Equal(("curio", ThemeMode.Dark), themes.Stored);

            themes.Toggle();
            await themes.Written;
            Directory.CreateDirectory(path + ".tmp");
            themes.Toggle();   // cannot be written
            await themes.Written;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(("curio", ThemeMode.Light), themes.Stored);
            Assert.Equal("light", store.Load().ThemeMode);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // A write of the button reported late does not take the place of a newer save.
    [AvaloniaFact]
    public async Task A_late_report_of_an_older_write_does_not_undo_a_newer_one()
    {
        using var tmp = new TempDir();
        var themes = new ThemeService(Application.Current!, new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            themes.Toggle();
            themes.Apply("curio", ThemeMode.System);
            await themes.SaveAsync();   // behind the button's write
            await themes.Written;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(("curio", ThemeMode.System), themes.Stored);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // The write, with its retries, is off the UI thread, and the presses are written in their order.
    [AvaloniaFact]
    public async Task The_theme_button_does_not_wait_for_a_locked_settings_file()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        using var free = new ManualResetEventSlim();
        using var tried = new ManualResetEventSlim();
        var store = new AppSettingsStore(path)
        {
            Wait = _ =>
            {
                tried.Set();
                free.Wait(TimeSpan.FromSeconds(10));
            },
        };
        store.Save(new AppSettings());
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

            themes.Toggle();
            themes.Toggle();

            Assert.False(themes.Written.IsCompleted);
            Assert.Equal(ThemeMode.Dark, themes.Mode);
            Assert.True(tried.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken));   // it met the lock
            held.Dispose();
            free.Set();
            await themes.Written.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.Equal("dark", store.Load().ThemeMode);   // the second press, written last
        }
        finally
        {
            free.Set();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    private static async Task<ThemeService> Themes(SettingsFixture f)
    {
        var themes = new ThemeService(Application.Current!, f.AppSettings);
        themes.Apply("curio", ThemeMode.Dark);
        await themes.SaveAsync();
        return themes;
    }
}
