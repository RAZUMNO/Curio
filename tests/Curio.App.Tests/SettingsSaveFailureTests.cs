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
        var themes = Themes(f);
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
        var themes = Themes(f);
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
    public void A_header_button_save_that_fails_keeps_the_mode_and_is_not_announced_as_saved()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        var themes = new ThemeService(Application.Current!, new AppSettingsStore(path));
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            var saved = 0;
            themes.Saved += () => saved++;
            Directory.CreateDirectory(path + ".tmp");

            themes.Toggle();

            Assert.Equal(ThemeMode.Light, themes.Mode);
            Assert.Equal(0, saved);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    private static ThemeService Themes(SettingsFixture f)
    {
        var themes = new ThemeService(Application.Current!, f.AppSettings);
        themes.Apply("curio", ThemeMode.Dark);
        themes.Save();
        return themes;
    }
}
