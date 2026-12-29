using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The theme and "Light or dark" in Settings: applied when picked, kept by Save, undone by everything else.</summary>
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

        public static async Task<Opened> CreateAsync(ThemeMode mode = ThemeMode.Dark,
            Func<SettingsFixture, AppSettingsStore>? store = null)
        {
            var fixture = await SettingsFixture.CreateAsync();
            var themes = new ThemeService(Application.Current!, store?.Invoke(fixture) ?? fixture.AppSettings);
            themes.Apply("curio", mode);
            await themes.SaveAsync();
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

        public string StoredTheme => Fixture.AppSettings.Load().Theme;

        public ListBox ThemeBox => Named<ListBox>(Window, "ThemeBox");

        public void PickTheme(string key)
        {
            ThemeBox.SelectedItem = Model.Appearance.Themes.Single(t => t.Key == key);
            Dispatcher.UIThread.RunJobs();
        }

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

    private const string Night = "silver-palace";

    [AvaloniaTheory]
    [InlineData("cancel")]
    [InlineData("escape")]
    public async Task Picking_a_theme_shows_it_at_once_and_cancel_brings_the_old_one_back(string way)
    {
        await using var o = await Opened.CreateAsync();
        Assert.Equal("curio", ((ThemeEntry)o.ThemeBox.SelectedItem!).Key);

        o.PickTheme(Night);

        Assert.Equal(Night, o.Themes.Theme);
        Assert.Equal("curio", o.StoredTheme);

        if (way == "cancel") Click(o.Window, "CancelButton");
        else o.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);

        await o.EndAsync();
        Assert.Equal(("curio", ThemeMode.Dark), (o.Themes.Theme, o.Themes.Mode));
        Assert.Equal("curio", o.StoredTheme);
        Assert.Empty(o.Fixture.Dialogs.Confirms);
    }

    [AvaloniaFact]
    public async Task Save_keeps_the_theme_for_the_next_start()
    {
        await using var o = await Opened.CreateAsync();
        o.PickTheme(Night);

        Click(o.Window, "SaveButton");
        await o.EndAsync();

        Assert.Equal(Night, o.StoredTheme);
        App.Themes.Apply("curio", ThemeMode.System);
        var next = new ThemeService(Application.Current!, o.Fixture.AppSettings);
        next.ApplyStored();
        Assert.Equal(Night, next.Theme);
    }

    [AvaloniaFact]
    public async Task A_night_only_theme_keeps_the_chosen_mode()
    {
        await using var o = await Opened.CreateAsync(ThemeMode.Light);
        var modes = Named<ListBox>(o.Window, "ModeBox");
        var note = Named<TextBlock>(o.Window, "ModeNote");
        Assert.False(note.IsVisible);

        o.PickTheme(Night);

        Assert.True(o.Themes.IsDark);
        Assert.False(modes.IsEffectivelyEnabled);
        Assert.Equal(ThemeMode.Light, o.Shown);
        Assert.True(note.IsVisible);
        Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.ThemeNoLight, Strings.ThemeSilverPalace), note.Text);

        Click(o.Window, "SaveButton");
        await o.EndAsync();
        Assert.Equal((Night, "light"), (o.StoredTheme, o.Stored));

        o.Themes.Apply("curio", o.Themes.Mode);
        Assert.False(o.Themes.IsDark);
    }

    [AvaloniaFact]
    public async Task Arrow_keys_pick_and_enter_saves()
    {
        await using var o = await Opened.CreateAsync();
        var first = (ListBoxItem)o.ThemeBox.ContainerFromIndex(0)!;
        first.Focus(NavigationMethod.Tab);

        void Press(Key key, PhysicalKey physical)
        {
            o.Window.KeyPress(key, RawInputModifiers.None, physical, null);
            if (o.Window.IsVisible) o.Window.KeyRelease(key, RawInputModifiers.None, physical, null);
            Dispatcher.UIThread.RunJobs();
        }

        Press(Key.Right, PhysicalKey.ArrowRight);

        Assert.Equal(Night, o.Themes.Theme);
        Assert.Same(o.ThemeBox.ContainerFromIndex(1), o.Window.FocusManager!.GetFocusedElement());
        Assert.Contains(":focus-visible", o.ThemeBox.ContainerFromIndex(1)!.Classes);

        Press(Key.Left, PhysicalKey.ArrowLeft);
        Assert.Equal("curio", o.Themes.Theme);
        Assert.Same(o.ThemeBox.ContainerFromIndex(0), o.Window.FocusManager!.GetFocusedElement());

        Press(Key.Right, PhysicalKey.ArrowRight);
        Press(Key.Enter, PhysicalKey.Enter);
        await o.EndAsync();
        Assert.Equal(Night, o.StoredTheme);
    }

    [AvaloniaFact]
    public async Task A_click_picks_a_theme_and_the_focus_stays_on_the_list()
    {
        await using var o = await Opened.CreateAsync();
        var card = (ListBoxItem)o.ThemeBox.ContainerFromIndex(1)!;
        var at = card.TranslatePoint(new Point(40, 40), o.Window)!.Value;

        o.Window.MouseDown(at, MouseButton.Left);
        o.Window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Night, o.Themes.Theme);
        var focused = o.Window.FocusManager!.GetFocusedElement();
        Assert.Same(o.ThemeBox.ContainerFromIndex(1), focused);
        Assert.DoesNotContain(":focus-visible", ((Control)focused!).Classes);
    }

    [AvaloniaFact]
    public async Task A_theme_says_its_name_and_that_it_is_night_only()
    {
        await using var o = await Opened.CreateAsync();

        var items = Enumerable.Range(0, o.ThemeBox.ItemCount).Select(i => (ListBoxItem)o.ThemeBox.ContainerFromIndex(i)!).ToArray();

        Assert.Equal([Strings.ThemeCurio, Strings.ThemeSilverPalace, Strings.ThemeEndfield], items.Select(AutomationProperties.GetName));
        Assert.Equal([null, Strings.ThemeNightOnly, null], items.Select(AutomationProperties.GetHelpText));
        Assert.Equal(Strings.ThemeHeading, AutomationProperties.GetName(o.ThemeBox));
    }

    [AvaloniaFact]
    public void Every_theme_has_a_picture_that_opens()
    {
        foreach (var entry in ThemeList.All)
        {
            using var stream = AssetLoader.Open(new Uri(entry.Picture));
            Assert.InRange(stream.Length, 1, 60 * 1024);
            using var picture = new Bitmap(stream);
            Assert.Equal(new PixelSize(656, 410), picture.PixelSize);
            Assert.Equal(entry.Create().HasLight, entry.HasLight);
        }
    }

    // The settings file held by another program: a write tries again until <see cref="Release"/>.
    private sealed class Locked : IDisposable
    {
        private readonly ManualResetEventSlim _go = new();
        private FileStream? _held;
        private string _path = "";

        public AppSettingsStore Store(SettingsFixture f)
        {
            _path = Path.Combine(f.Library.Tmp.Path, "settings.json");
            return new AppSettingsStore(_path) { Wait = _ => _go.Wait(TimeSpan.FromSeconds(10)) };
        }

        public void Hold() => _held = new FileStream(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        /// <summary>The writes go through, or with <paramref name="free"/> false give up.</summary>
        public void Release(bool free = true)
        {
            if (free) Free();
            _go.Set();
        }

        public void Free() => _held?.Dispose();

        public void Dispose()
        {
            Free();
            _go.Set();
        }
    }

    private static async Task WrittenAsync(ThemeService themes)
    {
        await themes.Written.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Dispatcher.UIThread.RunJobs();
    }

    private static void AssertSame(Opened o, ThemeMode mode, string word)
    {
        Assert.Equal(("curio", mode), o.Themes.Stored);
        Assert.Equal(("curio", mode), (o.Themes.Theme, o.Themes.Mode));
        Assert.Equal(("curio", word), (o.StoredTheme, o.Stored));
    }

    // ts-2t3, however the window goes, with the write done or given up after that.
    [AvaloniaTheory]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    [InlineData("escape", true)]
    [InlineData("close", true)]
    [InlineData("library", true)]
    [InlineData("library", false)]
    public async Task Cancel_waits_for_the_theme_buttons_write(string way, bool written)
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        locked.Hold();
        o.Themes.Toggle();

        var closing = Task.CompletedTask;
        switch (way)
        {
            case "cancel": Click(o.Window, "CancelButton"); break;
            case "close": o.Window.Close(); break;
            case "library": closing = o.Model.CloseAsync(); break;
            default: o.Window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null); break;
        }

        await o.EndAsync();
        await closing;
        // Nothing waited for the file, and what is about to be stored shows.
        Assert.False(o.Themes.Written.IsCompleted);
        Assert.Equal(ThemeMode.Light, o.Themes.Mode);

        locked.Release(written);
        await WrittenAsync(o.Themes);
        locked.Free();

        if (written) AssertSame(o, ThemeMode.Light, "light");
        else AssertSame(o, ThemeMode.Dark, "dark");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Cancel_after_a_pick_goes_to_what_the_button_stores(bool written)
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        locked.Hold();
        o.Themes.Toggle();
        o.PickTheme(Night);

        Click(o.Window, "CancelButton");
        await o.EndAsync();
        locked.Release(written);
        await WrittenAsync(o.Themes);
        locked.Free();

        if (written) AssertSame(o, ThemeMode.Light, "light");
        else AssertSame(o, ThemeMode.Dark, "dark");
    }

    // Stored and shown are alike here, with two writes still to come.
    [AvaloniaFact]
    public async Task Cancel_after_two_presses_of_the_theme_button()
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        locked.Hold();
        o.Themes.Toggle();
        o.Themes.Toggle();

        Click(o.Window, "CancelButton");
        await o.EndAsync();
        locked.Release();
        await WrittenAsync(o.Themes);

        AssertSame(o, ThemeMode.Dark, "dark");
    }

    // The older write succeeds and the newer one fails: what the first stored shows.
    [AvaloniaFact]
    public async Task Cancel_after_two_presses_when_only_the_first_write_succeeds()
    {
        await using var o = await Opened.CreateAsync();
        using var go = new ManualResetEventSlim();
        var writes = 0;
        o.Themes.BeforeWrite = () =>
        {
            if (++writes == 1) go.Wait(TimeSpan.FromSeconds(10));
            else throw new IOException("held");
        };
        o.Themes.Toggle();
        o.Themes.Toggle();

        Click(o.Window, "CancelButton");
        await o.EndAsync();
        go.Set();
        await WrittenAsync(o.Themes);

        AssertSame(o, ThemeMode.Light, "light");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Settings_opened_again_while_the_buttons_write_runs(bool written)
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        Click(o.Window, "CancelButton");
        await o.EndAsync();
        locked.Hold();
        o.Themes.Toggle();

        var model = new SettingsViewModel(o.Fixture.Host, o.Fixture.Ui with { Themes = o.Themes });
        await model.SettledAsync();
        var window = new SettingsWindow { DataContext = model };
        var closed = window.ShowDialog(o.Owner);
        Dispatcher.UIThread.RunJobs();
        try
        {
            Named<ListBox>(window, "ThemeBox").SelectedItem = model.Appearance!.Themes.Single(t => t.Key == Night);
            Dispatcher.UIThread.RunJobs();
            Click(window, "CancelButton");
            await closed.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            locked.Release(written);
            await WrittenAsync(o.Themes);
            locked.Free();

            if (written) AssertSame(o, ThemeMode.Light, "light");
            else AssertSame(o, ThemeMode.Dark, "dark");
        }
        finally
        {
            window.Close();
            await model.CloseAsync();
        }
    }

    // What would be changed while Save runs would be lost with the window: nothing but Cancel takes a change.
    [AvaloniaTheory]
    [InlineData("card")]
    [InlineData("SaveButton")]
    public async Task While_Save_writes_the_sections_take_nothing(string from)
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        o.PickTheme(Night);
        var sections = Named<SettingsSections>(o.Window, "Sections");
        var card = (Control)o.ThemeBox.ContainerFromIndex(o.ThemeBox.SelectedIndex)!;
        var focused = from == "card" ? card : Named<Button>(o.Window, from);
        focused.Focus(NavigationMethod.Tab);
        locked.Hold();
        o.Window.Enter.Now = () => Environment.TickCount64 + 5000;   // no Enter held over from the opening

        if (from == "card") o.Window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        else Click(o.Window, from);
        Dispatcher.UIThread.RunJobs();

        Assert.False(sections.IsEffectivelyEnabled);
        Assert.True(Named<Button>(o.Window, "CancelButton").IsEffectivelyEnabled);

        locked.Release(false);
        await o.Model.SaveCommand.ExecutionTask!.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await WrittenAsync(o.Themes);
        locked.Free();

        Assert.True(sections.IsEffectivelyEnabled);
        Assert.Same(focused, o.Window.FocusManager!.GetFocusedElement());
    }

    [AvaloniaFact]
    public async Task A_write_that_fails_in_any_way_is_told_and_not_thrown()
    {
        await using var o = await Opened.CreateAsync();
        o.Themes.BeforeWrite = () => throw new InvalidOperationException("broken");

        o.Themes.Toggle();
        await WrittenAsync(o.Themes);   // the app waits for this when it ends

        Assert.Equal("broken", await o.Themes.SaveAsync());
        Assert.Equal(("curio", ThemeMode.Dark), o.Themes.Stored);
        o.Themes.BeforeWrite = null;
    }

    // What is shown after Cancel is not taken back when the write it waited for ends.
    [AvaloniaFact]
    public async Task A_choice_made_after_Cancel_stays()
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        locked.Hold();
        o.Themes.Toggle();
        Click(o.Window, "CancelButton");
        await o.EndAsync();

        o.Themes.Apply(Night, ThemeMode.System);
        locked.Release();
        await WrittenAsync(o.Themes);

        Assert.Equal((Night, ThemeMode.System), (o.Themes.Theme, o.Themes.Mode));
        Assert.Equal(("curio", ThemeMode.Light), o.Themes.Stored);
    }

    // Cancel's late correction, when the button's write failed, does not come over a save asked for since.
    [AvaloniaFact]
    public async Task A_save_asked_after_Cancel_is_not_taken_back_by_it()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        using var first = new ManualResetEventSlim();
        using var second = new ManualResetEventSlim();
        using var go = new ManualResetEventSlim();
        var waits = 0;
        var store = new AppSettingsStore(path)
        {
            Wait = _ =>
            {
                // A write waits four times before it gives up: the fifth wait is the next write's first.
                var wait = ++waits;
                if (wait == 1) first.Wait(TimeSpan.FromSeconds(10));
                if (wait != 5) return;
                second.Set();
                go.Wait(TimeSpan.FromSeconds(10));
            },
        };
        store.Save(new AppSettings { ThemeMode = "dark" });
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.ApplyStored();
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                themes.Toggle();
                themes.Revert();
                var save = themes.SaveAsync();
                first.Set();
                Assert.True(second.Wait(TimeSpan.FromSeconds(10), Ct));
                Dispatcher.UIThread.RunJobs();   // the correction of the Cancel
                Assert.Equal(ThemeMode.Light, themes.Mode);
            }

            go.Set();
            await WrittenAsync(themes);
            Assert.Equal((ThemeMode.Light, ThemeMode.Light), (themes.Mode, themes.Stored.Mode));
            Assert.Equal("light", store.Load().ThemeMode);
        }
        finally
        {
            first.Set();
            go.Set();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public async Task Save_after_the_theme_button_does_not_wait_on_the_UI_thread_and_takes_one_press()
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        locked.Hold();
        o.Themes.Toggle();
        o.PickTheme(Night);

        Click(o.Window, "SaveButton");

        Assert.True(o.Window.IsVisible);
        Assert.False(o.Model.SaveCommand.CanExecute(null));
        locked.Release();
        await o.EndAsync();
        await WrittenAsync(o.Themes);
        Assert.Equal((Night, ThemeMode.Light), o.Themes.Stored);
        Assert.Equal((Night, "light"), (o.StoredTheme, o.Stored));
        Assert.Equal(Night, o.Themes.Theme);
    }

    // The window closed while Save still wrote: what Save asked to keep shows, unless it could not be written.
    [AvaloniaTheory]
    [InlineData("cancel", true)]
    [InlineData("cancel", false)]
    [InlineData("library", true)]
    [InlineData("library", false)]
    public async Task Closing_while_Save_writes(string way, bool written)
    {
        using var locked = new Locked();
        await using var o = await Opened.CreateAsync(store: locked.Store);
        o.PickTheme(Night);
        locked.Hold();
        var save = o.Model.SaveCommand.ExecuteAsync(null);

        var closing = Task.CompletedTask;
        if (way == "cancel") Click(o.Window, "CancelButton");
        else closing = o.Model.CloseAsync();
        await o.EndAsync();
        Assert.Equal(Night, o.Themes.Theme);

        locked.Release(written);
        await save;
        await closing;
        await WrittenAsync(o.Themes);
        locked.Free();

        var theme = written ? Night : "curio";
        Assert.Equal(theme, o.Themes.Theme);
        Assert.Equal(theme, o.Themes.Stored.Theme);
        Assert.Equal(theme, o.StoredTheme);
    }
}
