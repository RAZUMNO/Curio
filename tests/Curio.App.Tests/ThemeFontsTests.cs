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
        Assert.Single(_rig.Requests);
        Assert.Equal("Golos Text", Drawn(FontWeight.Normal).Name);
        await vm.CloseAsync();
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

    [AvaloniaFact]
    public async Task Weights_500_600_and_700_are_the_fonts_own()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        await fonts.DownloadAsync(_rig.Font);

        var widths = new List<int>();
        foreach (var weight in new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold })
        {
            var face = Face(weight);
            Assert.Equal((weight, FontSimulations.None), (face.Weight, face.FontSimulations));
            Assert.True(face.TryGetHorizontalGlyphAdvance(face.CharacterToGlyphMap['H'], out var advance));
            widths.Add(advance);
        }

        Assert.Equal(widths.Order().Distinct(), widths);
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
        var file = Assert.Single(Directory.GetFiles(_rig.FontFolder));
        var bytes = await File.ReadAllBytesAsync(file, Ct);
        bytes[bytes.Length / 2] ^= 1;
        await File.WriteAllBytesAsync(file, bytes, Ct);

        var fonts = _rig.Fonts();
        _rig.Themes(fonts).Apply("endfield", ThemeMode.Dark);

        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
        Assert.False(File.Exists(file));
        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
    }

    [AvaloniaFact]
    public async Task A_cut_file_that_appears_later_is_not_said_to_be_ready()
    {
        var fonts = _rig.Fonts();
        Directory.CreateDirectory(_rig.FontFolder);
        var file = Path.Combine(_rig.FontFolder, "stand-in.ttf");
        await File.WriteAllBytesAsync(file, _rig.Bytes[..100], Ct);

        Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
        Assert.False(File.Exists(file));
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
            "offline" => () => throw new HttpRequestException("no network"),
            "404" => () => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => () => new HttpResponseMessage { Content = new ByteArrayContent([]) },
        };

        await vm.FontCommand.ExecuteAsync(null);

        Assert.Equal((FontState.Failed, problem), (fonts.State(_rig.Font), fonts.Problem(_rig.Font)));
        Assert.Equal(Strings.FontTryAgain, vm.FontButtonText);
        Assert.Equal(AppearanceViewModel.FontProblemText(problem), vm.FontProblem);
        Assert.Equal("Google Sans", Drawn(FontWeight.Normal).Name);
        Assert.Empty(Directory.Exists(_rig.FontFolder) ? Directory.GetFiles(_rig.FontFolder) : []);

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
        vm.Leave();
    }

    [AvaloniaFact]
    public async Task Removing_goes_back_to_the_built_in_font()
    {
        var fonts = _rig.Fonts();
        var themes = _rig.Themes(fonts);
        themes.Apply("endfield", ThemeMode.Dark);
        var vm = new AppearanceViewModel(themes);
        var window = new Window { Content = new TextBlock { Text = "HHHH" } };
        window.Show();
        try
        {
            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Strings.FontInUse, vm.FontText);
            Assert.Equal(Strings.FontRemove, vm.FontButtonText);
            // Nothing holds the file open: Windows could not delete it.
            using (new FileStream(Path.Combine(_rig.FontFolder, "stand-in.ttf"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
            }

            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(FontState.Missing, fonts.State(_rig.Font));
            Assert.Empty(Directory.GetFiles(_rig.FontFolder));
            Assert.StartsWith("Google Sans", FaceOf((TextBlock)window.Content!).FamilyName);
            Assert.False(fonts.IsLoaded);
            Assert.Equal(Strings.FontDownload, vm.FontButtonText);

            // And it can come back.
            await vm.FontCommand.ExecuteAsync(null);
            Dispatcher.UIThread.RunJobs();
            Assert.StartsWith("Golos Text", FaceOf((TextBlock)window.Content!).FamilyName);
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
            Dispatcher.UIThread.RunJobs();

            Assert.False(fonts.IsLoaded);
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
            _rig.Answer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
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

        Assert.Equal([_rig.Font.Licence], pages.Asked);
        vm.Leave();
    }

    [AvaloniaFact]
    public void The_game_font_is_the_pinned_one()
    {
        var font = EndfieldTheme.GameFont;

        Assert.Equal(
            "https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v5.0.0-Release/fonts/HarmonyOS_Sans.ttf",
            font.File.Address.AbsoluteUri);
        Assert.Equal((342_076L, "72d5adb60242fae60686ca94c27e10b89cb7ed2008531390d3f22ac61ad64593"), (font.File.Size, font.File.Sha256));
        Assert.Equal(
            "https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v5.0.0-Release/LICENSE_Fonts",
            font.Licence.AbsoluteUri);
        Assert.Equal(("harmonyos-sans", "HarmonyOS Sans"), (font.Key, font.Family));
        Assert.Contains("(0.3\u00a0MB)", SettingsViewModel.Question(font, () => Task.CompletedTask).Message);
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
        Bytes = VariableStandIn.Make();
        Font = new OptionalFont("stand-in", "Golos Text",
            new PinnedFile(new Uri("https://example.test/font.ttf"), Bytes.Length, Convert.ToHexString(SHA256.HashData(Bytes))),
            new Uri("https://example.test/LICENSE"));
    }

    public byte[] Bytes { get; }

    public OptionalFont Font { get; }

    public string Folder { get; } = Directory.CreateTempSubdirectory("curio-fonts-").FullName;

    public string FontFolder => Path.Combine(Folder, "fonts");

    public List<Uri> Requests { get; } = [];

    /// <summary>What the server answers; null: the font.</summary>
    public Func<HttpResponseMessage>? Answer { get; set; }

    public Func<CancellationToken, Task>? Hold { get; set; }

    public AppSettingsStore Store() => new(Path.Combine(Folder, "settings.json"));

    public ThemeFonts Fonts() => new(FontFolder, new PinnedDownload(_handler, new Version(0, 1, 0)));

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
        _handler.Dispose();
        Directory.Delete(Folder, recursive: true);
    }

    private sealed class Handler(FontRig rig) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            rig.Requests.Add(request.RequestUri!);
            if (rig.Hold is { } hold) await hold(cancellationToken);
            return rig.Answer?.Invoke() ?? new HttpResponseMessage { Content = new ByteArrayContent(rig.Bytes) };
        }
    }
}
