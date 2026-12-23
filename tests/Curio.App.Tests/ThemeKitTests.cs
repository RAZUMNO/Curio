using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ThemeKitTests
{
    public static TheoryData<string, bool> PacksAndModes()
    {
        var data = new TheoryData<string, bool>();
        foreach (var entry in ThemeList.All)
        {
            data.Add(entry.Key, true);
            data.Add(entry.Key, false);
        }

        return data;
    }

    [AvaloniaTheory, MemberData(nameof(PacksAndModes))]
    public void A_pack_has_every_token(string key, bool dark)
    {
        var pack = ThemeList.Find(key).Create();
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        var missing = TokenKeys.Brushes.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is IBrush))
            .Concat(TokenKeys.Icons.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is Geometry)))
            // The spacing and text sizes are every theme's, so they come from the application.
            .Concat(TokenKeys.Metrics.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is not null)
                && !(Application.Current!.TryGetResource(k, variant, out var shared) && shared is not null)));

        Assert.Empty(missing);
    }

    [AvaloniaTheory, MemberData(nameof(PacksAndModes))]
    public void Text_and_icons_are_readable(string key, bool dark)
    {
        var pack = ThemeList.Find(key).Create();
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Color Of(string token)
        {
            Assert.True(pack.TryGetResource(token, variant, out var value), $"{token} missing");
            return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        }

        var failures = new List<string>();
        Assert.NotEmpty(TokenKeys.Pairs);
        foreach (var (text, surface, least) in TokenKeys.Pairs)
        {
            var ink = Of(text);
            var back = Of(surface);
            Assert.Equal(255, ink.A);
            // A see-through surface (the badge) lies on a picture: the worst pictures are white and black.
            foreach (var behind in back.A == 255 ? [back] : new[] { Over(back, Colors.White), Over(back, Colors.Black) })
            {
                var ratio = Contrast(ink, behind);
                if (ratio < least) failures.Add($"{text} on {surface}: {ratio:F2} < {least}");
            }
        }

        Assert.Empty(failures);
    }

    [AvaloniaFact]
    public void The_pairs_cover_every_text_on_every_surface()
    {
        string[] surfaces = ["Chrome", "SurfaceBase", "SurfaceRaised", "Field", "Hover", "Selected", "Chip", "Mat"];
        var texts = new[] { "TextPrimary", "TextSecondary" }
            .Concat(Curio.Core.Tags.TagPalette.Names.Select(n => $"Tag{char.ToUpperInvariant(n[0])}{n[1..]}"));
        foreach (var text in texts)
        {
            foreach (var surface in surfaces)
                Assert.Contains(($"{text}Brush", $"{surface}Brush", 4.5), TokenKeys.Pairs);
        }

        foreach (var mark in new[] { "AccentBrush", "FocusBrush" })
        {
            foreach (var surface in new[] { "Chrome", "SurfaceBase", "SurfaceRaised", "Hover", "Selected" })
                Assert.Contains((mark, $"{surface}Brush", 3.0), TokenKeys.Pairs);
        }
    }

    [AvaloniaFact]
    public void Unknown_theme_words_keep_the_other_settings()
    {
        using var tmp = new TempDir();
        var path = Path.Combine(tmp.Path, "settings.json");
        File.WriteAllText(path, """{"LastLibraryPath":"x","Theme":"zz","ThemeMode":"zz"}""");
        var store = new AppSettingsStore(path);
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.ApplyStored();

            Assert.Equal("x", store.Load().LastLibraryPath);
            Assert.Equal("curio", themes.Theme);
            Assert.Equal(ThemeMode.System, themes.Mode);
            Assert.False(File.Exists(Path.Combine(tmp.Path, "settings.corrupt.json")));
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaTheory]
    [InlineData("light", ThemeMode.Light)]
    [InlineData("dark", ThemeMode.Dark)]
    [InlineData("system", ThemeMode.System)]
    public void The_stored_mode_is_applied(string word, ThemeMode mode)
    {
        using var tmp = new TempDir();
        var store = new AppSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        store.Save(new AppSettings { ThemeMode = word });
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.ApplyStored();

            Assert.Equal(mode, themes.Mode);
            if (mode != ThemeMode.System) Assert.Equal(mode == ThemeMode.Dark, themes.IsDark);
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaFact]
    public void Toggle_sets_the_opposite_of_what_is_on_and_saves_it()
    {
        using var tmp = new TempDir();
        var store = new AppSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        store.Save(new AppSettings { LastLibraryPath = "x" });
        var themes = new ThemeService(Application.Current!, store);
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            Assert.Equal("system", store.Load().ThemeMode);   // Apply shows without saving

            themes.Toggle();
            Assert.False(themes.IsDark);
            Assert.Equal(ThemeMode.Light, themes.Mode);
            Assert.Equal(("curio", "light", "x"), (store.Load().Theme, store.Load().ThemeMode, store.Load().LastLibraryPath));

            themes.Toggle();
            Assert.True(themes.IsDark);
            Assert.Equal("dark", store.Load().ThemeMode);
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaFact]
    public void System_follows_the_platform_and_a_chosen_mode_does_not()
    {
        var themes = App.Themes;
        var changes = 0;
        void Count() => changes++;
        themes.Changed += Count;
        try
        {
            themes.Apply("curio", ThemeMode.System);
            Assert.Equal(ThemeVariant.Default, Application.Current!.RequestedThemeVariant);
            Assert.False(themes.IsDark);
            changes = 0;

            WindowsTurns(ThemeVariant.Dark);
            Assert.True(themes.IsDark);
            Assert.Equal(1, changes);

            WindowsTurns(ThemeVariant.Light);
            Assert.False(themes.IsDark);
            Assert.Equal(2, changes);

            themes.Apply("curio", ThemeMode.Dark);
            changes = 0;
            RaisePlatform(PlatformThemeVariant.Dark);
            RaisePlatform(PlatformThemeVariant.Light);
            Assert.True(themes.IsDark);
            Assert.Equal(0, changes);
        }
        finally
        {
            themes.Changed -= Count;
            Restore();
        }
    }

    [AvaloniaFact]
    public void A_theme_without_a_light_version_stays_dark_and_keeps_the_mode()
    {
        var themes = WithOtherPack();
        try
        {
            themes.Apply("other", ThemeMode.Light);

            Assert.True(themes.IsDark);
            Assert.Equal(ThemeMode.Light, themes.Mode);
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaFact]
    public void Swapping_packs_restyles_an_open_window_and_frees_the_old_pack()
    {
        var themes = WithOtherPack();
        var text = new TextBlock { Text = "Aa" };
        var button = new Button { Content = "Ok" };
        var panel = new StackPanel { Children = { text, button } };
        panel[!Panel.BackgroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceBaseBrush");
        var window = new Window { Content = panel };
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var curio = ((ISolidColorBrush)panel.Background!).Color;

            var other = SwapAway(themes);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Magenta, ((ISolidColorBrush)panel.Background!).Color);
            Assert.Equal("other", button.Tag);
            Assert.NotEqual(curio, Colors.Magenta);

            themes.Apply("curio", ThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(curio, ((ISolidColorBrush)panel.Background!).Color);
            Assert.Null(button.Tag);
            Assert.Single(Application.Current!.Styles.OfType<ThemePack>());

            for (var i = 0; i < 3 && other.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Assert.False(other.IsAlive);
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [AvaloniaFact]
    public void Text_is_drawn_in_the_packs_font()
    {
        var texts = new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold }
            .SelectMany(w => new[] { "Aa", "Жд" }.Select(t => new TextBlock { Text = t, FontWeight = w }))
            .ToList();
        var panel = new StackPanel();
        panel.Children.AddRange(texts);
        var window = new Window { Content = panel };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (var text in texts)
            {
                var run = Assert.Single(text.TextLayout.TextLines[0].TextRuns.OfType<ShapedTextRun>());
                var face = run.ShapedBuffer.GlyphTypeface;
                Assert.StartsWith("Golos Text", face.FamilyName);
                Assert.Equal(text.FontWeight, face.Weight);
                Assert.Equal(14, text.FontSize);
            }

            Assert.Equal(
                ["Segoe UI", "Yu Gothic UI", "Microsoft YaHei UI", "Malgun Gothic"],
                window.FontFamily.FamilyNames.Skip(1));
        }
        finally
        {
            window.Close();
        }
    }

    private static void Restore() => App.Themes.Apply("curio", ThemeMode.System);

    private static ThemeService WithOtherPack()
    {
        var other = new ThemeEntry("other", "Other", () => new OtherPack());
        return new ThemeService(Application.Current!, null) { Find = key => key == "other" ? other : ThemeList.Find(key) };
    }

    // A method of its own, so that no local of the test keeps the pack that left alive.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference SwapAway(ThemeService themes)
    {
        themes.Apply("other", ThemeMode.Dark);
        return new WeakReference(themes.Pack);
    }

    // Headless, the platform's colours cannot be changed: its GetColorValues always says light, and Avalonia asks it
    // rather than reading the event. So this does to the application what Avalonia does when Windows changes.
    private static void WindowsTurns(ThemeVariant variant)
    {
        Application.Current!.SetValue(ThemeVariantScope.ActualThemeVariantProperty, variant);
        Dispatcher.UIThread.RunJobs();
    }

    // The platform's own event, which Avalonia listens to.
    private static void RaisePlatform(PlatformThemeVariant variant)
    {
        var settings = Application.Current!.PlatformSettings!;
        var raise = settings.GetType().GetMethod("OnColorValuesChanged", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(raise);
        raise.Invoke(settings, [new PlatformColorValues { ThemeVariant = variant }]);
        Dispatcher.UIThread.RunJobs();
    }

    private static Color Over(Color top, Color bottom)
    {
        byte Mix(byte a, byte b) => (byte)Math.Round(((a * top.A) + (b * (255 - top.A))) / 255.0);
        return Color.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }

    // WCAG 2 contrast of two opaque colours.
    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

        static double Luminance(Color color) =>
            (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }

    private sealed class OtherPack : ThemePack
    {
        public OtherPack()
        {
            Resources["SurfaceBaseBrush"] = new SolidColorBrush(Colors.Magenta);
            Add(new Style(x => x.OfType<Button>()) { Setters = { new Setter(Control.TagProperty, "other") } });
        }

        public override string Key => "other";

        public override bool HasLight => false;

        public override ITilePainter TilePainter => throw new NotSupportedException();

        public override Control CreateHeader() => new Border();

        public override Control CreatePreviewFrame() => new Border();
    }
}
