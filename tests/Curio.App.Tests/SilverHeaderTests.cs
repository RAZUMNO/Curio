using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Themes;
using Curio.App.Themes.SilverPalace;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Silver Palace's header: what shows at which size, and what it must never cover.</summary>
public sealed class SilverHeaderTests : IDisposable
{
    public SilverHeaderTests() => App.Themes.Apply(SilverPalaceTheme.ThemeKey, ThemeMode.System);

    public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);

    private static Rect Box(Window window, Visual control) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static SilverHeader Header(Window window) => window.GetVisualDescendants().OfType<SilverHeader>().Single();

    private static T Part<T>(Window window, string name) where T : Control =>
        Header(window).GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static async Task<FolderFixture> OpenAsync(int width, int height = 900)
    {
        var f = await FolderFixture.OpenAsync(6, width: width, height: height);
        await f.UntilAsync(() => f.Page.Places.Single(p => p.Key == "inbox").Count == 6);
        TagChipsTests.Pump(f);
        return f;
    }

    [AvaloniaTheory]
    [InlineData(1440, true, true, true, false)]
    [InlineData(1200, true, true, true, false)]
    [InlineData(1199, true, true, false, false)]
    [InlineData(1100, true, true, false, false)]
    [InlineData(1099, true, false, false, false)]
    [InlineData(1440, false, false, false, true)]
    [InlineData(900, false, false, false, true)]
    public void Layout_by_width_and_height(double width, bool art, bool medallion, bool raven, bool low) =>
        Assert.Equal(new SilverHeaderLayout(medallion, raven, low), SilverHeaderLayout.For(width, art));

    [AvaloniaTheory]
    [InlineData(900, 900)]
    [InlineData(1040, 900)]
    [InlineData(1100, 900)]
    [InlineData(1199, 900)]
    [InlineData(1200, 900)]
    [InlineData(1440, 900)]
    [InlineData(1920, 900)]
    [InlineData(1440, 640)]
    [InlineData(900, 560)]
    public async Task Each_size_shows_its_parts(int width, int height)
    {
        await using var f = await OpenAsync(width, height);
        var window = f.Window;
        var wanted = SilverHeaderLayout.For(width, height >= 700);
        var header = Header(window);

        Assert.Equal(wanted.Low ? 104 : 152, header.Bounds.Height, 0.5);
        Assert.Equal(wanted.Medallion, Part<Control>(window, "Medallion").IsEffectivelyVisible);
        Assert.Equal(wanted.Raven, Part<Control>(window, "Raven").IsEffectivelyVisible);
        Assert.Equal(wanted.Medallion, ((IPageHeader)header).ShowsCount);
        Assert.Equal(!wanted.Medallion, f.Named<TextBlock>("StatusText").IsVisible);
        Assert.True(double.IsPositiveInfinity(((IPageHeader)header).SidebarRoom));

        var search = Box(window, f.Named<TextBox>("SearchText"));
        Assert.True(search.Width >= 240, $"search is {search.Width} wide");
        // Nothing of the header is pushed out, or onto its neighbour.
        var logo = Box(window, f.Named<Button>("LibraryMenuButton"));
        var add = Box(window, f.Named<Button>("AddMoreButton"));
        var caption = Box(window, f.Named<Button>("MinimizeButton"));
        Assert.True(search.Left > logo.Right, $"search at {search.Left}, the logo ends at {logo.Right}");
        Assert.True(add.Right <= width && (add.Top >= caption.Bottom - 1 || add.Right <= caption.Left), $"add {add}, buttons {caption}");
        var plates = header.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("plate") && b.IsEffectivelyVisible)
            .Select(b => Box(window, b)).ToList();
        Assert.Equal(8, plates.Count);
        for (var i = 1; i < plates.Count; i++) Assert.True(plates[i - 1].Right < plates[i].Left, $"{plates[i - 1]} on {plates[i]}");
        Assert.True(plates[0].Left >= 0 && plates[^1].Right <= width);
        Assert.True(plates.All(p => p.Bottom <= header.Bounds.Height), "a plate below the band");
        // The medallion's drawing never lies under what is typed: the text starts past its icon.
        if (wanted.Medallion)
        {
            var rosette = Box(window, Part<Control>(window, "Seal"));
            var text = search.Left + f.Named<TextBox>("SearchText").GetVisualDescendants()
                .OfType<Avalonia.Controls.Presenters.TextPresenter>().Single().TranslatePoint(default, f.Named<TextBox>("SearchText"))!.Value.X;
            Assert.True(rosette.Right <= text, $"the rosette reaches {rosette.Right}, the text starts at {text}");
        }

        if (wanted.Raven)
        {
            var raven = Box(window, Part<Control>(window, "Raven"));
            Assert.All(plates, p => Assert.False(p.Intersects(raven), $"the raven lies on {p}"));
            Assert.False(raven.Intersects(search));
        }
    }

    [AvaloniaTheory]
    [InlineData(900, 900, 500_000)]
    [InlineData(1100, 900, 500_000)]
    [InlineData(1440, 900, 500_000)]
    [InlineData(900, 900, 12_480)]
    [InlineData(1440, 900, 12_480)]
    [InlineData(900, 560, 12_480)]
    [InlineData(900, 560, 500_000)]
    public async Task Big_numbers_fit(int width, int height, int count)
    {
        await using var f = await OpenAsync(width, height);
        foreach (var place in f.Page.Places) place.Count = place.Key == "tags" ? 2 * count : count;
        var number = Part<TextBlock>(f.Window, "CountNumber");
        number.SetCurrentValue(TextBlock.TextProperty, 1_000_000.ToString("N0", System.Globalization.CultureInfo.CurrentCulture));
        TagChipsTests.Pump(f);
        var tail = count == 500_000 && height == 900 ? "" : $"-{height}-{count}";
        Snapshots.Capture(f.Window, $"sp-header-big-{width}{tail}");

        var ribbons = Header(f.Window).GetVisualDescendants().OfType<Panel>().Where(p => p.Name == "Ribbon" && p.IsEffectivelyVisible).ToList();
        Assert.Equal(4, ribbons.Count);
        var boxes = ribbons.Select(r => Box(f.Window, r)).ToList();
        foreach (var (ribbon, box) in ribbons.Zip(boxes))
        {
            var text = ribbon.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"{text.Text} is cut");
            var plate = Box(f.Window, ribbon.FindAncestorOfType<Button>()!);
            Assert.True(box.Left >= plate.Left - 0.5 && box.Right <= plate.Right + 0.5 && box.Top > plate.Top, $"{box} leaves {plate}");
            Assert.True(box.Top >= 0 && box.Right <= width);
        }

        for (var i = 1; i < boxes.Count; i++) Assert.False(boxes[i - 1].Intersects(boxes[i]));
        // A count may cover a corner of the drawing, as in the game, but never the name.
        var names = Header(f.Window).GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && t.Classes.Contains("placename")).ToList();
        if (width >= 1100 || height < 700) Assert.Equal(4, names.Count);
        foreach (var name in names)
        {
            // The line is higher than its letters: these start about a quarter down.
            var line = Box(f.Window, name);
            var letters = line.WithY(line.Y + (line.Height / 4)).WithHeight(line.Height * 3 / 4);
            Assert.All(boxes, box => Assert.False(box.Deflate(0.5).Intersects(letters), $"the ribbon {box} covers {name.Text} {letters}"));
        }

        var icons = Header(f.Window).GetVisualDescendants().OfType<ThemeIcon>()
            .Where(i => i.IsEffectivelyVisible && i.FindAncestorOfType<Button>() is { } b && b.Classes.Contains("plate"))
            .Select(i => Box(f.Window, i)).ToList();
        Assert.Equal(8, icons.Count);
        foreach (var icon in icons) Assert.All(boxes, box => Assert.True(box.Bottom <= icon.Center.Y + 0.5, $"{box} covers half of {icon}"));

        if (width >= 1100 && height >= 700)
        {
            // Inside the rosette's inner ring, 150 across.
            var fit = Box(f.Window, Part<Control>(f.Window, "CountFit"));
            Assert.True(fit.Width <= 140.5 && Math.Abs(fit.Center.X - (width / 2.0)) < 1, $"{fit}");
        }
    }

    // docs/design/boards/silver-palace.html, in pixels of the page.
    [AvaloniaFact]
    public async Task The_spaces_are_the_drawings()
    {
        await using var f = await OpenAsync(1440);
        var window = f.Window;
        var header = Header(window);
        var plate = Box(window, header.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("plate")));
        var ribbon = Box(window, header.GetVisualDescendants().OfType<Panel>().First(p => p.Name == "Ribbon"));
        Assert.Equal(new Rect(18, 81, 98, 64), plate);
        Assert.Equal((84.0, 16.0, 116.0), (ribbon.Top, ribbon.Height, ribbon.Right));
        // The drawing stands in the upper part of its plate, as in the game: from a tenth to over a half of its height.
        var icon = Box(window, header.GetVisualDescendants().OfType<ThemeIcon>().First(i => i.FindAncestorOfType<Button>() is { } b && b.Classes.Contains("plate")));
        Assert.Equal((87.0, 30.0, plate.Center.X), (icon.Top, icon.Height, icon.Center.X));
        Assert.Equal(16, Box(window, Part<Control>(window, "Wordmark")).Left);
        Assert.Equal(56, Box(window, Part<Control>(window, "Raven")).Top);
        Assert.Equal((31.0, 69.0), (Box(window, f.Named<TextBox>("SearchText")).Top, Box(window, f.Named<TextBox>("SearchText")).Bottom));
        Assert.Equal((31.0, 69.0), (Box(window, f.Named<Button>("AddMoreButton")).Top, Box(window, f.Named<Button>("AddMoreButton")).Bottom));
        Assert.True(Box(window, f.Named<Button>("CloseButton")).Bottom <= 31);

        // The line under Folders: 7 below the heading's box, 6 above the first row.
        var heading = Box(window, f.Named<Border>("FolderHeading"));
        var rows = Box(window, f.Named<ListBox>("FolderList"));
        Assert.Equal((172.0, 205.0, 211.0), (heading.Top, heading.Bottom, rows.Top));
        Assert.Equal(FontWeight.Normal, window.FontWeight);
    }

    // A name's letters as drawn, g, j and y with their lower ends.
    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(1200, 900)]
    [InlineData(1040, 900)]
    [InlineData(900, 560)]
    public async Task The_names_lie_inside_their_plates(int width, int height)
    {
        await using var f = await OpenAsync(width, height);
        var names = Header(f.Window).GetVisualDescendants().OfType<TextBlock>()
            .Where(t => (t.Classes.Contains("placename") || t.Classes.Contains("label")) && t.IsEffectivelyVisible).ToList();
        Assert.NotEmpty(names);
        foreach (var name in names) name.SetCurrentValue(TextBlock.TextProperty, "Tgjy");
        TagChipsTests.Pump(f);

        foreach (var name in names)
        {
            var line = name.TextLayout.TextLines[0];
            var run = line.TextRuns.OfType<Avalonia.Media.TextFormatting.ShapedTextRun>().Single().GlyphRun;
            var ink = run.BuildGeometry().Bounds;   // the baseline's origin is where the run says it is
            var top = line.Baseline + ink.Top - run.BaselineOrigin.Y;
            var bottom = line.Baseline + ink.Bottom - run.BaselineOrigin.Y;
            Assert.True(top >= 0 && bottom <= name.Bounds.Height, $"cut: ink {top:0.0} to {bottom:0.0} of {name.Bounds.Height}");
            var plate = Box(f.Window, name.FindAncestorOfType<Button>()!);
            var at = Box(f.Window, name).Top;
            Assert.True(at + bottom <= plate.Bottom - 3, $"the ink ends at {at + bottom}, the plate at {plate.Bottom}");
        }
    }

    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(900, 560)]
    public async Task The_waiting_mark_stays_inside_its_plate(int width, int height)
    {
        await using var f = await OpenAsync(width, height);
        var mark = Header(f.Window).GetVisualDescendants().OfType<Control>().First(c => c.Name == "Waiting" && c.IsEffectivelyVisible);
        var plate = Box(f.Window, mark.FindAncestorOfType<Button>()!);
        Assert.True(plate.Contains(Box(f.Window, mark)), $"{Box(f.Window, mark)} leaves {plate}");
    }

    [AvaloniaTheory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public async Task The_header_fills_any_width(double scale)
    {
        await using var f = await OpenAsync(3840);
        f.Window.Background = Brushes.Magenta;
        f.Window.SetRenderScaling(scale);
        TagChipsTests.Pump(f);
        using var frame = Snapshots.Capture(f.Window, $"sp-header-3840-{scale * 100:0}");

        var rows = (int)(152 * scale) - 1;
        for (var y = 0; y < rows; y += 3)
        {
            for (var x = 0; x < frame.PixelSize.Width; x++)
            {
                var pixel = Snapshots.PixelAt(frame, x, y) & 0x00FFFFFF;
                Assert.False(pixel == 0x00FF00FF, $"the window shows through at {x},{y}");
            }
        }

        // No seam in the gold: at every tile border the columns on both sides mirror each other. The borders are
        // looked for, wherever the brush puts its first tile. What lies on the band is hidden first.
        foreach (var over in Header(f.Window).GetVisualDescendants().OfType<Control>()
                     .Where(c => c.Name is "Raven" or "Medallion" || (c is Button && c.Classes.Contains("plate"))))
        {
            over.Opacity = 0;
        }

        TagChipsTests.Pump(f);
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        using var bare = f.Window.CaptureRenderedFrame()!;
        var gold = Box(f.Window, Part<Border>(f.Window, "Gold"));
        int top = (int)((gold.Top + 8) * scale), bottom = (int)((gold.Bottom - 6) * scale);
        bool Close(uint a, uint b) =>
            Enumerable.Range(0, 3).All(c => Math.Abs((int)((a >> (8 * c)) & 0xFF) - (int)((b >> (8 * c)) & 0xFF)) <= 6);
        bool Mirrored(int at) => Enumerable.Range(0, 8).All(i => Enumerable.Range(top, bottom - top)
            .All(y => Close(Snapshots.PixelAt(bare, at - 1 - i, y), Snapshots.PixelAt(bare, at + i, y))));
        var borders = Enumerable.Range(8, bare.PixelSize.Width - 16).Where(Mirrored).ToList();

        Assert.True(borders.Count >= 3, $"{borders.Count} mirrored tile borders in the gold");
        for (var i = 1; i < borders.Count; i++) Assert.Equal(1152 * scale, borders[i] - borders[i - 1], 1.0);
    }

    [AvaloniaTheory]
    [InlineData(1440)]
    [InlineData(1000)]
    public async Task The_count_is_said_once(int width)
    {
        await using var f = await OpenAsync(width);
        var said = f.Window.GetVisualDescendants().OfType<TextBlock>()
            .Where(t => t.IsEffectivelyVisible && AutomationProperties.GetLiveSetting(t) != AutomationLiveSetting.Off
                && t.Text == f.Page.Title.CountText)
            .ToList();
        Assert.Single(said);
        // What only draws the number is not read out again.
        if (width >= 1100)
        {
            foreach (var name in new[] { "CountNumber", "CountWord" })
            {
                Assert.Equal(AccessibilityView.Raw, AutomationProperties.GetAccessibilityView(Part<TextBlock>(f.Window, name)));
            }
        }
    }

    [AvaloniaFact]
    public async Task Empty_parts_drag_the_window()
    {
        await using var f = await OpenAsync(1440);
        var raven = Box(f.Window, Part<Control>(f.Window, "Raven"));
        var medallion = Box(f.Window, Part<Control>(f.Window, "Medallion"));
        foreach (var at in new[] { raven.Center, new Point(medallion.Center.X, 20), new Point(raven.Left - 100, 110), new Point(300, 20) })
        {
            var hit = Assert.IsAssignableFrom<Visual>(f.Window.InputHitTest(at));
            Assert.Contains(hit.GetSelfAndVisualAncestors().OfType<Control>(), c => c.Name == "TitleBar");
        }
    }

    [AvaloniaFact]
    public async Task What_waits_has_a_mark_on_its_plate()
    {
        await using var f = await OpenAsync(1440);
        bool Marked(string key) => Header(f.Window).GetVisualDescendants().OfType<StateButton>()
            .Single(b => b.DataContext is PlaceViewModel p && p.Key == key)
            .GetVisualDescendants().OfType<Control>().Single(c => c.Name == "Waiting").IsEffectivelyVisible;
        Assert.True(Marked("inbox"));
        Assert.False(Marked("all"));
        f.Page.Places.Single(p => p.Key == "all").Waits = true;
        Assert.True(Marked("all"));
    }

    [AvaloniaFact]
    public async Task The_pictures_are_freed_with_the_pack()
    {
        await using var f = await OpenAsync(1440);
        using (Snapshots.Capture(f.Window, "sp-header-1440")) { }
        Assert.True(SilverPictures.Held > 0);
        Assert.True(Rosette.Cached > 0);

        App.Themes.Apply("curio", ThemeMode.System);
        TagChipsTests.Pump(f);

        Assert.Equal(0, SilverPictures.Held);
        Assert.Equal(0, Rosette.Cached);
    }

    // One bitmap per size and scale, however often it is drawn, and none of a scale that is no longer drawn.
    [AvaloniaFact]
    public void The_rosette_is_drawn_once_per_size_and_scale()
    {
        Rosette.Release();
        var window = new Window
        {
            Width = 600, Height = 300,
            Content = new StackPanel
            {
                Orientation = Avalonia.Layout.Orientation.Horizontal,
                Children = { new Rosette { Width = 200, Height = 200 }, new Rosette { Width = 200, Height = 200 } },
            },
        };
        try
        {
            window.Show();
            using (Snapshots.Capture(window, "sp-rosette")) { }
            Assert.Equal(1, Rosette.Cached);
            window.SetRenderScaling(1.5);
            Dispatcher.UIThread.RunJobs();
            using (Snapshots.Capture(window, "sp-rosette-150")) { }
            Assert.Equal(1, Rosette.Cached);
        }
        finally
        {
            window.Close();
            Rosette.Release();
        }
    }

    // A window moved between two monitors keeps the pictures of the one it is on only.
    [AvaloniaFact]
    public async Task A_scale_that_is_left_keeps_no_bitmap()
    {
        await using var f = await OpenAsync(1440);
        f.Named<ListBox>("Tiles").SelectedIndex = 0;
        var painter = (SilverTilePainter)App.Themes.Pack.TilePainter;
        (int, int, int) Held()
        {
            TagChipsTests.Pump(f);
            using (Snapshots.Capture(f.Window, "sp-scale")) { }
            return (SilverPictures.Held, Rosette.Cached, painter.Cached);
        }

        var at100 = Held();
        Assert.Equal((5, 1, 1), at100);   // gold, raven, plate, sky and night, the medallion, the curls
        foreach (var scale in new[] { 1.5, 1.0, 1.25 })
        {
            f.Window.SetRenderScaling(scale);
            Assert.Equal(at100, Held());
        }
    }
}
