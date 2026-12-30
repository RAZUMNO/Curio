using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Markup.Xaml.Styling;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.Themes.SilverPalace;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.Tests;

public class TilePainterTests
{
    private static TileInfo Info(long id, string? name = null) =>
        new(id, "image/png", "png", 64, 48, null, 1, DecodeState.Ok, "inbox", name);

    [AvaloniaTheory]
    [InlineData(156, 204, true)]
    [InlineData(300, 200, false)]
    [InlineData(200, 200, true)]
    [InlineData(0, 10, false)]
    public void A_picture_fills_only_when_little_is_cut(int width, int height, bool fills) =>
        Assert.Equal(fills, TileView.Fills(new Size(width, height), new Size(156, 204)));

    /// <summary>Keeps the name it was measured with in the tile's slot, and reports what each paint found there.</summary>
    private sealed class CountingPainter : ITilePainter
    {
        public int Measured { get; private set; }

        public List<(object? Laid, string? Title)> Painted { get; } = [];

        public Size CellSize => new(164, 212);

        public void Measure(TileView tile, Size size)
        {
            Measured++;
            tile.LayoutCache = tile.Title;
        }

        public void Paint(DrawingContext context, TileView tile, in TileState state) =>
            Painted.Add((tile.LayoutCache, tile.Title));
    }

    [AvaloniaFact]
    public void A_painter_is_measured_again_before_it_draws_anything_changed()
    {
        var painter = new CountingPainter();
        var first = new FileTile(1) { Info = Info(1, "first.png") };
        var second = new FileTile(2) { Info = Info(2, "second.png") };
        var tile = new TileView { Painter = painter, Width = 156, Height = 204, DataContext = first };
        var window = new Window { Content = tile, Width = 300, Height = 300 };
        try
        {
            window.Show();
            void Draw()
            {
                Dispatcher.UIThread.RunJobs();
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                window.CaptureRenderedFrame()!.Dispose();
            }

            Draw();
            Assert.Equal("first", tile.Title);
            Assert.Equal(("first", "first"), ((string?)painter.Painted[^1].Laid, painter.Painted[^1].Title));

            // The same size: no arrange pass comes, and the painter still hears of it.
            void Again(string what, Action change)
            {
                var (measured, painted) = (painter.Measured, painter.Painted.Count);
                change();
                Draw();
                Assert.True(painter.Painted.Count > painted, $"{what}: not drawn");
                Assert.True(painter.Measured == measured + 1, $"{what}: measured {painter.Measured - measured} times");
                Assert.Equal(painter.Painted[^1].Title, painter.Painted[^1].Laid);
            }

            Again("another file", () => tile.DataContext = second);
            Assert.Equal("second", tile.Title);
            Again("info", () => second.Info = Info(2, "renamed.png"));
            Assert.Equal("renamed", tile.Title);
            Again("badge", () => second.Badge = "GIF");
            Again("font size", () => tile.FontSize = 15);
            Again("font", () => tile.SetValue(Avalonia.Controls.Documents.TextElement.FontFamilyProperty, new FontFamily("serif")));
            Again("badge's brush", () => tile.BadgeForeground = Brushes.Red);
            Again("text brush", () => tile.SetValue(Avalonia.Controls.Documents.TextElement.ForegroundProperty, Brushes.Blue));

            var other = new CountingPainter();
            tile.Painter = other;
            Draw();
            Assert.Equal(1, other.Measured);
            Assert.Equal("renamed", other.Painted[^1].Laid);

            var before = other.Measured;
            second.Thumbnail = Picture();
            tile.IsSelected = true;
            Draw();
            Assert.Equal(before, other.Measured);
        }
        finally
        {
            window.Close();
        }
    }

    // The capitals and digits, not the line box, stand in the middle of the plate.
    [AvaloniaTheory]
    [InlineData("0:07", 1.0)]
    [InlineData("0:07", 1.25)]
    [InlineData("0:07", 1.5)]
    [InlineData("0:07", 2.0)]
    [InlineData("GIF", 1.0)]
    [InlineData("GIF", 1.25)]
    [InlineData("GIF", 1.5)]
    [InlineData("GIF", 2.0)]
    public void A_badges_letters_stand_in_the_middle_of_its_plate(string badge, double scale)
    {
        var file = new FileTile(1) { Info = Info(1), Badge = badge };
        var tile = new TileView { DataContext = file, Width = 156, Height = 204 };
        var window = new Window { Content = new Canvas { Children = { tile } }, Width = 300, Height = 300 };
        window.Styles.Add(new StyleInclude((Uri?)null) { Source = new Uri("avares://Curio/Views/TileStyles.axaml") });
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            // Plain colours, so that the letters' pixels can be told from the plate's.
            tile.Background = Brushes.Black;
            tile.BadgeBackground = Brushes.Blue;
            tile.BadgeForeground = Brushes.White;
            tile.IconBrush = Brushes.Black;
            Dispatcher.UIThread.RunJobs();
            var frame = Snapshots.Capture(window, $"badge-{badge.Replace(':', '-')}-{scale * 100:0}");
            var plateTop = (tile.Bounds.Height - tile.BadgeMargin.Bottom - tile.BadgeHeight) * scale;
            var plateBottom = plateTop + (tile.BadgeHeight * scale);

            // How white the whitest pixel of a row is: red is 0 in the plate and round it.
            var rows = Enumerable.Range((int)plateTop, (int)Math.Ceiling(tile.BadgeHeight * scale))
                .Select(y => (Y: y, Cover: Enumerable.Range((int)(tile.BadgeMargin.Left * scale), (int)(40 * scale))
                    .Max(x => (Snapshots.PixelAt(frame, x, y) >> 8) & 255) / 255.0))
                .Where(row => row.Cover > 0.02)
                .ToList();

            // A row that a letter covers in part counts for that part.
            var above = rows[0].Y + 1 - rows[0].Cover - plateTop;
            var below = plateBottom - (rows[^1].Y + rows[^1].Cover);
            Assert.True(Math.Abs(above - below) <= 1, $"{above} above, {below} below");
        }
        finally
        {
            window.Close();
        }
    }

    private static Bitmap Picture() => new WriteableBitmap(new PixelSize(8, 8), new Vector(96, 96));

    [AvaloniaFact]
    public void The_placeholder_follows_the_file_and_the_theme()
    {
        var first = new FileTile(1) { Info = Info(1) };
        var tile = new TileView { DataContext = first };
        var window = new Window { Content = tile, Width = 300, Height = 300 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var image = tile.Icon;
            Assert.NotNull(image);
            Assert.Same(image, tile.Icon);

            first.Info = Info(1) with { Mime = "video/mp4" };
            Assert.NotSame(image, tile.Icon);

            var drawn = Geometry.Parse("M0,0 L20,20");
            window.Resources["PlaceholderVideoGeometry"] = drawn;
            Assert.Same(drawn, tile.Icon);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Selected_hovered_and_focused_look_different_in_grey(string variant)
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false }, 8,
            theme: variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light);
        AssertStatesDiffer(grid, 4, $"mda-tile-states-{variant}");
    }

    private static IDisposable Endfield(ThemeMode mode)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, mode);
        return new Restore();
    }

    private static uint Rgb(WriteableBitmap frame, double x, double y)
    {
        var p = Snapshots.PixelAt(frame, (int)x, (int)y);
        using var locked = frame.Lock();
        var (red, blue) = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? (p & 255, (p >> 16) & 255) : ((p >> 16) & 255, p & 255);
        return (red << 16) | (p & 0xFF00) | blue;
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.Light)]
    public async Task Endfields_states_differ_in_grey(ThemeMode mode)
    {
        using var endfield = Endfield(mode);
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false, Info = Named }, 8);
        AssertStatesDiffer(grid, 8, $"ef-{(mode == ThemeMode.Dark ? "dark" : "light")}-tile-states");
    }

    // The ring round a selected tile, and the + in the crossing of the gaps, are the mode's also when it changes while
    // the tiles are shown.
    [AvaloniaFact]
    public async Task A_tile_follows_the_mode()
    {
        using var endfield = Endfield(ThemeMode.Dark);
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false, Info = Named }, 12);
        grid.Vm.Selection.Select(1);
        var tile = grid.Tiles[1];
        var at = tile.TranslatePoint(default, grid.Window)!.Value;
        var plain = grid.Tiles[0].TranslatePoint(new Point(grid.Tiles[0].Bounds.Width, grid.Tiles[0].Bounds.Height), grid.Window)!.Value;

        (uint Ring, uint Gap, uint Cross, uint Bar) Look(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = Snapshots.Capture(grid.Window, name);
            return (Rgb(frame, at.X - 4, at.Y + 100), Rgb(frame, at.X - 1, at.Y + 100), Rgb(frame, plain.X + 8, plain.Y + 5),
                Rgb(frame, at.X + tile.Bounds.Width - 4, at.Y + tile.Bounds.Height - 15));
        }

        var dark = Look("ef-dark-tile-selected");
        Assert.True(dark is { Ring: 0xFFFFFF, Cross: 0x4A4A4A, Bar: 0xFFF500 } && dark.Gap != 0xFFFFFF, $"dark {dark}");

        App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Light);
        var light = Look("ef-light-tile-selected");
        Assert.True(light is { Ring: 0x191919, Cross: 0xB9B9B8, Bar: 0xFFF500 } && light.Gap != 0x191919, $"light {light}");
    }

    // The + under a row that has just been scrolled out of sight still shows.
    [AvaloniaFact]
    public async Task Scrolling_cuts_no_mark_between_the_tiles()
    {
        using var endfield = Endfield(ThemeMode.Dark);
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false }, 40);
        var tile = grid.Tiles[0];
        var scroll = grid.View.GetVisualDescendants().OfType<ScrollViewer>().First();
        var view = scroll.TranslatePoint(default, grid.Window)!.Value;
        var bottom = tile.TranslatePoint(new Point(tile.Bounds.Width, tile.Bounds.Height), grid.Window)!.Value;
        // The tile's lower edge 3 px above what is in view.
        scroll.Offset = new Vector(0, bottom.Y - view.Y + 3);
        Dispatcher.UIThread.RunJobs();
        using var frame = Snapshots.Capture(grid.Window, "ef-dark-tile-scrolled");

        Assert.Equal(0x4A4A4Au, Rgb(frame, bottom.X + 8, view.Y + 7));
    }

    // A long name is cut; the layout is kept until the font or the width changes.
    [AvaloniaFact]
    public async Task Endfields_name_is_kept_until_the_font_changes()
    {
        using var endfield = Endfield(ThemeMode.Dark);
        string?[] names = ["Burning of the Houses of Lords and Commons on the river.jpg", null];
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = id => Info(id, names[id - 1]) }, names.Length);
        grid.Vm.Selection.SelectAll();
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "ef-dark-tile-names").Dispose();
        var kept = Assert.IsType<TextLayout>(grid.Tiles[0].LayoutCache);
        Assert.True(Assert.Single(kept.TextLines).HasCollapsed);
        Assert.True(kept.TextLines[0].Width <= grid.Tiles[0].Bounds.Width - 42, $"{kept.TextLines[0].Width} wide");
        Assert.Null(grid.Tiles[1].LayoutCache);   // no name

        grid.Vm.Selection.Deselect(0);
        Dispatcher.UIThread.RunJobs();
        grid.Vm.Selection.Select(0);
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "ef-dark-tile-names").Dispose();
        Assert.Same(kept, grid.Tiles[0].LayoutCache);

        grid.Window.FontFamily = new FontFamily("serif");
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "ef-dark-tile-names").Dispose();
        Assert.NotSame(kept, Assert.IsType<TextLayout>(grid.Tiles[0].LayoutCache));
    }

    // Silver Palace's frame, curls and outline reach further out than Curio's.
    [AvaloniaFact]
    public async Task States_differ_in_grey()
    {
        using var silver = SilverPalace();
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false, Info = Named }, 8);
        AssertStatesDiffer(grid, 8, "sp-tile-states");
    }

    private static void AssertStatesDiffer(Grid grid, int round, string snapshot)
    {
        var tile = grid.Tiles[1];
        var container = tile.FindAncestorOfType<ListBoxItem>()!;
        // The tile and what is round it, where frames and outlines go.
        byte[] Look()
        {
            Dispatcher.UIThread.RunJobs();
            var frame = Snapshots.Capture(grid.Window, snapshot);
            var at = tile.TranslatePoint(default, grid.Window)!.Value;
            var (x0, y0) = ((int)at.X - round, (int)at.Y - round);
            var (w, h) = ((int)tile.Bounds.Width + (2 * round), (int)tile.Bounds.Height + (2 * round));
            var grey = new byte[w * h];
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++) grey[(y * w) + x] = Luma(frame, x0 + x, y0 + y);
            }

            return grey;
        }

        var looks = new Dictionary<string, byte[]> { ["plain"] = Look() };
        var middle = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), grid.Window)!.Value;
        grid.Window.MouseMove(middle);
        looks["hovered"] = Look();
        grid.Window.MouseMove(new Point(grid.Window.Width - 2, grid.Window.Height - 2));
        container.Focus(NavigationMethod.Tab);
        looks["focused"] = Look();
        grid.Vm.Selection.Select(1);
        looks["selected and focused"] = Look();
        grid.Window.FocusManager!.Focus(null);
        looks["selected"] = Look();

        foreach (var (a, first) in looks)
        {
            foreach (var (b, second) in looks)
            {
                if (a == b) continue;
                var differ = first.Zip(second).Count(p => Math.Abs(p.First - p.Second) > 24);
                Assert.True(differ > 300, $"{a} and {b} differ in {differ} pixels only");
            }
        }
    }

    private static byte Luma(WriteableBitmap frame, int x, int y)
    {
        var p = Snapshots.PixelAt(frame, x, y);
        return (byte)((0.2126 * (p & 255)) + (0.7152 * ((p >> 8) & 255)) + (0.0722 * ((p >> 16) & 255)));
    }

    /// <summary>Silver Palace while it is held; Curio again after.</summary>
    private static IDisposable SilverPalace()
    {
        App.Themes.Apply(SilverPalaceTheme.ThemeKey, ThemeMode.Dark);
        return new Restore();
    }

    private sealed class Restore : IDisposable
    {
        public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);
    }

    private static TileInfo Named(long id) => Info(id, $"file {id}.png");

    [AvaloniaFact]
    public async Task A_selected_tile_shows_its_name_and_frame()
    {
        using var silver = SilverPalace();
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false, Info = Named }, 4);
        var tile = grid.Tiles[0];
        var at = tile.TranslatePoint(default, grid.Window)!.Value;
        // Room above the first row for the curls, so that the grid's edge does not cut them.
        Assert.Equal(new Point(16, 16), tile.TranslatePoint(default, grid.View)!.Value);

        (int Frame, int Plate, int Ink, int Curls) Look()
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = Snapshots.Capture(grid.Window, "sp-tile-selected");
            var (x, y, bottom) = ((int)at.X, (int)at.Y, (int)(at.Y + tile.Bounds.Height));
            var plate = Enumerable.Range(x + 20, 120).SelectMany(px => Enumerable.Range(bottom - 24, 18).Select(py => Luma(frame, px, py)))
                .ToList();
            var curls = Enumerable.Range(x - 14, 14).SelectMany(px => Enumerable.Range(y - 15, 10).Select(py => Luma(frame, px, py)));
            return (Luma(frame, x - 2, y + 100), Luma(frame, x + 5, bottom - 15), plate.Count(l => l < 90), curls.Count(l => l > 170));
        }

        var plain = Look();
        Assert.True(plain is { Frame: < 90, Plate: < 90, Curls: 0 }, $"plain {plain}");
        grid.Vm.Selection.Select(0);
        var selected = Look();

        Assert.True(selected is { Frame: > 130, Plate: > 200, Ink: > 40, Curls: > 8 }, $"selected {selected}");
    }

    [AvaloniaFact]
    public async Task A_long_name_is_cut_with_an_ellipsis()
    {
        using var silver = SilverPalace();
        string?[] names = ["Burning of the Houses of Lords and Commons on the river.jpg", "Peaches.jpg", null];
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = id => Info(id, names[id - 1]) }, names.Length);
        grid.Vm.Selection.SelectAll();
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "sp-tile-names").Dispose();

        var (cut, whole) = (Assert.IsType<TextLayout>(grid.Tiles[0].LayoutCache), Assert.IsType<TextLayout>(grid.Tiles[1].LayoutCache));
        Assert.True(Assert.Single(cut.TextLines).HasCollapsed);
        Assert.True(cut.TextLines[0].Width <= grid.Tiles[0].Bounds.Width - 20, $"{cut.TextLines[0].Width} wide");
        Assert.False(Assert.Single(whole.TextLines).HasCollapsed);
        Assert.Null(grid.Tiles[2].LayoutCache);   // no name, no plate

        // Kept from paint to paint, until the width changes.
        grid.Vm.Selection.Deselect(1);
        Dispatcher.UIThread.RunJobs();
        grid.Vm.Selection.Select(1);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(whole, grid.Tiles[1].LayoutCache);
        grid.Window.Width = 700;
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "sp-tile-names").Dispose();
        Assert.NotSame(whole, grid.Tiles[1].LayoutCache);
    }

    // What a selected tile draws over its neighbours takes no click from them.
    [AvaloniaFact]
    public async Task A_tile_is_hit_only_inside_itself()
    {
        using var silver = SilverPalace();
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = Named }, 3);
        grid.Vm.Selection.Select(1);
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "sp-tile-hit").Dispose();
        var (left, selected) = (grid.Tiles[0], grid.Tiles[1]);
        Assert.Equal(1, selected.FindAncestorOfType<ListBoxItem>()!.ZIndex);
        Assert.Equal(0, left.FindAncestorOfType<ListBoxItem>()!.ZIndex);

        var overNeighbour = selected.TranslatePoint(new Point(-12, 5), grid.Window)!.Value;
        var hit = (grid.Window.InputHitTest(overNeighbour) as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

        Assert.Same(left.DataContext, hit?.DataContext);
    }

    [AvaloniaFact]
    public async Task The_curls_are_drawn_once_and_freed_with_the_theme()
    {
        using var silver = SilverPalace();
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = Named }, 4);
        var painter = Assert.IsType<SilverTilePainter>(grid.Tiles[0].Painter);
        grid.Vm.Selection.SelectAll();
        Dispatcher.UIThread.RunJobs();
        Snapshots.Capture(grid.Window, "sp-tile-curls").Dispose();
        Assert.Equal(1, painter.Cached);

        App.Themes.Apply("curio", ThemeMode.System);

        Assert.Equal(0, painter.Cached);
    }

    [AvaloniaTheory]
    [MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task A_file_without_a_picture_shows_its_icon(string key)
    {
        App.Themes.Apply(key, ThemeMode.System);
        using var restore = new Restore();
        await using var grid = await Grid.ShowAsync(new FakeTileSource { HasThumb = _ => false }, 1);
        var tile = grid.Tiles[0];

        Assert.NotNull(tile.Icon);
        var frame = Snapshots.Capture(grid.Window, key == "curio" ? "mda-tile-no-picture" : "sp-tile-no-picture");
        var centre = tile.TranslatePoint(new Point(tile.Bounds.Width / 2, tile.Bounds.Height / 2), grid.Window)!.Value;
        var colours = new HashSet<uint>();
        for (var x = -16; x <= 16; x++)
        {
            for (var y = -16; y <= 16; y++) colours.Add(Snapshots.PixelAt(frame, (int)centre.X + x, (int)centre.Y + y));
        }

        Assert.True(colours.Count > 1, "only the mat");
    }

    [AvaloniaFact]
    public async Task The_first_tile_stands_16_from_the_left_and_4_below_the_top()
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource(), 1);

        Assert.Equal(new Point(16, 4), grid.Tiles[0].TranslatePoint(default, grid.View)!.Value);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public async Task Gaps_are_equal_at_every_scale(double scale)
    {
        await using var grid = await Grid.ShowAsync(new FakeTileSource(), 60, scale: scale);
        foreach (var width in new[] { 640.0, 700, 863, 904, 1001 })
        {
            grid.Window.Width = width;
            Dispatcher.UIThread.RunJobs();
            var boxes = grid.View.GetVisualDescendants().OfType<TileView>().Where(t => t.IsEffectivelyVisible)
                .Select(t => new Rect(t.TranslatePoint(default, grid.Window)!.Value * scale, t.Bounds.Size * scale))
                .ToList();
            var rows = boxes.GroupBy(b => Math.Round(b.Y, 3)).OrderBy(g => g.Key).Select(g => g.OrderBy(b => b.X).ToList()).ToList();
            var gap = Math.Round(8 * scale);
            Assert.All(boxes, b =>
            {
                Assert.Equal(Math.Round(b.X), b.X, 0.001);
                Assert.Equal(Math.Round(b.Width), b.Width, 0.001);
                Assert.True(b.Width >= (156 * scale) - 1 && b.Height >= (204 * scale) - 1, $"{b} at {width}");
            });
            Assert.True(boxes.Max(b => b.Width) - boxes.Min(b => b.Width) <= 1.001, $"widths differ at {width}");
            foreach (var row in rows)
            {
                Assert.All(row.Zip(row.Skip(1)), p => Assert.Equal(gap, p.Second.X - p.First.Right, 0.001));
            }

            Assert.All(rows.Zip(rows.Skip(1)), p => Assert.Equal(gap, p.Second[0].Y - p.First[0].Bottom, 0.001));
        }
    }

    [AvaloniaFact]
    public async Task A_tile_is_named_after_its_file()
    {
        string?[] names = ["rousseau_tiger_buffalo.png", ".gitignore", "a\u202Egnp.exe", null, "two.tar.gz"];
        await using var grid = await Grid.ShowAsync(new FakeTileSource { Info = id => Info(id, names[id - 1]) }, names.Length);
        var containers = grid.Tiles.Select(t => t.FindAncestorOfType<ListBoxItem>()!).ToList();

        Assert.Equal(["rousseau_tiger_buffalo", ".gitignore", "agnp", "Image", "two.tar"], containers.Select(AutomationProperties.GetName));
        // What the file is stays said, after the name.
        Assert.Equal("Image", AutomationProperties.GetHelpText(containers[0]));
    }

    /// <summary>The grid of results over answered-from-memory tiles.</summary>
    private sealed record Grid(HostFixture Fixture, LibraryHost Host, GridViewModel Vm, ResultsGrid View, Window Window)
        : IAsyncDisposable
    {
        public List<TileView> Tiles => [.. View.GetVisualDescendants().OfType<TileView>()
            .Where(t => t.IsEffectivelyVisible).OrderBy(t => ((FileTile)t.DataContext!).Id)];

        public static async Task<Grid> ShowAsync(FakeTileSource source, int files, double scale = 1, ThemeVariant? theme = null)
        {
            var f = new HostFixture();
            var host = await f.OpenAsync(create: true);
            var vm = new GridViewModel(host, SearchTestSupport.Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine(), source);
            var view = new ResultsGrid { DataContext = vm };
            var window = new Window { Width = 904, Height = 600, Content = view, RequestedThemeVariant = theme };
            window.Show();
            window.SetRenderScaling(scale);
            vm.Items.Append([.. Enumerable.Range(1, files).Select(i => (long)i)]);
            var grid = new Grid(f, host, vm, view, window);
            await SearchTestSupport.UntilAsync(() =>
            {
                Dispatcher.UIThread.RunJobs();
                return grid.Tiles.Count > 0 && grid.Tiles.All(t => ((FileTile)t.DataContext!).Info is not null);
            }, "the tiles");
            return grid;
        }

        public async ValueTask DisposeAsync()
        {
            Window.Close();
            await Vm.CloseAsync();
            await Host.DisposeAsync();
            Fixture.Dispose();
        }
    }
}
