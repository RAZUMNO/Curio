using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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

    // What a pack lacks, looked up in the pack alone.
    private static List<string> Missing(ThemePack pack, ThemeVariant variant) =>
    [
        .. TokenKeys.Brushes.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is IBrush)),
        .. TokenKeys.Icons.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is Geometry)),
        .. TokenKeys.PackMetrics.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is not null)),
        .. TokenKeys.Pictures.Where(k => !(pack.TryGetResource(k, variant, out var v) && v is Geometry or IDataTemplate)),
    ];

    [AvaloniaTheory, MemberData(nameof(PacksAndModes))]
    public void A_pack_has_every_token(string key, bool dark) =>
        Assert.Empty(Missing(ThemeList.Find(key).Create(), dark ? ThemeVariant.Dark : ThemeVariant.Light));

    [AvaloniaFact]
    public void The_shared_metrics_are_in_the_shared_dictionary()
    {
        var shared = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://Curio.App/Themes/Shared.axaml"));

        Assert.NotEmpty(TokenKeys.SharedMetrics);
        Assert.All(TokenKeys.SharedMetrics, k => Assert.True(shared.TryGetResource(k, ThemeVariant.Dark, out _), $"{k} missing"));
        Assert.All(TokenKeys.PackMetrics, k => Assert.False(shared.ContainsKey(k), $"{k} is shared"));
    }

    [AvaloniaFact]
    public void An_empty_pack_fails_the_pack_checks()
    {
        var empty = new EmptyPack();

        var missing = Missing(empty, ThemeVariant.Dark);

        // The tile's own three come with every pack.
        string[] given = ["TilePainter", "TileCellWidth", "TileCellHeight"];
        Assert.Equal(TokenKeys.Brushes.Count + TokenKeys.Icons.Count + TokenKeys.PackMetrics.Count + TokenKeys.Pictures.Count - given.Length, missing.Count);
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
        var listed = TokenKeys.Brushes.Concat(TokenKeys.Icons).Concat(TokenKeys.PackMetrics).Concat(TokenKeys.Pictures).ToHashSet();

        var used = files.SelectMany(f => Regex.Matches(f, "\\{(?:Static|Dynamic)Resource ([A-Za-z0-9]+)\\}|IconKey=\"([A-Za-z]+)\""))
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Distinct();

        Assert.Empty(used.Where(k => !listed.Contains(k) && !defined.Contains(k)).Order());
    }

    [AvaloniaFact]
    public void A_pack_replaces_one_controls_shape_by_its_templates_key()
    {
        var replaced = new FuncControlTemplate<Button>((_, _) => new Border { Name = "Slanted" });
        var other = new ThemeEntry("other", "Other", () =>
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
        var other = new ThemeEntry("other", "Other", () => new Renamed(ThemeList.Default.Create()) { Released = () => released++ });
        var themes = new ThemeService(Application.Current!, null) { Find = key => key == "other" ? other : ThemeList.Find(key) };
        var window = new Window
        {
            Content = new StackPanel
            {
                Children =
                {
                    new Button { Content = "Ok" }, new TextBox(), new ComboBox(), new TagChip { Text = "a" }, new FolderIcon(),
                    new ThemeIcon { IconKey = "InboxGeometry" }, new ListBox { ItemsSource = new[] { "a" } },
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

            // Something still pending, a frame or a posted job, may hold the last pack for a moment: give it time.
            var deadline = Stopwatch.StartNew();
            do
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
            while (left.Any(r => r.IsAlive) && deadline.Elapsed < TimeSpan.FromSeconds(20));

            Assert.Equal(4, released);
            Assert.Equal(0, left.Count(r => r.IsAlive));
        }
        finally
        {
            window.Close();
            Restore();
        }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference Held(ThemeService themes) => new(themes.Pack);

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

    private static Type[] ListedTypes =>
    [
        typeof(Button), typeof(ToggleButton), typeof(TextBox), typeof(ComboBox), typeof(ComboBoxItem), typeof(CheckBox),
        typeof(ListBoxItem), typeof(ContextMenu), typeof(MenuFlyoutPresenter), typeof(MenuItem), typeof(Separator),
        typeof(ToolTip), typeof(ScrollBar), typeof(ProgressBar), typeof(Slider), typeof(Expander), typeof(HyperlinkButton),
        typeof(GridSplitter), typeof(TagChip), typeof(FolderIcon), typeof(EmptyNote),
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

    public static TheoryData<string> States() => new(
        "button disabled", "main disabled", "toggle checked", "place checked", "panel checked", "switch checked",
        "checkbox checked", "checkbox disabled", "row selected", "segment selected", "menu item checked", "field disabled");

    [AvaloniaTheory, MemberData(nameof(States))]
    public void Disabled_and_checked_look_different_in_grey(string state)
    {
        foreach (var mode in new[] { ThemeMode.Dark, ThemeMode.Light })
        {
            App.Themes.Apply("curio", mode);
            try
            {
                var plain = Greys(Sample(state, on: false));
                var shown = Greys(Sample(state, on: true));

                // Lightness alone: a change of hue with the same lightness does not count.
                // 20 pixels is a small mark, such as a menu's tick.
                var differing = plain.Zip(shown).Count(p => Math.Abs(p.First - p.Second) > 12);
                Assert.True(differing >= 20, $"{state} in {mode}: {differing} pixels differ");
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

        public override Control CreateHeader() => new Border();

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
