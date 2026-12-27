using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>"Light or dark" in Settings: applied when picked, kept by Save, undone by everything else.</summary>
public sealed class AppearanceTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A settings window over a library, with a theme service that writes to the fixture's own file.</summary>
    private sealed class Opened : IAsyncDisposable
    {
        public required SettingsFixture Fixture { get; init; }

        public required ThemeService Themes { get; init; }

        public required SettingsViewModel Model { get; init; }

        public required SettingsWindow Window { get; init; }

        public required Window Owner { get; init; }

        public Task Closed { get; private set; } = Task.CompletedTask;

        public static async Task<Opened> CreateAsync(ThemeMode mode = ThemeMode.Dark)
        {
            var fixture = await SettingsFixture.CreateAsync();
            var themes = new ThemeService(Application.Current!, fixture.AppSettings);
            themes.Apply("curio", mode);
            themes.Save();
            var ui = fixture.Ui with { Themes = themes };
            var model = new SettingsViewModel(fixture.Host, ui);
            await model.SettledAsync();
            var owner = new Window { Width = 900, Height = 560 };
            owner.Show();
            var window = new SettingsWindow { DataContext = model };
            var opened = new Opened { Fixture = fixture, Themes = themes, Model = model, Window = window, Owner = owner };
            opened.Closed = window.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            return opened;
        }

        public string Stored => Fixture.AppSettings.Load().ThemeMode;

        public void Pick(ThemeMode mode)
        {
            var box = Named<ListBox>(Window, "ModeBox");
            box.SelectedItem = Model.Appearance.Modes.Single(m => m.Value == mode);
            Dispatcher.UIThread.RunJobs();
        }

        public ThemeMode Shown => ((ModeOption)Named<ListBox>(Window, "ModeBox").SelectedItem!).Value;

        public async Task EndAsync() => await Closed.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            Owner.Close();
            await Model.CloseAsync();
            await Fixture.DisposeAsync();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    private static T Named<T>(Window window, string name) where T : Control =>
        window.GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static void Click(Window window, string name)
    {
        var button = Named<Button>(window, name);
        button.Focus();
        window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("escape")]
    [InlineData("close")]
    public async Task A_mode_applies_at_once_and_Cancel_goes_back(string way)
    {
        await using var o = await Opened.CreateAsync();
        Assert.Equal(ThemeMode.Dark, o.Shown);

        o.Pick(ThemeMode.Light);

        Assert.False(o.Themes.IsDark);
        Assert.Equal("dark", o.Stored);

        switch (way)
        {
            case "cancel": Click(o.Window, "CancelButton"); break;
            case "close": o.Window.Close(); break;
            default: o.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); break;
        }

        await o.EndAsync();
        Assert.True(o.Themes.IsDark);
        Assert.Equal(ThemeMode.Dark, o.Themes.Mode);
        Assert.Equal("dark", o.Stored);
    }

    [AvaloniaFact]
    public async Task The_library_closing_goes_back_too()
    {
        await using var o = await Opened.CreateAsync();
        o.Pick(ThemeMode.Light);

        await o.Model.CloseAsync();
        await o.EndAsync();

        Assert.True(o.Themes.IsDark);
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Light, "light")]
    [InlineData(ThemeMode.System, "system")]
    public async Task Save_keeps_the_mode(ThemeMode mode, string word)
    {
        await using var o = await Opened.CreateAsync();
        o.Pick(mode);

        Click(o.Window, "SaveButton");
        await o.EndAsync();

        Assert.Equal(mode, o.Themes.Mode);
        Assert.Equal(word, o.Stored);
    }

    [AvaloniaFact]
    public async Task Changing_only_the_mode_asks_nothing_on_Cancel()
    {
        await using var o = await Opened.CreateAsync();
        o.Pick(ThemeMode.Light);

        Click(o.Window, "CancelButton");
        await o.EndAsync();

        Assert.Empty(o.Fixture.Dialogs.Confirms);
    }

    [AvaloniaFact]
    public async Task With_other_changes_the_question_keeps_the_mode_until_they_are_discarded()
    {
        await using var o = await Opened.CreateAsync();
        o.Pick(ThemeMode.Light);
        o.Model.TrashDays = "7";
        o.Fixture.Dialogs.ConfirmAnswer = false;

        o.Window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.True(o.Window.IsVisible);
        Assert.False(o.Themes.IsDark);

        o.Fixture.Dialogs.ConfirmAnswer = true;
        o.Window.Close();
        await o.EndAsync();
        Assert.True(o.Themes.IsDark);
    }

    [AvaloniaFact]
    public async Task The_header_button_and_Settings_agree()
    {
        await using var o = await Opened.CreateAsync();

        // What the header's button does.
        o.Themes.Toggle();
        await o.Themes.Written;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(ThemeMode.Light, o.Shown);
        Assert.Equal("light", o.Stored);
        // It was kept by the button: Cancel does not take it back.
        o.Pick(ThemeMode.System);
        Click(o.Window, "CancelButton");
        await o.EndAsync();
        Assert.Equal(ThemeMode.Light, o.Themes.Mode);
        Assert.Equal("light", o.Stored);
    }

    [AvaloniaFact]
    public async Task A_closed_window_no_longer_listens_to_the_theme()
    {
        await using var o = await Opened.CreateAsync();
        var listening = o.Themes.Listeners;

        o.Window.Close();
        await o.EndAsync();

        Assert.True(o.Themes.Listeners < listening);
    }

    [AvaloniaFact]
    public async Task Save_writes_back_nothing_it_did_not_change()
    {
        await using var o = await Opened.CreateAsync();
        o.Model.PlayWhileScrolling = false;
        // Written by others while the window is open.
        o.Fixture.AppSettings.Update(s => s with
        {
            LastLibraryPath = "/elsewhere", IncludeSubfolders = false, ExportPattern = "{hash}", DeleteOriginals = true,
        });
        o.Themes.Toggle();
        await o.Themes.Written;
        Dispatcher.UIThread.RunJobs();

        Click(o.Window, "SaveButton");
        await o.EndAsync();

        var stored = o.Fixture.AppSettings.Load();
        Assert.False(stored.PlayWhileScrolling);
        Assert.Equal("/elsewhere", stored.LastLibraryPath);
        Assert.False(stored.IncludeSubfolders);
        Assert.Equal("{hash}", stored.ExportPattern);
        Assert.True(stored.DeleteOriginals);
        Assert.Equal("light", stored.ThemeMode);
    }

    [AvaloniaFact]
    public async Task Switching_mode_restyles_open_dialogs_and_keeps_their_text()
    {
        await using var o = await Opened.CreateAsync();
        var name = new TagNameDialog
        {
            DataContext = new FolderNameViewModel(Strings.FoldersRename, "New name.", Strings.CommonSave, "Paintings"),
        };
        _ = name.ShowDialog(o.Window);
        Dispatcher.UIThread.RunJobs();
        var typed = name.GetVisualDescendants().OfType<TextBox>().Single();
        typed.Text = "Ukiyo-e";
        o.Model.TrashDays = "41";
        Color Fill(Window w) => ((ISolidColorBrush)w.Background!).Color;
        var dark = (Fill(o.Window), Fill(name));

        o.Themes.Toggle();
        await o.Themes.Written;
        Dispatcher.UIThread.RunJobs();

        Assert.NotEqual(dark.Item1, Fill(o.Window));
        Assert.NotEqual(dark.Item2, Fill(name));
        Assert.Equal(ThemeVariant.Light, name.ActualThemeVariant);
        Assert.Equal("Ukiyo-e", typed.Text);
        Assert.Equal("41", Named<TextBox>(o.Window, "TrashDaysBox").Text);
        name.Close();
    }
}
