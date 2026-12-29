using System.Net;
using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Online.Downloads;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The font a theme offers for download. A stand-in of Curio's own takes the place of the game's.</summary>
public sealed class ThemeFontsTests : IDisposable
{
    private readonly FontRig _rig = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _rig.Dispose();

    [AvaloniaFact]
    public async Task Picking_the_theme_asks_once()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);

        await Save("curio");
        await Save("silver-palace");
        Assert.Empty(f.Dialogs.FontQuestions);

        await Save("endfield");
        var question = Assert.Single(f.Dialogs.FontQuestions);
        Assert.Contains("HarmonyOS Sans", question.Message);
        Assert.Contains("OpenHarmony", question.Message);
        Assert.Contains("Huawei", question.Message);
        Assert.Contains("Google Sans", question.Message);
        Assert.Equal((Strings.FontDownload, Strings.FontUseBuiltIn), (question.ConfirmText, question.CancelText));

        await Save("endfield");
        // After a restart: a new service over the same settings file.
        themes = _rig.Themes(_rig.Fonts(), f.AppSettings);
        await Save("curio");
        await Save("endfield");

        Assert.Single(f.Dialogs.FontQuestions);
        Assert.Equal("stand-in", f.AppSettings.Load().FontsAsked);
        Assert.Empty(_rig.Requests);

        async Task Save(string theme)
        {
            var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
            vm.Appearance.Theme = theme;
            await vm.SaveCommand.ExecuteAsync(null);
            await vm.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task A_yes_downloads_and_the_theme_takes_the_font()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        f.Dialogs.FontAnswer = true;
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        vm.Appearance.Theme = "endfield";
        var closed = false;
        vm.CloseRequested += () => closed = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.True(closed);
        await fonts.DownloadAsync(_rig.Font);
        Assert.Equal(FontState.Ready, fonts.State(_rig.Font));
        Assert.Equal(_rig.Font.Files.Prepend(_rig.Font.Licence).Select(file => file.Address), _rig.Requests);
        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
        Assert.Empty(((FakeToastService)f.Ui.Toasts).Shown);
        await vm.CloseAsync();
    }

    // Settings is closed by the time the download the question started can fail.
    [AvaloniaFact]
    public async Task A_download_from_the_question_that_fails_is_told()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        f.Dialogs.FontAnswer = true;
        var go = new TaskCompletionSource();
        _rig.Hold = _ => go.Task;
        _rig.Answer = _ => new HttpResponseMessage(HttpStatusCode.NotFound);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        vm.Appearance.Theme = "endfield";

        await vm.SaveCommand.ExecuteAsync(null);
        await vm.CloseAsync();
        var toasts = (FakeToastService)f.Ui.Toasts;
        Assert.Empty(toasts.Shown);
        var running = fonts.DownloadAsync(_rig.Font);
        go.SetResult();
        await running;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("The font could not be downloaded. The server had a problem. Try again later.", Assert.Single(toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task Nothing_is_fetched_without_a_yes()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        themes.ApplyStored();

        // Picked, then cancelled.
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        vm.Appearance.Theme = "endfield";
        Assert.True(vm.Appearance.HasFont);
        vm.LeaveAppearance();
        await vm.CloseAsync();

        // Saved, and the question closed with Esc, in the real dialog.
        var owner = new Window();
        owner.Show();
        try
        {
            var dialog = new ConfirmDialog(new FontQuestion("title", "message", Strings.FontDownload, Strings.FontUseBuiltIn,
                Strings.FontLicenceRead, () => Task.CompletedTask));
            var answer = dialog.ShowDialog<bool>(owner);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.FindControl<Button>("ConfirmButton")!.IsDefault);
            dialog.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
            Assert.False(await answer.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        }
        finally
        {
            owner.Close();
        }

        themes.Apply("endfield", ThemeMode.Dark);
        Assert.Empty(_rig.Requests);
        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
    }

    [AvaloniaFact]
    public async Task The_open_window_takes_the_font()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var text = new TextBlock { Text = "HHHH", FontWeight = FontWeight.Medium };
        var button = new Button { Content = "Ω Д" };
        var heading = new TextBlock { Text = "H", Classes = { "title" } };
        var window = new Window { Content = new StackPanel { Children = { text, button, heading } } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Google Sans", FaceOf(text).FamilyName);
            var before = text.TextLayout.Width;

            await fonts.DownloadAsync(_rig.Font);
            Dispatcher.UIThread.RunJobs();

            foreach (var block in new[] { text, heading })
            {
                Assert.StartsWith("Golos Text", FaceOf(block).FamilyName);
            }

            Assert.Equal((FontWeight.Medium, FontSimulations.None), (FaceOf(text).Weight, FaceOf(text).FontSimulations));
            Assert.NotEqual(before, text.TextLayout.Width);
            // The pack's own list stays behind the font, for the letters it lacks.
            var family = button.FontFamily;
            Assert.Equal("Golos Text", family.Name);
            Assert.Contains("Google Sans", family.FamilyNames);
            Assert.Contains("Segoe UI", family.FamilyNames);
        }
        finally
        {
            window.Close();
        }
    }

    // Each weight by the bytes of its own file, as they are on disk: the licence allows no changed font. There is no file
    // of weight 600, so the next heavier one draws it.
    [AvaloniaTheory]
    [InlineData(FontWeight.Normal, "Regular")]
    [InlineData(FontWeight.Medium, "Medium")]
    [InlineData(FontWeight.SemiBold, "Bold")]
    [InlineData(FontWeight.Bold, "Bold")]
    public async Task A_weight_is_drawn_by_its_own_file_unchanged(FontWeight weight, string file)
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        await fonts.DownloadAsync(_rig.Font);

        var face = Face(weight);

        Assert.Equal(FontSimulations.None, face.FontSimulations);
        Assert.True(face.PlatformTypeface.TryGetStream(out var stream));
        using var handed = new MemoryStream();
        using (stream) stream.CopyTo(handed);
        var path = Path.Combine(_rig.FontFolder, "stand-in", $"{file}.ttf");
        Assert.Equal(await File.ReadAllBytesAsync(path, Ct), handed.ToArray());
        Assert.Equal(_rig.Bytes[$"{file}.ttf"], handed.ToArray());
    }

    [AvaloniaFact]
    public async Task The_font_is_there_at_the_next_start()
    {
        await _rig.Fonts().DownloadAsync(_rig.Font);
        _rig.Requests.Clear();
        var store = _rig.Store();
        store.Update(s => s with { Theme = "endfield" });

        // Set before the first window, as the app does.
        _rig.Themes(_rig.Fonts(), store).ApplyStored();

        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
        Assert.Empty(_rig.Requests);
    }

    [AvaloniaFact]
    public async Task A_changed_file_is_not_loaded()
    {
        await _rig.Fonts().DownloadAsync(_rig.Font);
        var file = Path.Combine(_rig.FontFolder, "stand-in", "Medium.ttf");
        var bytes = await File.ReadAllBytesAsync(file, Ct);
        bytes[bytes.Length / 2] ^= 1;
        await File.WriteAllBytesAsync(file, bytes, Ct);
        _rig.Requests.Clear();

        var fonts = _rig.Fonts();
        _rig.Themes(fonts).Apply("endfield", ThemeMode.Dark);

        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
        Assert.Equal(["Bold.ttf", "LICENSE", "Regular.ttf"], _rig.OnDisk());
        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));

        await fonts.DownloadAsync(_rig.Font);

        Assert.Equal("Medium.ttf", Path.GetFileName(Assert.Single(_rig.Requests).AbsolutePath));
        Assert.Equal("Golos Text", Drawn(FontWeight.Medium).Name);
    }

    [AvaloniaFact]
    public async Task A_cut_file_that_appears_later_is_not_said_to_be_ready()
    {
        var fonts = _rig.Fonts();
        var folder = Path.Combine(_rig.FontFolder, "stand-in");
        Directory.CreateDirectory(folder);
        await File.WriteAllBytesAsync(Path.Combine(folder, "Bold.ttf"), _rig.Bytes["Bold.ttf"][..100], Ct);

        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
        Assert.Empty(_rig.OnDisk());
    }

    // The licence's clause 4: a copy of the font has the licence with it.
    [AvaloniaFact]
    public async Task The_licence_stays_with_the_copies()
    {
        var fonts = _rig.Fonts();
        await fonts.DownloadAsync(_rig.Font);
        var folder = Path.Combine(_rig.FontFolder, "stand-in");
        var licence = Path.Combine(folder, "LICENSE");
        Assert.Equal(_rig.Bytes["LICENSE"], await File.ReadAllBytesAsync(licence, Ct));

        // Without it the set is not whole, and it alone is fetched again.
        File.Delete(licence);
        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
        _rig.Requests.Clear();
        await fonts.DownloadAsync(_rig.Font);
        Assert.Equal([_rig.Font.Licence.Address], _rig.Requests);
    }

    [AvaloniaFact]
    public async Task Removing_takes_the_half_files_too()
    {
        var fonts = _rig.Fonts();
        await fonts.DownloadAsync(_rig.Font);
        var folder = Path.Combine(_rig.FontFolder, "stand-in");
        await File.WriteAllTextAsync(Path.Combine(folder, "Bold.ttf.0123abcd.tmp"), "half", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "LICENSE.0123abcd.tmp"), "half", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "other.tmp"), "not the font's", Ct);

        Assert.True(fonts.Remove(_rig.Font));

        Assert.Equal(["other.tmp"], _rig.OnDisk());
    }

    [AvaloniaFact]
    public async Task The_font_is_not_asked_about_after_the_button()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        vm.Appearance.Theme = "endfield";

        await vm.Appearance.FontCommand.ExecuteAsync(null);   // Download
        await vm.Appearance.FontCommand.ExecuteAsync(null);   // Remove
        await vm.SaveCommand.ExecuteAsync(null);
        await vm.CloseAsync();

        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
        Assert.Empty(f.Dialogs.FontQuestions);
        Assert.Equal("stand-in", f.AppSettings.Load().FontsAsked);
    }

    [AvaloniaFact]
    public async Task The_files_are_read_once_for_each_change()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        await fonts.DownloadAsync(_rig.Font);
        var vm = new AppearanceViewModel(themes);

        var before = fonts.Looks;
        themes.Apply("endfield", ThemeMode.Light);
        _ = (vm.FontText, vm.FontProblem, vm.FontButtonText);

        Assert.Equal(before + 1, fonts.Looks);
        vm.Leave();
    }

    [AvaloniaFact]
    public async Task The_exit_cancels_a_download_and_leaves_no_half_file()
    {
        var fonts = _rig.Fonts();
        var arrived = new TaskCompletionSource();
        _rig.Hold = async ct =>
        {
            if (_rig.Requests.Count == 1) return;
            arrived.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };
        var running = fonts.DownloadAsync(_rig.Font);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        fonts.Shutdown();

        Assert.Equal(["LICENSE"], _rig.OnDisk());
        await running.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
    }

    [AvaloniaFact]
    public async Task A_theme_switched_away_during_the_download_does_not_take_the_font()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var go = new TaskCompletionSource();
        _rig.Hold = _ => go.Task;
        var running = fonts.DownloadAsync(_rig.Font);

        themes.Apply("curio", ThemeMode.Dark);
        go.SetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(FontState.Ready, fonts.State(_rig.Font));
        Assert.False(fonts.IsLoaded);
        Assert.False(themes.Pack.WearsFont);

        themes.Apply("endfield", ThemeMode.Dark);
        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
    }

    [AvaloniaFact]
    public async Task An_answer_that_cannot_be_noted_is_followed()
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        f.Dialogs.FontAnswer = true;
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        vm.Appearance.Theme = "endfield";
        var closed = false;
        vm.CloseRequested += () => closed = true;
        // A folder where the store writes its temporary file: the theme is saved first, then the writes fail.
        f.Dialogs.OnFontQuestion = () => Directory.CreateDirectory(Path.Combine(f.Library.Tmp.Path, "settings.json.tmp"));

        await vm.SaveCommand.ExecuteAsync(null);
        await fonts.DownloadAsync(_rig.Font);

        Assert.True(closed);
        Assert.Equal(FontState.Ready, fonts.State(_rig.Font));
        Assert.Equal("", f.AppSettings.Load().FontsAsked);
        await vm.CloseAsync();
    }

    // A frame that draws with the font may still be on its way.
    [AvaloniaFact]
    public async Task The_font_is_freed_only_after_the_next_frame()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        await fonts.DownloadAsync(_rig.Font);
        var window = new Window { Content = new TextBlock { Text = "HHHH" } };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        themes.Apply("curio", ThemeMode.Dark);
        Assert.True(fonts.IsLoaded);
        await FontRig.RenderAsync(() => !fonts.IsLoaded);
        Assert.False(fonts.IsLoaded);

        // Away and back again before the frame: the font is in use and stays.
        themes.Apply("endfield", ThemeMode.Dark);
        themes.Apply("curio", ThemeMode.Dark);
        themes.Apply("endfield", ThemeMode.Dark);
        await FontRig.RenderAsync(() => false);
        Assert.True(fonts.IsLoaded);
        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
        window.Close();
    }

    // One file of the set does not arrive: nothing is loaded, and what did arrive is not fetched again.
    [AvaloniaFact]
    public async Task A_set_with_a_file_missing_is_not_loaded()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        _rig.Answer = address => address.AbsolutePath.EndsWith("Medium.ttf", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : null;

        await fonts.DownloadAsync(_rig.Font);

        Assert.Equal((FontState.Failed, UpdateProblem.Server), (fonts.State(_rig.Font), fonts.Problem(_rig.Font)));
        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
        Assert.Equal(["LICENSE", "Regular.ttf"], _rig.OnDisk());
        Assert.False(fonts.IsLoaded);

        (_rig.Answer, var asked) = (null, _rig.Requests.Count);
        await fonts.DownloadAsync(_rig.Font);

        Assert.Equal(["Medium.ttf", "Bold.ttf"], _rig.Requests.Skip(asked).Select(a => Path.GetFileName(a.AbsolutePath)));
        Assert.Equal(FontState.Ready, fonts.State(_rig.Font));
    }

    // Two windows of Curio: the other one gets the files while this one waits for the server.
    [AvaloniaFact]
    public async Task Two_downloads_at_once_both_end_with_the_font()
    {
        var first = _rig.Fonts();
        var second = _rig.Fonts();
        var go = new TaskCompletionSource();
        _rig.Hold = _ => go.Task;
        var one = first.DownloadAsync(_rig.Font);
        var two = second.DownloadAsync(_rig.Font);

        go.SetResult();
        await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal((FontState.Ready, FontState.Ready), (first.State(_rig.Font), second.State(_rig.Font)));
        Assert.Equal(["Bold.ttf", "LICENSE", "Medium.ttf", "Regular.ttf"], _rig.OnDisk());
    }

    [AvaloniaTheory]
    [InlineData("offline", UpdateProblem.Offline)]
    [InlineData("404", UpdateProblem.Server)]
    [InlineData("empty", UpdateProblem.Damaged)]
    public async Task A_failed_download_leaves_the_theme_as_it_was(string how, UpdateProblem problem)
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var vm = new AppearanceViewModel(themes);
        _rig.Answer = how switch
        {
            "offline" => _ => throw new HttpRequestException("no network"),
            "404" => _ => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => _ => new HttpResponseMessage { Content = new ByteArrayContent([]) },
        };

        await vm.FontCommand.ExecuteAsync(null);

        Assert.Equal((FontState.Failed, problem), (fonts.State(_rig.Font), fonts.Problem(_rig.Font)));
        Assert.Equal(Strings.FontTryAgain, vm.FontButtonText);
        Assert.Equal(AppearanceViewModel.FontProblemText(problem), vm.FontProblem);
        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
        Assert.Empty(_rig.OnDisk());

        _rig.Answer = null;
        await vm.FontCommand.ExecuteAsync(null);

        Assert.Equal(FontState.Ready, fonts.State(_rig.Font));
        Assert.Null(vm.FontProblem);
        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
        vm.Leave();
    }

    // The pinned bytes, and yet not a font the theme can draw with.
    [AvaloniaFact]
    public async Task A_right_file_that_cannot_be_loaded_is_said_so()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var other = _rig.Font with { Key = "other", Family = "No Such Family" };

        await fonts.DownloadAsync(other);

        Assert.Null(fonts.Open(other));
        Assert.Equal((FontState.Failed, null), (fonts.State(other), fonts.Problem(other)));
        Assert.False(fonts.IsLoaded);
    }

    [AvaloniaFact]
    public async Task A_download_can_be_cancelled()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var vm = new AppearanceViewModel(themes);
        var arrived = new TaskCompletionSource();
        _rig.Hold = async ct =>
        {
            // The licence and the first weight arrive; the next does not.
            if (_rig.Requests.Count <= 2) return;
            arrived.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        };

        var running = vm.FontCommand.ExecuteAsync(null);
        await arrived.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(FontState.Loading, fonts.State(_rig.Font));
        Assert.Equal(Strings.CommonCancel, vm.FontButtonText);
        Assert.Equal(Strings.FontLoading, vm.FontText);

        await vm.FontCommand.ExecuteAsync(null);
        await running.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
        Assert.Null(vm.FontProblem);
        Assert.Equal(Strings.FontDownload, vm.FontButtonText);
        Assert.Equal(["LICENSE", "Regular.ttf"], _rig.OnDisk());
        vm.Leave();
    }

    [AvaloniaFact]
    public async Task Removing_goes_back_to_the_built_in_font()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var vm = new AppearanceViewModel(themes);
        var text = new TextBlock { Text = "HHHH" };
        var button = new Button { Content = "HHHH" };
        var window = new Window { Content = new StackPanel { Children = { text, button } } };
        window.Show();
        try
        {
            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            // The pack fits the font's line while the font is in use: a button's label starts a little lower.
            var label = button.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(label.Padding.Top > 0);
            Assert.Equal(default, text.Padding);
            Assert.Equal(Strings.FontInUse, vm.FontText);
            Assert.Equal(Strings.FontRemove, vm.FontButtonText);
            // Nothing holds the file open: Windows could not delete it.
            foreach (var file in Directory.GetFiles(Path.Combine(_rig.FontFolder, "stand-in")))
            {
                using var _ = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None);
            }

            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
            Assert.Empty(_rig.OnDisk());
            Assert.Equal(default, label.Padding);
            Assert.StartsWith("Google Sans", FaceOf(text).FamilyName);
            await FontRig.RenderAsync(() => !fonts.IsLoaded);
            Assert.Equal(Strings.FontDownload, vm.FontButtonText);

            // And it can come back.
            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Golos Text", FaceOf(text).FamilyName);
        }
        finally
        {
            window.Close();
            vm.Leave();
        }
    }

    [AvaloniaFact]
    public async Task Switching_away_frees_the_font()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        await fonts.DownloadAsync(_rig.Font);
        var window = new Window { Content = new TextBlock { Text = "HHHH" } };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.True(fonts.IsLoaded);

            themes.Apply("curio", ThemeMode.Dark);
            await FontRig.RenderAsync(() => !fonts.IsLoaded);

            Assert.False(FontManager.Current.TryGetGlyphTypeface(new Typeface("fonts:curio-stand-in#Golos Text"), out var face)
                && face.FamilyName.StartsWith("Golos Text", StringComparison.Ordinal));

            themes.Apply("endfield", ThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            Assert.True(fonts.IsLoaded);
            Assert.StartsWith("Golos Text", FaceOf((TextBlock)window.Content!).FamilyName);
        }
        finally
        {
            window.Close();
        }
    }

    // The question and the line in Settings in each of its states, to look at.
    [AvaloniaTheory]
    [InlineData("dark", ThemeMode.Dark)]
    [InlineData("light", ThemeMode.Light)]
    public async Task The_font_line_and_the_question_look(string name, ThemeMode mode)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts, f.AppSettings);
        themes.Apply("endfield", mode);
        var vm = new SettingsViewModel(f.Host, f.Ui with { Themes = themes });
        await vm.SettledAsync();
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        try
        {
            Shot("missing", Strings.FontDownload);

            var go = new TaskCompletionSource();
            _rig.Hold = _ => go.Task;
            _rig.Answer = _ => new HttpResponseMessage(HttpStatusCode.InternalServerError);
            var running = vm.Appearance.FontCommand.ExecuteAsync(null);
            Shot("loading", Strings.CommonCancel);
            go.SetResult();
            await running.WaitAsync(TimeSpan.FromSeconds(10), Ct);
            Shot("failed", Strings.FontTryAgain);

            (_rig.Hold, _rig.Answer) = (null, null);
            await vm.Appearance.FontCommand.ExecuteAsync(null);
            Shot("ready", Strings.FontRemove);

            fonts.Remove(_rig.Font);
            var dialog = new ConfirmDialog(SettingsViewModel.Question(EndfieldTheme.GameFont, () => Task.CompletedTask));
            var answer = dialog.ShowDialog<bool>(window);
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(dialog, $"ef-{name}-settings-font-ask").Dispose();
            dialog.Close(false);
            await answer;
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }

        void Shot(string state, string button)
        {
            Dispatcher.UIThread.RunJobs();
            var shown = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "FontButton");
            Assert.True(shown.IsEffectivelyVisible && shown.IsEffectivelyEnabled);
            Assert.Equal(button, shown.Content);
            Snapshots.Capture(window, $"ef-{name}-settings-font-{state}").Dispose();
        }
    }

    [AvaloniaFact]
    public async Task The_licence_opens_in_the_browser()
    {
        var themes = _rig.Themes(_rig.Fonts());
        themes.Apply("endfield", ThemeMode.Dark);
        var pages = new OpenedPages();
        var vm = new AppearanceViewModel(themes, pages);

        await vm.FontLicenceCommand.ExecuteAsync(null);

        Assert.Equal([_rig.Font.Licence.Address], pages.Asked);
        vm.Leave();
    }

    [AvaloniaFact]
    public void The_game_font_is_the_pinned_one()
    {
        const string release = "https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/";
        var font = EndfieldTheme.GameFont;

        Assert.Equal(
            [
                (release + "fonts/HarmonyOS_Sans_Regular.ttf", 146_616L, "4f00c7e80329238d0b6fc58e5c829c4086432ba9fa1a8c5ca3da9a0442ce0452"),
                (release + "fonts/HarmonyOS_Sans_Medium.ttf", 146_164L, "f6b009d07d8d894d55eadeb7080b4916c3a2c83ff3ee60bbe851e6698d73bafd"),
                (release + "fonts/HarmonyOS_Sans_Bold.ttf", 145_860L, "7f973862c42353c9cc372dc2ae891d12c9ea5fe2a01b449adaf1eade9b469b47"),
            ],
            font.Files.Select(file => (file.Address.AbsoluteUri, file.Size, file.Sha256)));
        Assert.Equal(
            (release + "LICENSE_Fonts", 3_352L, "327e0147d4a3ca2d89e81abce45b210576b0f9fe2b29d900f64b58039f12a102"),
            (font.Licence.Address.AbsoluteUri, font.Licence.Size, font.Licence.Sha256));
        Assert.Equal(("harmonyos-sans", "HarmonyOS Sans"), (font.Key, font.Family));
        // The three together.
        Assert.Contains("(0.4\u00a0MB)", SettingsViewModel.Question(font, () => Task.CompletedTask).Message);
    }

    [AvaloniaTheory]
    [InlineData("""{"FontsAsked":["harmonyos-sans"],"Theme":"endfield"}""", "")]
    [InlineData("""{"FontsAsked":{"a":[2]},"Theme":"endfield"}""", "")]
    [InlineData("""{"FontsAsked":"other harmonyos-sans","Theme":"endfield"}""", "other harmonyos-sans")]
    [InlineData("""{"Theme":"endfield"}""", "")]
    public void A_wrong_word_loses_nothing_else(string json, string asked)
    {
        var path = Path.Combine(_rig.Folder, "read.json");
        File.WriteAllText(path, json);
        var store = new AppSettingsStore(path);

        var settings = store.Load();

        Assert.Equal(asked, settings.FontsAsked);
        Assert.Equal(asked.Length > 0, settings.WasAskedAbout("harmonyos-sans"));
        Assert.Equal("endfield", settings.Theme);
        store.Save(settings);
        Assert.Equal(settings, store.Load());
    }

    // The face the pack's own font list gives at this weight, as any text without a font of its own takes it.
    private static GlyphTypeface Face(FontWeight weight)
    {
        var family = (FontFamily)Application.Current!.FindResource("ContentControlThemeFontFamily")!;
        using var layout = new TextLayout("H", new Typeface(family, weight: weight), 14, Brushes.Black);
        return layout.TextLines[0].TextRuns.OfType<ShapedTextRun>().Single().GlyphRun.GlyphTypeface;
    }

    // The family of the face that draws it. A static file of a weight may name itself "… Medium".
    private static (string Name, GlyphTypeface Face) Drawn(FontWeight weight)
    {
        var face = Face(weight);
        return (face.FamilyName.Replace(" Medium", "", StringComparison.Ordinal), face);
    }

    private static GlyphTypeface FaceOf(TextBlock text) =>
        text.TextLayout.TextLines[0].TextRuns.OfType<ShapedTextRun>().First().GlyphRun.GlyphTypeface;

    private sealed class OpenedPages : IWebPages
    {
        public List<Uri> Asked { get; } = [];

        public Task<bool> OpenAsync(Uri page)
        {
            Asked.Add(page);
            return Task.FromResult(true);
        }
    }
}

/// <summary>A server without a network, a folder for the fonts and a stand-in for the game's.</summary>
internal sealed class FontRig : IDisposable
{
    private readonly Handler _handler;

    public FontRig()
    {
        _handler = new Handler(this);
        // Three weights of one of Curio's own fonts, each a file of its own, as the game's font comes.
        Bytes = new[] { ("Regular.ttf", 400), ("Medium.ttf", 500), ("Bold.ttf", 700) }.ToDictionary(
            f => f.Item1,
            f => File.ReadAllBytes(Path.Combine(RepoPaths.Src, "Curio.App", "Assets", "Fonts", $"GolosText-{f.Item2}.ttf")),
            StringComparer.Ordinal);
        Bytes["LICENSE"] = "A licence."u8.ToArray();
        var pinned = Bytes.ToDictionary(f => f.Key, f => new PinnedFile(
            new Uri("https://example.test/" + f.Key), f.Value.Length, Convert.ToHexString(SHA256.HashData(f.Value))));
        Font = new OptionalFont("stand-in", "Golos Text",
            [pinned["Regular.ttf"], pinned["Medium.ttf"], pinned["Bold.ttf"]], pinned["LICENSE"]);
    }

    /// <summary>The stand-in's files by name.</summary>
    public Dictionary<string, byte[]> Bytes { get; }

    public OptionalFont Font { get; }

    public string Folder { get; } = Directory.CreateTempSubdirectory("curio-fonts-").FullName;

    public string FontFolder => Path.Combine(Folder, "fonts");

    public List<Uri> Requests { get; } = [];

    /// <summary>What the server answers; null, or null for an address: the font's file.</summary>
    public Func<Uri, HttpResponseMessage?>? Answer { get; set; }

    public Func<CancellationToken, Task>? Hold { get; set; }

    /// <summary>The names of every file in the font folder, whatever it is.</summary>
    public string[] OnDisk() => Directory.Exists(FontFolder)
        ? [.. Directory.GetFiles(FontFolder, "*", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal)]
        : [];

    public AppSettingsStore Store() => new(Path.Combine(Folder, "settings.json"));

    public ThemeFonts Fonts() => new(FontFolder, new PinnedDownload(_handler, new Version(0, 1, 0)));

    /// <summary>Renders frames until <paramref name="done"/>, a few at the most.</summary>
    public static async Task RenderAsync(Func<bool> done)
    {
        for (var frame = 0; frame < 20; frame++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            if (done()) return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>A service whose Endfield offers the stand-in.</summary>
    public ThemeService Themes(ThemeFonts fonts, AppSettingsStore? store = null) => new(Application.Current!, store ?? Store())
    {
        Find = key => ThemeList.Find(key) is var entry && entry.Key == EndfieldTheme.ThemeKey
            ? entry with { Create = () => new EndfieldTheme { Offered = Font } }
            : entry,
        Fonts = fonts,
    };

    public void Dispose()
    {
        App.Themes.Apply(ThemeList.Default.Key, ThemeMode.System);
        // A font that waits for its frame is freed here, not in the middle of the next test.
        for (var frame = 0; frame < 3; frame++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }

        Dispatcher.UIThread.RunJobs();
        _handler.Dispose();
        Directory.Delete(Folder, recursive: true);
    }

    private sealed class Handler(FontRig rig) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            rig.Requests.Add(request.RequestUri!);
            if (rig.Hold is { } hold) await hold(cancellationToken);
            return rig.Answer?.Invoke(request.RequestUri!)
                ?? new HttpResponseMessage { Content = new ByteArrayContent(rig.Bytes[Path.GetFileName(request.RequestUri!.AbsolutePath)]) };
        }
    }
}
