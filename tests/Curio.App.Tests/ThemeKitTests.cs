using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ThemeKitTests
{
    // What a pack lacks, looked up in the pack alone.
    private static List<string> Missing(ThemePack pack, ThemeVariant variant) =>
    [
        .. TokenKeys.Brushes.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is IBrush)),
        .. TokenKeys.Fills.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is IBrush)),
        .. TokenKeys.TextMetrics.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is not null)),
        .. TokenKeys.Templates.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is IControlTemplate)),
        .. TokenKeys.Icons.Where(k => !(pack.TryGetResource(k, variant, out var v)
            && (v is Geometry || (v is FilledIcon && DrawnByThemeIconOnly(k))))),
        .. TokenKeys.PackMetrics.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is not null)),
        .. TokenKeys.Pictures.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is Geometry or IDataTemplate || (v is FilledIcon && DrawnByThemeIconOnly(k)))),
    ];

    // The tile painter, a tile's tick and the window's buttons draw these as stroked geometries themselves.
    private static bool DrawnByThemeIconOnly(string key) =>
        !key.StartsWith("Placeholder", StringComparison.Ordinal) && !key.StartsWith("Window", StringComparison.Ordinal)
        && key != "PickGeometry";

    // Whether a pack with two modes really has two: a light version that is a copy of the dark one is none.
    private static bool ModesDiffer(ThemePack pack) =>
        !pack.HasLight || TokenKeys.Brushes.Any(k => Colour(pack, k, ThemeVariant.Dark) != Colour(pack, k, ThemeVariant.Light));

    private static Color? Colour(ThemePack pack, string key, ThemeVariant variant) =>
        pack.TryGetResource(key, variant, out var value) && value is ISolidColorBrush brush ? brush.Color : null;

    [AvaloniaFact]
    public void A_theme_entry_says_what_its_pack_has() =>
        Assert.All(ThemeList.All, e => Assert.Equal(e.Create().HasLight, e.HasLight));

    [AvaloniaTheory, MemberData(nameof(PackData.PacksAndModes), MemberType = typeof(PackData))]
    public void A_pack_has_every_token(string key, bool dark) =>
        Assert.Empty(Missing(ThemeList.Find(key).Create(), dark ? ThemeVariant.Dark : ThemeVariant.Light));

    [AvaloniaFact]
    public void The_shared_metrics_are_in_the_shared_dictionary()
    {
        var shared = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Curio/Themes/Shared.axaml"));

        Assert.NotEmpty(TokenKeys.SharedMetrics);
        Assert.All(TokenKeys.SharedMetrics, k => Assert.True(shared.TryGetResource(k, ThemeVariant.Dark, out _), $"{k} missing"));
        Assert.All(TokenKeys.PackMetrics.Concat(TokenKeys.TextMetrics), k => Assert.False(shared.ContainsKey(k), $"{k} is shared"));
    }

    [AvaloniaFact]
    public void An_empty_pack_fails_the_pack_checks()
    {
        var empty = new EmptyPack();

        var missing = Missing(empty, ThemeVariant.Dark);

        // The tile's own three come with every pack.
        string[] given = ["TilePainter", "TileCellWidth", "TileCellHeight"];
        Assert.Equal(TokenKeys.Brushes.Count + TokenKeys.Fills.Count + TokenKeys.TextMetrics.Count + TokenKeys.Templates.Count + TokenKeys.Icons.Count + TokenKeys.PackMetrics.Count + TokenKeys.Pictures.Count - given.Length, missing.Count);
        Assert.All(ListedTypes, control => Assert.False(empty.TryGetResource(control, ThemeVariant.Dark, out _)));
    }

    // Everything a view, a control or the common looks name must be a token, so that no pack can miss it unseen.
    [Fact]
    public void Every_resource_used_is_a_listed_token_or_shared()
    {
        var app = Path.Combine(RepoPaths.Root, "src", "Curio.App");
        var files = new[] { "Views", "Controls", Path.Combine("Themes", "Base") }
            .SelectMany(d => Directory.GetFiles(Path.Combine(app, d), "*.axaml")).Select(File.ReadAllText).ToList();
        var shared = File.ReadAllText(Path.Combine(app, "Themes", "Shared.axaml"));
        var defined = files.Append(shared).SelectMany(f => Regex.Matches(f, "x:Key=\"([A-Za-z0-9]+)\""))
            .Select(m => m.Groups[1].Value).ToHashSet();
        var listed = TokenKeys.Brushes.Concat(TokenKeys.Fills).Concat(TokenKeys.TextMetrics).Concat(TokenKeys.Templates)
            .Concat(TokenKeys.Icons).Concat(TokenKeys.PackMetrics).Concat(TokenKeys.Pictures).ToHashSet();

        var used = files.SelectMany(f => Regex.Matches(f, "\\{(?:Static|Dynamic)Resource ([A-Za-z0-9]+)\\}|IconKey=\"([A-Za-z]+)\""))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct();

        Assert.Empty(used.Where(k => !listed.Contains(k) && !defined.Contains(k)).Order());
    }

    [AvaloniaFact]
    public void A_pack_replaces_one_controls_shape_by_its_templates_key()
    {
        var replaced = new FuncControlTemplate<Button>((_, _) => new Border { Name = "Slanted" });
        var other = new ThemeEntry("other", "Other", true, "", () =>
        {
            var pack = ThemeList.Default.Create();
            pack.Resources["ButtonTemplate"] = replaced;
            return new Renamed(pack);
        });
        var themes = new ThemeService(Application.Current!, null) { Find = key => key == "other" ? other : ThemeList.Find(key) };
        var button = new Button { Content = "Ok" };
        var window = new Window { Content = button };
        try
        {
            themes.Apply("other", ThemeMode.Dark);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(button.GetVisualDescendants().OfType<Border>(), b => b.Name == "Slanted");
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public void Fields_links_and_selected_text_have_their_own_tokens(ThemeMode mode)
    {
        var field = new TextBox { Text = "a" };
        var combo = new ComboBox();
        var check = new CheckBox();
        var link = new Button { Content = "More", Classes = { "link" } };
        var hyperlink = new HyperlinkButton { Content = "Review" };
        var window = new Window { Content = new StackPanel { Children = { field, combo, check, link, hyperlink } } };
        try
        {
            App.Themes.Apply("curio", mode);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            static Color Of(IBrush? brush) => ((ISolidColorBrush)brush!).Color;

            Assert.Equal(Token("FieldLineBrush"), Of(field.BorderBrush));
            Assert.Equal(Token("FieldLineBrush"), Of(combo.BorderBrush));
            Assert.Equal(Token("FieldLineBrush"), Of(check.BorderBrush));
            Assert.Equal(Token("LinkBrush"), Of(link.Foreground));
            Assert.Equal(Token("LinkBrush"), Of(hyperlink.Foreground));
            Assert.Equal(Token("TextSelectionBrush"), Of(field.SelectionBrush));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [AvaloniaTheory, MemberData(nameof(PackData.PacksAndModes), MemberType = typeof(PackData))]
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

    // A fill may be a gradient: the words of a main button are read on every stop of it.
    [AvaloniaTheory, MemberData(nameof(PackData.PacksAndModes), MemberType = typeof(PackData))]
    public void The_words_of_a_main_button_stand_on_its_fill(string key, bool dark)
    {
        var pack = ThemeList.Find(key).Create();
        var variant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        Assert.True(pack.TryGetResource("OnAccentFillBrush", variant, out var value), "OnAccentFillBrush missing");
        var words = Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        Assert.Equal(255, words.A);

        Assert.All(Stops(pack, "AccentFillBrush", variant), stop =>
        {
            Assert.Equal(255, stop.A);
            Assert.True(Contrast(words, stop) >= 4.5, $"OnAccentFillBrush on AccentFillBrush {stop}: {Contrast(words, stop):F2} < 4.5");
        });
    }

    // Endfield's pills are white in the dark mode: their words stay readable whatever happens to the control.
    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Pill_words_are_readable_in_every_state(bool dark)
    {
        var window = new Window { Width = 300, Height = 200 };
        try
        {
            App.Themes.Apply("endfield", dark ? ThemeMode.Dark : ThemeMode.Light);
            window[!TemplatedControl.BackgroundProperty] = new DynamicResourceExtension("SurfaceBaseBrush");
            var segment = new ToggleButton { Content = "HEIT", Classes = { "segment" } };
            var chosen = new ToggleButton { Content = "HEIT", Classes = { "segment" }, IsChecked = true };
            var bar = new Border { Child = segment, Classes = { "segmentBar" } };
            var chosenBar = new Border { Child = chosen, Classes = { "segmentBar" } };
            var button = new Button { Content = "HEIT" };
            var danger = new Button { Content = "HEIT", Classes = { "danger" } };
            var combo = new ComboBox { ItemsSource = new[] { "HEIT" }, SelectedIndex = 0 };
            window.Content = new StackPanel { Children = { button, danger, combo, bar, chosenBar } };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var page = ((ISolidColorBrush)window.Background!).Color;

            var failures = new List<string>();
            foreach (var control in new TemplatedControl[] { button, danger, combo, segment, chosen })
            {
                var normal = Seen(control, page);
                foreach (var state in new[] { "normal", ":pointerover", ":pressed", ":disabled" })
                {
                    var classes = (IPseudoClasses)control.Classes;
                    classes.Set(":pointerover", state is ":pointerover" or ":pressed");
                    classes.Set(":pressed", state == ":pressed");
                    control.IsEnabled = state != ":disabled";
                    Dispatcher.UIThread.RunJobs();
                    var (words, fill) = Seen(control, page);
                    var ratio = Contrast(words, fill);
                    var name = $"{control.GetType().Name} {string.Join('.', control.Classes)} {state}";
                    if (ratio < (state == ":disabled" ? 2 : 4.5)) failures.Add($"{name}: {words} on {fill} is {ratio:F2}");
                    // Told apart from normal without colour.
                    if (state == ":disabled" && Math.Abs(Luminance(fill) - Luminance(normal.Fill)) < 0.02
                        && Math.Abs(Luminance(words) - Luminance(normal.Words)) < 0.02)
                        failures.Add($"{name}: looks like normal");
                }

                control.IsEnabled = true;
                Dispatcher.UIThread.RunJobs();
            }

            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    // What the words and their ground come to on the page: the fill, the shade over both, and a see-through control.
    private static (Color Words, Color Fill) Seen(TemplatedControl control, Color page)
    {
        var parts = control.GetVisualDescendants().OfType<Control>().ToList();
        var (ground, words) = control is ComboBox
            ? (parts.OfType<Border>().Single(b => b.Name == "Background").Background,
                parts.OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == "HEIT").Foreground)
            : (parts.OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter").Background,
                parts.OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter").Foreground);
        // A segment not chosen is see-through: its bar's track shows.
        var under = control.Parent is Border { Background: ISolidColorBrush track } ? track.Color : page;
        var fill = Over(((ISolidColorBrush)ground!).Color, under);
        var ink = Over(((ISolidColorBrush)words!).Color, fill);
        if (parts.OfType<Border>().FirstOrDefault(b => b.Name == "Shade")?.Background is ISolidColorBrush shade)
            (ink, fill) = (Over(shade.Color, ink), Over(shade.Color, fill));
        var opacity = control.Opacity * (parts.OfType<Panel>().FirstOrDefault(p => p.Name == "Root")?.Opacity ?? 1);
        Color Fade(Color c) => Over(Color.FromArgb((byte)Math.Round(255 * opacity), c.R, c.G, c.B), page);
        return (Fade(ink), Fade(fill));
    }

    private static Color[] Stops(ThemePack pack, string key, ThemeVariant variant)
    {
        Assert.True(pack.TryGetResource(key, variant, out var value), $"{key} missing");
        return value switch
        {
            ISolidColorBrush solid => [solid.Color],
            IGradientBrush gradient => [.. gradient.GradientStops.Select(s => s.Color)],
            _ => throw new Xunit.Sdk.XunitException($"{key} is no fill"),
        };
    }

    // In a narrow window the right side lies over the grid: nothing of the grid shows through it.
    [AvaloniaTheory, MemberData(nameof(PackData.PacksAndModes), MemberType = typeof(PackData))]
    public void The_right_side_over_the_grid_is_opaque(string key, bool dark)
    {
        var window = new Curio.App.Views.MainWindow { DataContext = UiTestHarness.DemoShell(3), Width = 900, Height = 560 };
        try
        {
            App.Themes.Apply(key, dark ? ThemeMode.Dark : ThemeMode.Light);
            window.Show();
            ((LibraryPageViewModel)((ShellViewModel)window.DataContext).CurrentPage!).RightPane.Open(RightPaneTab.Info);
            Settle(window);
            var side = UiTestHarness.LibraryPageOf(window).FindControl<Border>("Inspector")!;

            Assert.Contains("overlay", side.Classes);
            Assert.Equal(255, Assert.IsAssignableFrom<ISolidColorBrush>(side.Background).Color.A);
        }
        finally
        {
            window.Close();
            Restore();
        }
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

        string[] behindFields = ["Chrome", "SurfaceBase", "SurfaceRaised", "Field", "Hover", "Selected"];
        foreach (var surface in behindFields)
            Assert.Contains(("FieldLineBrush", $"{surface}Brush", 3.0), TokenKeys.Pairs);
        foreach (var surface in behindFields.Concat(["BannerInfo", "BannerWarning", "BannerError"]))
            Assert.Contains(("LinkBrush", $"{surface}Brush", 4.5), TokenKeys.Pairs);
        Assert.Contains(("TextPrimaryBrush", "TextSelectionBrush", 4.5), TokenKeys.Pairs);
        Assert.Contains(("TextSelectionBrush", "FieldBrush", 2.0), TokenKeys.Pairs);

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
    public async Task Toggle_sets_the_opposite_of_what_is_on_and_saves_it()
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
            await themes.Written;
            Assert.False(themes.IsDark);
            Assert.Equal(ThemeMode.Light, themes.Mode);
            Assert.Equal(("curio", "light", "x"), (store.Load().Theme, store.Load().ThemeMode, store.Load().LastLibraryPath));

            themes.Toggle();
            await themes.Written;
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
    public void A_field_that_wraps_keeps_its_lines_off_its_edges()
    {
        var box = new TextBox { Width = 120, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, TextWrapping = TextWrapping.Wrap, Text = "rousseau tiger buffalo jungle" };
        var window = new Window { Content = box, Width = 300, Height = 200 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var presenter = box.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().Single();
            Assert.True(presenter.TextLayout.TextLines.Count > 1);
            var top = presenter.TranslatePoint(default, box)!.Value.Y;
            Assert.True(top >= 6, $"the first line starts {top} from the top");
            Assert.True(box.Bounds.Height - top - presenter.Bounds.Height >= 6);
        }
        finally
        {
            window.Close();
        }
    }

    // Real packs on both sides. A stand-in without a look for every control would not do: Avalonia keeps what a control
    // had from the last pack until another pack gives it something in its place.
    [AvaloniaFact]
    public void A_pack_that_left_is_released_and_not_kept()
    {
        var released = 0;
        var other = new ThemeEntry("other", "Other", true, "", () => new Renamed(ThemeList.Default.Create()) { Released = () => released++ });
        var themes = new ThemeService(Application.Current!, null) { Find = key => key == "other" ? other : ThemeList.Find(key) };
        var window = new Window
        {
            Content = new StackPanel
            {
                Children =
                {
                    new Button { Content = "Ok" }, new TextBox(), new ComboBox(), new TagChip { Text = "a" }, new FolderIcon(),
                    new ThemeIcon { IconKey = "InboxGeometry" }, new Backdrop(), new ListBox { ItemsSource = new[] { "a" } },
                },
            },
        };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var left = new List<WeakReference>();
            void To(string key)
            {
                left.Add(Held(themes));
                themes.Apply(key, ThemeMode.Dark);
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }

            for (var i = 0; i < 4; i++)
            {
                To("other");
                To("curio");
            }

            Collect(left);
            Assert.Equal(4, released);
            Assert.Equal(0, left.Count(r => r.IsAlive));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    // A part that a ControlTheme selects by the control's state stays subscribed after its template is replaced, and
    // with it whatever it holds: a Track, a ScrollViewer, a button with a template of the pack that left.
    [AvaloniaTheory]
    [InlineData("scroll bar")]
    [InlineData("slider")]
    [InlineData("text box")]
    [InlineData("text box that scrolls")]
    [InlineData("scroll viewer")]
    [InlineData("combo box")]
    [InlineData("expander")]
    [InlineData("menu")]
    [InlineData("library page")]
    [InlineData("library page, wide")]   // with all of each pack's header: its pictures and its counts
    [InlineData("dialog")]
    [InlineData("empty page")]
    [InlineData("hidden expander")]
    [InlineData("hidden list")]   // rows with a button, in a panel that is closed
    [InlineData("hidden list", 12)]   // and three times as many switches: what stays must not grow
    [InlineData("whole library")]   // preview, panels, a dialog and an empty page, one after another
    [InlineData("whole library, Endfield")]   // the same with Endfield, dark and light
    public async Task A_real_pack_that_left_is_released(string shows, int rounds = 4)
    {
        if (shows.StartsWith("whole library", StringComparison.Ordinal))
        {
            await A_whole_library_releases_the_packs_it_left(endfield: shows.EndsWith("Endfield", StringComparison.Ordinal));
            return;
        }

        var themes = App.Themes;
        themes.Apply("curio", ThemeMode.Dark);
        Control content = shows switch
        {
            "scroll bar" => new ScrollBar { Maximum = 10, ViewportSize = 2 },
            "slider" => new Slider { Maximum = 10, Value = 3 },
            "text box" => new TextBox { Text = "a" },
            "combo box" => new ComboBox { ItemsSource = new[] { "a" }, SelectedIndex = 0 },
            "text box that scrolls" => new TextBox
            {
                AcceptsReturn = true, Height = 60, Text = "a\nb\nc\nd\ne\nf\ng\nh",
                [ScrollViewer.VerticalScrollBarVisibilityProperty] = ScrollBarVisibility.Visible,
            },
            "scroll viewer" => new ScrollViewer { Content = new Border { Height = 900 } },
            "expander" => new Expander { Header = "a", Content = "b", IsExpanded = true },
            "empty page" => new EmptyNote { IconKey = "EmptyTrashGeometry", Title = "a", Text = "b" },
            "hidden expander" => new Expander { Header = "a", Content = "b", IsExpanded = true },
            "hidden list" => new ListBox
            {
                ItemsSource = new[] { "a", "b" },
                ItemTemplate = new FuncDataTemplate<string>((text, _) => new Border { Child = new Button { Content = text } }),
            },
            _ => new Menu { Items = { new MenuItem { Header = "a", Items = { new MenuItem { Header = "b" } } } } },
        };
        var (width, height) = shows == "library page, wide" ? (1440, 900) : (900, 560);
        var window = shows.StartsWith("library page", StringComparison.Ordinal)
            ? new Curio.App.Views.MainWindow { DataContext = UiTestHarness.DemoShell(30), Width = width, Height = height }
            : shows == "dialog" ? new Curio.App.Views.ConfirmDialog("a", "b", "c")
            : shows == "empty page" ? new Window { Width = 900, Height = 700, Content = content }
            : new Window { Width = 300, Height = 200, Content = content };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            if (shows.StartsWith("hidden", StringComparison.Ordinal))
            {
                content.IsVisible = false;
                Dispatcher.UIThread.RunJobs();
            }

            var left = new List<WeakReference>();
            var shown = "curio";
            for (var i = 0; i < rounds; i++)
            {
                foreach (var (key, mode) in new[]
                         {
                             ("silver-palace", ThemeMode.Dark), ("endfield", ThemeMode.Dark), ("endfield", ThemeMode.Light),
                             ("curio", ThemeMode.Dark),
                         })
                {
                    // A change of the mode alone keeps the pack. Told by the keys: a reference compared here could
                    // still hold the pack when it is collected.
                    if (key != shown) left.Add(Held(themes));
                    shown = key;
                    themes.Apply(key, mode);
                    window.UpdateLayout();
                    Dispatcher.UIThread.RunJobs();
                }
            }

            // A hidden panel's button keeps the pack it was last drawn with until it shows again (about 1 MB, once).
            var kept = shows == "hidden list" ? 1 : 0;
            Collect(left, kept);
            Assert.InRange(left.Count(r => r.IsAlive), 0, kept);
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    private static async Task A_whole_library_releases_the_packs_it_left(bool endfield)
    {
        var themes = App.Themes;
        themes.Apply("curio", ThemeMode.Dark);
        await using var f = await FolderFixture.OpenAsync(6, width: 1440, height: 900);
        var page = f.Page;
        var window = f.Window;
        window.RequestedThemeVariant = ThemeVariant.Default;
        var left = new List<WeakReference>();
        var painters = new List<Curio.App.Themes.SilverPalace.SilverTilePainter>();

        // A game theme on its own beside Curio: a hidden button keeps the pack it was last drawn with, so the bound of one
        // holds for one theme that leaves, not for a row of them.
        (string Key, ThemeMode Mode)[] turn = endfield
            ? [("endfield", ThemeMode.Dark), ("endfield", ThemeMode.Light), ("curio", ThemeMode.Dark)]
            : [("silver-palace", ThemeMode.Dark), ("curio", ThemeMode.Dark)];
        var held = false;

        // Shown in each pack in turn, and drawn, so that each makes what it draws with.
        void InBoth(Window shown)
        {
            foreach (var (key, mode) in turn)
            {
                var old = Held(themes);
                themes.Apply(key, mode);
                // A change of the mode alone keeps the pack.
                if (!ReferenceEquals(old.Target, themes.Pack)) left.Add(old);
                if (themes.Pack.TilePainter is Curio.App.Themes.SilverPalace.SilverTilePainter painter) painters.Add(painter);
                Settle(window);
                Settle(shown);
                using var frame = shown.CaptureRenderedFrame();
                held |= Curio.App.Themes.Endfield.ContourLines.Held;
            }
        }

        var grid = page.Grid!;
        grid.Selection.Source = grid.Items;
        grid.Selection.Select(0);
        page.ShowSelection();
        await f.UntilAsync(() => page.Inspector!.HasFile, "the file's information");
        InBoth(window);   // the preview's frame and a selected tile
        foreach (var tab in new[] { RightPaneTab.Jobs, RightPaneTab.Review, RightPaneTab.Check, RightPaneTab.Info })
        {
            page.RightPane.Open(tab);
            InBoth(window);
        }

        // A method of its own, so that no local keeps the closed dialog and with it the look it last had.
        void Asked()
        {
            var dialog = new Curio.App.Views.ConfirmDialog("a", "b", "c");
            _ = dialog.ShowDialog(window);
            InBoth(dialog);
            dialog.Close();
        }

        Asked();

        page.SelectedView = page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => page.IsEmpty, "the empty Trash");
        InBoth(window);

        Collect(left, 1);   // as a hidden list: one, however many switches
        Assert.InRange(left.Count(r => r.IsAlive), 0, 1);
        // And nothing that was drawn for one of them is still held. Endfield held its height lines while it showed.
        Assert.Equal(endfield, held);
        Assert.False(Curio.App.Themes.Endfield.ContourLines.Held);
        Assert.Equal(!endfield, painters.Count > 0);
        Assert.All(painters, p => Assert.Equal(0, p.Cached));
        Assert.Equal((0, 0), (Curio.App.Themes.SilverPalace.SilverPictures.Held, Curio.App.Themes.SilverPalace.Rosette.Cached));
        Restore();
    }

    // A row that is put away for reuse can be told its template again. The look did not change, so it keeps what it shows.
    [AvaloniaFact]
    public void A_hidden_control_told_the_same_template_keeps_what_it_shows()
    {
        var row = new ListBoxItem
        {
            Content = "Japanese prints", ContentTemplate = new FuncDataTemplate<string>((name, _) => new TextBlock { Text = name }),
        };
        var window = new Window { Content = new ListBox { Items = { row } }, Width = 300, Height = 200 };
        window.Show();
        try
        {
            Settle(window);
            row.IsVisible = false;
            Settle(window);
            var template = row.Template;
            row.Template = null;
            row.Template = template;
            Settle(window);
            row.IsVisible = true;
            Settle(window);
            Assert.Contains(row.GetVisualDescendants().OfType<TextBlock>(), t => t.IsEffectivelyVisible && t.Text == "Japanese prints");
        }
        finally
        {
            window.Close();
        }
    }

    // What a person has open stays as it is; only the look changes.
    [AvaloniaFact]
    public async Task Switching_themes_keeps_what_is_open()
    {
        var themes = App.Themes;
        themes.Apply("curio", ThemeMode.Dark);
        await using var export = await DialogLookTests.CreateAsync("export");
        await using var f = await FolderFixture.OpenAsync(6000, width: 1440, height: 900);
        var page = f.Page;
        var window = f.Window;
        window.RequestedThemeVariant = ThemeVariant.Default;
        using var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance,
            (_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        try
        {
            page.Messages = messages;
            messages.Show(new ToastMessage("Imported 3 files.", [new ToastAction("Undo", () => Task.CompletedTask)]));
            Settle(window);
            var view = (Curio.App.Views.LibraryPage)window.Content!;
            var columns = view.FindControl<Grid>("LayoutGrid")!.ColumnDefinitions;
            columns[0].Width = new GridLength(280);   // as a drag of the splitter does
            Settle(window);
            var results = view.GetVisualDescendants().OfType<Curio.App.Views.ResultsGrid>().Single();
            var tiles = results.FindControl<ListBox>("Tiles")!;
            var grid = page.Grid!;
            grid.Selection.Source = grid.Items;
            grid.Selection.Select(4999);
            results.ShowTile(4999);
            Settle(window);
            var scroll = (ScrollViewer)tiles.Scroll!;
            var offset = scroll.Offset.Y;
            Assert.True(offset > 0);

            var sort = view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "SortButton");
            Assert.True(sort.IsEffectivelyVisible);
            var menu = (MenuFlyout)sort.Flyout!;
            menu.ShowAt(sort);
            Settle(window);
            Assert.True(menu.IsOpen);
            var dialog = export.Dialog;
            dialog.RequestedThemeVariant = ThemeVariant.Default;
            _ = dialog.ShowDialog(window);
            Settle(dialog);
            var pattern = dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PatternBox");
            pattern.Text = "{artist} kept {name}";
            Settle(dialog);

            void Kept(string key, ThemeVariant? variant = null)
            {
                Settle(window);
                Settle(dialog);
                using (Snapshots.Capture(window, $"sp-switch-{key}")) { }
                Assert.True(dialog.IsVisible);
                Assert.Same(pattern, dialog.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "PatternBox"));
                Assert.Equal("{artist} kept {name}", pattern.Text);
                Assert.True(menu.IsOpen, $"{key}: the menu closed");
                var strip = view.GetVisualDescendants().OfType<MessageStrip>().Single(s => s.IsEffectivelyVisible);
                Assert.Contains(strip.GetVisualDescendants().OfType<Button>(), b => b.IsEffectivelyVisible && b.Classes.Contains("link"));
                // What is open has the new look, not only what it had in it.
                object Own(string token)
                {
                    Assert.True(themes.Pack.TryGetResource(token, variant ?? ThemeVariant.Dark, out var value), token);
                    return value!;
                }

                Assert.Equal(Own("ContentControlThemeFontFamily"), pattern.FontFamily);
                var popup = menu.Items.OfType<MenuItem>().First().FindAncestorOfType<MenuFlyoutPresenter>()!;
                Assert.Same(Own("SurfaceRaisedBrush"), popup.Background);
                var words = strip.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "MessageText");
                Assert.Same(Own("MessageTextBrush"), words.Foreground);
                Assert.Equal([4999], grid.Selection.SelectedIndexes);
                Assert.Equal(280, view.FindControl<Border>("Sidebar")!.Bounds.Width, 0.5);
                // The chosen tile is still where the person looks.
                var tile = tiles.ContainerFromIndex(4999);
                Assert.NotNull(tile);
                var at = tile.TranslatePoint(default, scroll)!.Value.Y;
                Assert.True(at + tile.Bounds.Height > 0 && at < scroll.Bounds.Height, $"{key}: the chosen tile is at {at}");
            }

            Kept("curio");
            themes.Apply("silver-palace", ThemeMode.Dark);
            Kept("silver-palace");
            themes.Apply("curio", ThemeMode.Dark);
            Kept("curio-again");
            Assert.Equal(offset, scroll.Offset.Y, 0.5);
            // After the offset: Endfield's tiles are higher, so the rows above the chosen one add up to another offset.
            themes.Apply("endfield", ThemeMode.Dark);
            Kept("endfield-dark");
            themes.Apply("endfield", ThemeMode.Light);
            Kept("endfield-light", ThemeVariant.Light);
        }
        finally
        {
            export.Dialog.Close();
            Restore();
        }
    }

    // What two packs need belongs in Controls or in Themes/Base: a pack's files name nothing of another pack's.
    [Fact]
    public void Packs_use_nothing_of_each_other()
    {
        var themes = Path.Combine(RepoPaths.Root, "src", "Curio.App", "Themes");
        var packs = Directory.GetDirectories(themes).Where(d => Path.GetFileName(d) != "Base").ToDictionary(
            d => Path.GetFileName(d),
            d => Directory.GetFiles(d, "*", SearchOption.AllDirectories)
                .Where(p => p.EndsWith(".cs", StringComparison.Ordinal) || p.EndsWith(".axaml", StringComparison.Ordinal))
                .Select(p => (Name: Path.GetRelativePath(themes, p), Text: File.ReadAllText(p))).ToList());
        Assert.True(packs.Count >= ThemeList.All.Count);

        var bad = new List<string>();
        foreach (var (other, files) in packs)
        {
            var types = files.SelectMany(f => Regex.Matches(f.Text, @"\b(?:class|struct|enum|interface|record(?: struct)?)\s+([A-Z]\w+)"))
                .Select(m => m.Groups[1].Value).Distinct().ToList();
            Assert.NotEmpty(types);
            var named = new Regex($@"Themes[./]{other}\b|\b(?:{string.Join('|', types)})\b");
            foreach (var (pack, own) in packs.Where(p => p.Key != other))
            {
                bad.AddRange(own.SelectMany(f => named.Matches(f.Text).Select(m => $"{f.Name} names {m.Value} of {other}")));
            }
        }

        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad.Distinct()));
    }

    // Something still pending, a frame or a posted job, may hold the last pack for a moment: give it time.
    private static void Collect(IReadOnlyList<WeakReference> left, int kept = 0)
    {
        var deadline = Stopwatch.StartNew();
        do
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        while (left.Count(r => r.IsAlive) > kept && deadline.Elapsed < TimeSpan.FromSeconds(20));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Held(ThemeService themes) => new(themes.Pack);

    [AvaloniaTheory, MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public void Text_is_drawn_in_the_packs_font(string key)
    {
        var (family, size, heading) = key switch
        {
            "silver-palace" => ("Inter", 14, new[] { "EB Garamond", "Inter" }),
            "endfield" => ("Google Sans", 14, ["Google Sans"]),
            _ => ("Golos Text", 14, ["Golos Text"]),
        };
        string[] windows = ["Segoe UI", "Yu Gothic UI", "Microsoft YaHei UI", "Malgun Gothic"];
        var texts = new[] { FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold }
            .SelectMany(w => new[] { "Aa", "Жд" }.Select(t => new TextBlock { Text = t, FontWeight = w }))
            .ToList();
        var title = new TextBlock { Text = "Aa Жд", Classes = { "title" } };
        var panel = new StackPanel { Children = { title } };
        panel.Children.AddRange(texts);
        var window = new Window { Content = panel };
        try
        {
            App.Themes.Apply(key, ThemeMode.System);
            window.Show();
            Dispatcher.UIThread.RunJobs();

            foreach (var text in texts)
            {
                var run = Assert.Single(text.TextLayout.TextLines[0].TextRuns.OfType<ShapedTextRun>());
                var face = run.ShapedBuffer.GlyphTypeface;
                Assert.StartsWith(family, face.FamilyName);
                Assert.Equal(text.FontWeight, face.Weight);
                Assert.Equal(size, text.FontSize);
            }

            Assert.All(title.TextLayout.TextLines[0].TextRuns.OfType<ShapedTextRun>(),
                run => Assert.StartsWith(heading[0], run.ShapedBuffer.GlyphTypeface.FamilyName));
            Assert.Equal(windows, window.FontFamily.FamilyNames.Skip(1));
            Assert.Equal([.. heading.Skip(1), .. windows], title.FontFamily.FamilyNames.Skip(1));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    private static Type[] ListedTypes =>
    [
        typeof(Button), typeof(ToggleButton), typeof(TextBox), typeof(ComboBox), typeof(ComboBoxItem), typeof(CheckBox),
        typeof(ListBoxItem), typeof(ContextMenu), typeof(MenuFlyoutPresenter), typeof(MenuItem), typeof(Separator),
        typeof(ToolTip), typeof(ScrollBar), typeof(ProgressBar), typeof(Slider), typeof(Expander), typeof(HyperlinkButton),
        typeof(GridSplitter), typeof(TagChip), typeof(FolderIcon), typeof(EmptyNote), typeof(Backdrop),
    ];

    public static TheoryData<string, Type> ListedControls()
    {
        var data = new TheoryData<string, Type>();
        foreach (var entry in ThemeList.All)
        {
            foreach (var control in ListedTypes) data.Add(entry.Key, control);
        }

        return data;
    }

    [AvaloniaTheory, MemberData(nameof(ListedControls))]
    public void Every_listed_control_has_a_look_of_the_pack(string key, Type control)
    {
        try
        {
            App.Themes.Apply(key, ThemeMode.System);
            var pack = App.Themes.Pack;
            foreach (var variant in new[] { ThemeVariant.Dark, ThemeVariant.Light })
            {
                Assert.True(pack.TryGetResource(control, variant, out var own), $"{control.Name} has no look in the pack");
                Assert.True(Application.Current!.TryFindResource(control, variant, out var resolved));
                Assert.Same(own, resolved);   // not FluentTheme's
            }
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaFact]
    public void Segments_are_drawn_by_the_pack()
    {
        var list = new ListBox { ItemsSource = new[] { "Light", "Dark" }, Classes = { "segments" } };
        var window = new Window { Content = list };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(App.Themes.Pack.TryGetResource("SegmentItem", ThemeVariant.Dark, out var theme));
            Assert.Same(theme, list.ItemContainerTheme);
            var items = list.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.Equal(items[0].Bounds.Y, items[1].Bounds.Y);
        }
        finally
        {
            window.Close();
        }
    }

    // A captured pixel is RGBA.
    private static (byte R, byte G, byte B) Rgb(uint pixel) => ((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));

    [AvaloniaFact]
    public void A_selected_row_has_heavier_text_and_a_selected_tile_a_frame()
    {
        var rows = new ListBox { ItemsSource = new[] { "Paintings" }, SelectedIndex = 0 };
        var grid = new Curio.App.Views.ResultsGrid { Height = 250 };
        var window = new Window { Content = new StackPanel { Children = { rows, grid } }, Width = 400, Height = 400 };
        try
        {
            window.Show();
            var tiles = grid.FindControl<ListBox>("Tiles")!;
            tiles.ItemsSource = new[] { new Curio.App.ViewModels.FileTile(1) };
            tiles.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            var row = rows.GetVisualDescendants().OfType<ListBoxItem>().Single();
            Assert.Equal(FontWeight.SemiBold, row.FontWeight);
            Assert.DoesNotContain(row.GetVisualDescendants().OfType<Control>(), c => c.Name == "Mark");

            // The tile's painter draws the frame: 3 px of the accent around the tile.
            var tile = tiles.GetVisualDescendants().OfType<TileView>().Single();
            Assert.True(tile.IsSelected);
            var shot = window.CaptureRenderedFrame()!;
            var at = tile.TranslatePoint(new Point(-2, tile.Bounds.Height / 2), window)!.Value;
            var accent = ((ISolidColorBrush)tile.AccentBrush!).Color;
            Assert.Equal((accent.R, accent.G, accent.B), Rgb(Snapshots.PixelAt(shot, (int)at.X, (int)at.Y)));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Keyboard_focus_shows_an_outline_and_a_click_does_not()
    {
        var first = new Button { Content = "First" };
        var second = new Button { Content = "Second" };
        var window = new Window { Content = new StackPanel { Children = { first, second } }, Width = 300, Height = 200 };
        bool Outlined() => window.GetVisualDescendants().OfType<Border>().Any(b => b.Name == "FocusOutline");
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var at = first.TranslatePoint(new Point(5, 5), window)!.Value;
            window.MouseDown(at, MouseButton.Left);
            window.MouseUp(at, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.IsFocused);
            Assert.False(Outlined());

            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(second.IsFocused);
            var outline = window.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "FocusOutline");
            Assert.Equal(new Thickness(2), outline.BorderThickness);
            Assert.Equal(Token("FocusBrush"), ((ISolidColorBrush)outline.BorderBrush!).Color);
            // 2 px of line and 2 px of gap around the button.
            Assert.Equal(second.Bounds.Width + 8, outline.Bounds.Width);
            Assert.Equal(second.Bounds.Height + 8, outline.Bounds.Height);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void An_icon_follows_a_theme_change()
    {
        var themes = WithOtherPack();
        var icon = new ThemeIcon { IconKey = "InboxGeometry" };
        var window = new Window { Content = icon };
        try
        {
            themes.Apply("curio", ThemeMode.Dark);
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var curio = icon.Geometry;
            Assert.NotNull(curio);

            themes.Apply("other", ThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            Assert.Same(OtherPack.Inbox, icon.Geometry);

            themes.Apply("curio", ThemeMode.Dark);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(icon.Geometry);
            Assert.NotSame(OtherPack.Inbox, icon.Geometry);
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    private static readonly string[] CheckedAndDisabled =
    [
        "button disabled", "main disabled", "toggle checked", "place checked", "panel checked", "switch checked",
        "checkbox checked", "checkbox disabled", "row selected", "segment selected", "menu item checked", "field disabled",
    ];

    public static TheoryData<string, string> States()
    {
        var data = new TheoryData<string, string>();
        foreach (var entry in ThemeList.All)
        {
            foreach (var state in CheckedAndDisabled) data.Add(entry.Key, state);
        }

        return data;
    }

    [AvaloniaTheory, MemberData(nameof(States))]
    public void Disabled_and_checked_look_different_in_grey(string key, string state)
    {
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            App.Themes.Apply(key, mode);
            try
            {
                var plain = Greys(Sample(state, on: false));
                var shown = Greys(Sample(state, on: true));

                // Lightness alone: a change of hue with the same lightness does not count.
                // 20 pixels is a small mark, such as a menu's tick.
                var differing = plain.Zip(shown).Count(p => Math.Abs(p.First - p.Second) > 12);
                Assert.True(differing >= 20, $"{key}: {state} in {mode}: {differing} pixels differ");
            }
            finally
            {
                Restore();
            }
        }
    }

    private static Control Sample(string state, bool on)
    {
        ToggleButton Toggle(string? kind)
        {
            var toggle = new ToggleButton { Content = "With subfolders", IsChecked = on };
            if (kind is not null) toggle.Classes.Add(kind);
            return toggle;
        }

        switch (state)
        {
            case "button disabled": return new Button { Content = "Restore", IsEnabled = !on };
            case "main disabled": return new Button { Content = "Restore", Classes = { "main" }, IsEnabled = !on };
            case "toggle checked": return Toggle(null);
            case "place checked": return Toggle("place");
            case "panel checked": return Toggle("panel");
            case "switch checked": return Toggle("switch");
            case "checkbox checked": return new CheckBox { Content = "Remember", IsChecked = on };
            case "checkbox disabled": return new CheckBox { Content = "Remember", IsEnabled = !on };
            case "field disabled": return new TextBox { Text = "rousseau_tiger_buffalo", IsEnabled = !on };
            case "menu item checked":
                var menu = new MenuFlyoutPresenter();
                menu.Items.Add(new MenuItem { Header = "With subfolders", ToggleType = MenuItemToggleType.CheckBox, IsChecked = on });
                return menu;
            default:
                var list = new ListBox { ItemsSource = new[] { "Paintings", "Botanical" } };
                if (state == "segment selected") list.Classes.Add("segments");
                list.SelectedIndex = on ? 0 : -1;
                return list;
        }
    }

    private static int[] Greys(Control control)
    {
        control.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        control.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
        var window = new Window { Content = new Border { Padding = new Thickness(8), Child = control }, Width = 280, Height = 120 };
        window[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] =
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("ChromeBrush");
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var frame = window.CaptureRenderedFrame()!;
            var greys = new int[280 * 120];
            for (var y = 0; y < 120; y++)
            {
                for (var x = 0; x < 280; x++)
                {
                    var px = Snapshots.PixelAt(frame, x, y);
                    greys[(y * 280) + x] = (int)(((px & 0xFF) + (2 * ((px >> 8) & 0xFF)) + ((px >> 16) & 0xFF)) / 4);
                }
            }

            return greys;
        }
        finally
        {
            window.Close();
        }
    }

    private static Color Token(string key)
    {
        Assert.True(Application.Current!.TryGetResource(key, Application.Current.ActualThemeVariant, out var value));
        return ((ISolidColorBrush)value!).Color;
    }

    private static void Restore() => App.Themes.Apply("curio", ThemeMode.System);

    private static ThemeService WithOtherPack()
    {
        var other = new ThemeEntry("other", "Other", false, "", () => new OtherPack());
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
    internal static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

    }

    private static double Luminance(Color color)
    {
        return (0.2126 * Linear(color.R)) + (0.7152 * Linear(color.G)) + (0.0722 * Linear(color.B));

        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }

    // Curio's pack under another key, with some of its tokens replaced.
    private static ThemeService WithOwnTokens(Action<IResourceDictionary> give, Func<Control>? header = null)
    {
        var other = new ThemeEntry("other", "Other", true, "", () =>
        {
            var pack = new Renamed(ThemeList.Default.Create()) { Header = header ?? (() => new Border()) };
            give(pack.Resources);
            return pack;
        });
        return new ThemeService(Application.Current!, null) { Find = key => key == "other" ? other : ThemeList.Find(key) };
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void A_pack_has_its_own_text_sizes()
    {
        var themes = WithOwnTokens(r => r["FontSizeBody"] = 16d);
        var text = new TextBlock { Text = "Aa" };
        var field = new TextBox { Text = "Aa" };
        var window = new Window { Content = new StackPanel { Children = { text, field } } };
        try
        {
            window.Show();
            Settle(window);
            Assert.Equal((14d, 14d), (text.FontSize, field.FontSize));

            themes.Apply("other", ThemeMode.Dark);
            Settle(window);

            Assert.Equal((16d, 16d), (text.FontSize, field.FontSize));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [AvaloniaFact]
    public void Headings_take_the_heading_font_and_other_text_does_not()
    {
        var themes = WithOwnTokens(r =>
        {
            r["HeadingFontFamily"] = new FontFamily("Heading Test");
            r["HeadingFontWeight"] = FontWeight.Thin;
            r["AppNameFontWeight"] = FontWeight.ExtraLight;
        });
        var side = new TextBlock { Text = "Folders", Classes = { "heading" } };
        var panel = new PanelHeader { Title = "Jobs" };
        var empty = new EmptyNote { Title = "Nothing here", Text = "Body" };
        var strip = new Curio.App.Controls.TitleStrip();
        var body = new Button { Content = "Ok" };
        var window = new Window
        {
            Title = "Peek", Width = 400, Height = 500,
            Content = new StackPanel { Children = { side, panel, empty, strip, body } },
        };
        var shell = UiTestHarness.DemoShell(3);
        var main = new Curio.App.Views.MainWindow { DataContext = shell };
        var start = new Curio.App.Views.StartPage();
        var startWindow = new Window { Content = start };
        var dialog = new Curio.App.Views.DialogWindow { Title = "Sure?" };
        try
        {
            themes.Apply("other", ThemeMode.Dark);
            window.Show();
            main.Show();
            startWindow.Show();
            dialog.Show();
            Settle(dialog);
            Settle(window);
            Settle(main);
            Settle(startWindow);

            var headings = new[] { window, main, startWindow, (Window)dialog }
                .SelectMany(w => w.GetVisualDescendants().OfType<TextBlock>())
                .Where(t => t.IsEffectivelyVisible && t.FontFamily.Name == "Heading Test").ToList();

            Assert.Equal(
                ((string[])[Strings.NavInbox, Strings.AppTitle, "Folders", "Jobs", "Nothing here", "Peek", "Sure?"]).Order(StringComparer.Ordinal),
                headings.Select(t => t.Text).Order(StringComparer.Ordinal));
            Assert.All(headings.Where(t => t.Text != Strings.AppTitle), t => Assert.Equal(FontWeight.Thin, t.FontWeight));
            Assert.Equal(FontWeight.ExtraLight, headings.Single(t => t.Text == Strings.AppTitle).FontWeight);
        }
        finally
        {
            window.Close();
            main.Close();
            startWindow.Close();
            dialog.Close();
            Restore();
        }
    }

    [AvaloniaFact]
    public void A_filled_icon_is_filled_and_a_line_is_drawn()
    {
        static uint Middle(object drawing)
        {
            var icon = new ThemeIcon { IconKey = "TestSquare", Size = 64, Foreground = Brushes.White };
            var window = new Window { Content = icon, Width = 100, Height = 100, Background = Brushes.Black };
            window.Resources["TestSquare"] = drawing;
            try
            {
                window.Show();
                Settle(window);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var shot = window.CaptureRenderedFrame()!;
                var at = icon.TranslatePoint(new Point(icon.Bounds.Width / 2, icon.Bounds.Height / 2), window)!.Value;
                return Snapshots.PixelAt(shot, (int)at.X, (int)at.Y) & 0xFF;
            }
            finally
            {
                window.Close();
            }
        }

        Assert.Equal(255u, Middle(new FilledIcon { Data = Geometry.Parse("M4,4 L28,4 28,28 4,28 Z"), Grid = 32 }));
        Assert.Equal(0u, Middle(Geometry.Parse("M4,4 L16,4 16,16 4,16 Z")));
    }

    [AvaloniaFact]
    public void Plate_ends_point_and_notch()
    {
        static bool[] Filled(PlateShape plate, params Point[] at)
        {
            (plate.Width, plate.Height, plate.Depth, plate.Fill) = (100, 30, 10, Brushes.White);
            var window = new Window { Content = new Canvas { Children = { plate } }, Width = 120, Height = 50, Background = Brushes.Black };
            try
            {
                window.Show();
                Settle(window);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                using var shot = window.CaptureRenderedFrame()!;
                return [.. at.Select(p => (Snapshots.PixelAt(shot, (int)p.X, (int)p.Y) & 0xFF) > 128)];
            }
            finally
            {
                window.Close();
            }
        }

        Point corner = new(1, 1), middle = new(1, 15), farCorner = new(98, 1), farMiddle = new(98, 15), low = new(98, 28);
        Assert.Equal([false, true, false, true], Filled(new PlateShape { Left = PlateEnd.Point, Right = PlateEnd.Point }, corner, middle, farCorner, farMiddle));
        Assert.Equal([true, false, true, false], Filled(new PlateShape { Left = PlateEnd.Notch, Right = PlateEnd.Notch }, corner, middle, farCorner, farMiddle));
        Assert.Equal([true, true, false], Filled(new PlateShape { Cut = 10 }, corner, farCorner, low));
    }

    [AvaloniaFact]
    public async Task Toggle_does_nothing_in_a_night_only_theme()
    {
        using var tmp = new TempDir();
        var store = new AppSettingsStore(Path.Combine(tmp.Path, "settings.json"));
        store.Save(new AppSettings { Theme = "other", ThemeMode = "light" });
        var entry = new ThemeEntry("other", "Other", false, "", () => new OtherPack());
        var themes = new ThemeService(Application.Current!, store) { Find = key => key == "other" ? entry : ThemeList.Find(key) };
        var changes = 0;
        try
        {
            themes.ApplyStored();
            themes.Changed += () => changes++;

            themes.Toggle();
            await themes.Written;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal((ThemeMode.Light, true, 0), (themes.Mode, themes.IsDark, changes));
            Assert.Equal("light", store.Load().ThemeMode);
        }
        finally
        {
            Restore();
        }
    }

    [AvaloniaFact]
    public void A_pack_whose_modes_are_alike_fails()
    {
        Assert.All(ThemeList.All, entry => Assert.True(ModesDiffer(entry.Create()), $"{entry.Key}: Light is a copy of Dark"));

        var flat = new FlatPack();

        Assert.False(ModesDiffer(flat));
    }

    [AvaloniaFact]
    public void The_count_moves_to_a_header_that_shows_it()
    {
        var header = new CountingHeader();
        var themes = WithOwnTokens(_ => { }, () => header);
        var shell = UiTestHarness.DemoShell(3);
        var window = new Curio.App.Views.MainWindow { DataContext = shell };
        try
        {
            themes.Apply("other", ThemeMode.Dark);
            window.Show();
            Settle(window);
            var page = (LibraryPageViewModel)shell.CurrentPage!;
            typeof(LibraryPageViewModel).GetProperty(nameof(LibraryPageViewModel.MoreText))!.SetValue(page, "12 more in All files");
            var view = UiTestHarness.LibraryPageOf(window);
            var count = view.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "StatusText");
            var more = view.GetVisualDescendants().OfType<Button>().Single(t => t.Name == "MoreInAllLink");
            Settle(window);
            Assert.True(count.IsVisible);

            header.Show(true);
            Settle(window);
            Assert.False(count.IsVisible);
            Assert.True(more.IsEffectivelyVisible);

            header.Show(false);
            Settle(window);
            Assert.True(count.IsVisible);

            // Another pack's header starts anew: nothing of the old one stays.
            header.Show(true);
            App.Themes.Apply("curio", ThemeMode.Dark);
            Settle(window);
            Assert.True(count.IsVisible);
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [AvaloniaTheory]
    [InlineData(1, "file")]
    [InlineData(1234, "files")]
    public void The_title_gives_its_number_and_unit(int files, string unit)
    {
        var shell = UiTestHarness.DemoShell(files);

        var title = ((LibraryPageViewModel)shell.CurrentPage!).Title;

        Assert.Equal(((int?)files, unit), (title.Count, title.CountUnit));
    }

    [AvaloniaTheory]
    [InlineData(1, "tag")]
    [InlineData(91, "tags")]
    public async Task The_title_gives_the_number_of_tags(int tags, string unit)
    {
        await using var f = await TagsPageFixture.OpenAsync();
        for (var i = 0; i < tags; i++) await f.TagAsync($"tag{i}");
        var seen = new List<(string, int?)>();
        f.Page.Title.PropertyChanged += (_, _) => seen.Add((f.Page.Title.CountText, f.Page.Title.Count));

        await f.ShowAsync();
        await TagsPageFixture.UntilAsync(() => f.Page.Title.CountText.Length > 0, "the tags");

        Assert.Equal(((int?)tags, unit), (f.Page.Title.Count, f.Page.Title.CountUnit));
        // No number while there is no text of it, and never one without the other.
        Assert.All(seen, s => Assert.Equal(s.Item1.Length == 0, s.Item2 is null));
        Assert.Contains(seen, s => s.Item2 is null);
    }

    [AvaloniaFact]
    public void The_panes_and_messages_use_their_own_tokens()
    {
        static SolidColorBrush Plain(Color colour) => new(colour);
        var themes = WithOwnTokens(r =>
        {
            r["SidebarFillBrush"] = Plain(Colors.Red);
            r["PageFillBrush"] = Plain(Colors.Lime);
            r["PanelFillBrush"] = Plain(Colors.Blue);
            r["AccentFillBrush"] = Plain(Colors.Fuchsia);
            r["MessageBrush"] = Plain(Colors.Aqua);
            r["MessageTextBrush"] = Plain(Colors.Navy);
            r["MessageLinkBrush"] = Plain(Colors.Teal);
        });
        var shell = UiTestHarness.DemoShell(3);
        var window = new Curio.App.Views.MainWindow { DataContext = shell };
        var main = new Button { Content = "Ok", Classes = { "main" } };
        var enter = new Button { Content = "Ok", Classes = { "enter" } };
        var strip = new MessageStrip { DataContext = shell.ToastHost };
        var parts = new Window { Content = new StackPanel { Children = { main, enter, strip } } };
        try
        {
            themes.Apply("other", ThemeMode.Dark);
            window.Show();
            parts.Show();
            shell.ToastHost.Show(new ToastMessage("Restored", [new ToastAction("Undo", () => Task.CompletedTask)]));
            Settle(window);
            Settle(parts);
            static Color Of(IBrush? brush) => ((ISolidColorBrush)brush!).Color;
            var view = UiTestHarness.LibraryPageOf(window);

            Assert.Equal(Colors.Red, Of(view.FindControl<Border>("Sidebar")!.Background));
            Assert.Equal(Colors.Lime, Of(view.FindControl<DockPanel>("ContentPane")!.Background));
            Assert.Equal(Colors.Blue, Of(view.FindControl<Border>("Inspector")!.Background));
            foreach (var button in new[] { main, enter })
            {
                var fill = button.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                    .First(p => p.Name == "PART_ContentPresenter");
                Assert.Equal(Colors.Fuchsia, Of(fill.Background));
            }

            var plate = strip.FindControl<Border>("Strip")!;
            Assert.Equal(Colors.Aqua, Of(plate.Background));
            Assert.Equal(Colors.Navy, Of(strip.FindControl<TextBlock>("MessageText")!.Foreground));
            var buttons = strip.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Equal(Colors.Teal, Of(buttons.Single(b => b.Classes.Contains("link")).Foreground));
            Assert.Equal(Colors.Navy, Of(buttons.Single(b => b.Name == "CloseMessage").Foreground));
        }
        finally
        {
            window.Close();
            parts.Close();
            Restore();
        }
    }

    private sealed class CountingHeader : Border, IPageHeader
    {
        public bool ShowsCount { get; private set; }

        public event Action? ShowsCountChanged;

        public void Show(bool count)
        {
            ShowsCount = count;
            ShowsCountChanged?.Invoke();
        }

        public double SidebarEdge
        {
            set { }
        }

        public double SidebarRoom => double.PositiveInfinity;

        public event Action? SidebarRoomChanged
        {
            add { }
            remove { }
        }

        public Control SearchField { get; } = new Border();

        public void FocusSearch()
        {
        }

        public void FocusPanel(RightPaneTab tab)
        {
        }
    }

    // A pack with two modes and one set of colours.
    private sealed class FlatPack : ThemePack
    {
        public FlatPack()
        {
            foreach (var key in TokenKeys.Brushes) Resources[key] = new SolidColorBrush(Colors.Gray);
        }

        public override string Key => "flat";

        public override ITilePainter TilePainter { get; } = new NoPainter();

        public override Control CreateHeader() => new Border();

        public override Control CreatePreviewFrame() => new Border();
    }

    private sealed class EmptyPack : ThemePack
    {
        public override string Key => "empty";

        public override ITilePainter TilePainter { get; } = new NoPainter();

        public override Control CreateHeader() => new Border();

        public override Control CreatePreviewFrame() => new Border();
    }

    // Another pack around one, under another key, so that ThemeService swaps to it.
    private sealed class Renamed : ThemePack
    {
        public Renamed(ThemePack inner) => Add(inner);

        public Action? Released { get; init; }

        public override void Release() => Released?.Invoke();

        public override string Key => "other";

        public override ITilePainter TilePainter { get; } = new NoPainter();

        public Func<Control> Header { get; init; } = () => new Border();

        public override Control CreateHeader() => Header();

        public override Control CreatePreviewFrame() => new Border();
    }

    private sealed class NoPainter : ITilePainter
    {
        public Size CellSize => new(100, 100);

        public void Measure(TileView tile, Size size)
        {
        }

        public void Paint(DrawingContext context, TileView tile, in TileState state)
        {
        }
    }

    private sealed class OtherPack : ThemePack
    {
        public static Geometry Inbox { get; } = Geometry.Parse("M0,0 L20,20");

        public OtherPack()
        {
            Resources["InboxGeometry"] = Inbox;
            Resources["SurfaceBaseBrush"] = new SolidColorBrush(Colors.Magenta);
            Add(new Style(x => x.OfType<Button>()) { Setters = { new Setter(Control.TagProperty, "other") } });
        }

        public override string Key => "other";

        public override bool HasLight => false;

        public override ITilePainter TilePainter { get; } = new NoPainter();

        public override Control CreateHeader() => new Border();

        public override Control CreatePreviewFrame() => new Border();
    }
}
