using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Endfield's header: what shows at which size, where the drawing has it, and what it must never cover.</summary>
public sealed class EndfieldHeaderTests : IDisposable
{
    private static readonly uint Pink = 0xFFF03CC8;

    public EndfieldHeaderTests() => App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Dark);

    public void Dispose() => App.Themes.Apply("curio", ThemeMode.System);

    private static Rect Box(Window window, Visual control) =>
        new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);

    private static EndfieldHeader Header(Window window) => window.GetVisualDescendants().OfType<EndfieldHeader>().Single();

    private static T Part<T>(Window window, string name) where T : Control =>
        Header(window).GetVisualDescendants().OfType<T>().Single(c => c.Name == name);

    private static List<StateButton> Places(Window window) => Header(window).GetVisualDescendants().OfType<StateButton>()
        .Where(b => b.Classes.Contains("place")).ToList();

    private static List<Border> Caps(Window window) => Header(window).GetVisualDescendants().OfType<Border>()
        .Where(b => b.Classes.Contains("cap") && b.IsEffectivelyVisible).ToList();

    private static async Task<FolderFixture> OpenAsync(int width, int height = 900, int files = 6)
    {
        var f = await FolderFixture.OpenAsync(files, width: width, height: height);
        f.Window.RequestedThemeVariant = ThemeVariant.Default;   // the mode is the theme service's
        await f.UntilAsync(() => f.Page.Places.Single(p => p.Key == "inbox").Count == files);
        TagChipsTests.Pump(f);
        return f;
    }

    private static uint Pixel(WriteableBitmap frame, int x, int y)
    {
        using var buffer = frame.Lock();
        var value = (uint)Marshal.ReadInt32(buffer.Address, (y * buffer.RowBytes) + (x * 4));
        // Both the headless formats keep alpha on top; one swaps red and blue.
        return buffer.Format == Avalonia.Platform.PixelFormat.Rgba8888
            ? (value & 0xFF00FF00) | ((value & 0xFF) << 16) | ((value >> 16) & 0xFF)
            : value;
    }

    [AvaloniaTheory]
    [InlineData(1440, true, false, true, true)]
    [InlineData(1200, true, false, true, true)]
    [InlineData(1199, true, false, true, false)]
    [InlineData(1040, true, false, true, false)]
    [InlineData(1039, true, false, false, false)]
    [InlineData(1440, false, true, false, false)]
    public void Layout_by_width_and_height(double width, bool art, bool low, bool names, bool words) =>
        Assert.Equal(new EndfieldHeaderLayout(low, names, words), EndfieldHeaderLayout.For(width, art));

    [AvaloniaTheory]
    [InlineData(900, 900)]
    [InlineData(1040, 900)]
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
        var wanted = EndfieldHeaderLayout.For(width, height >= 700);
        var header = Header(window);
        Snapshots.Capture(window, $"ef-dark-header-{width}" + (height < 700 ? "-low" : ""));

        Assert.Equal(wanted.Low ? 92 : 116, header.Bounds.Height, 0.5);
        Assert.False(((IPageHeader)header).ShowsCount);
        var names = header.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("placename")).ToList();
        Assert.All(names, n => Assert.Equal(wanted.Names, n.IsEffectivelyVisible));
        Assert.All(header.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Classes.Contains("label")),
            t => Assert.Equal(wanted.Words, t.IsEffectivelyVisible));
        NothingCovered(window);
    }

    // The parts stand clear of each other and inside the window.
    private static void NothingCovered(Window window)
    {
        var header = Box(window, Header(window));
        var search = Box(window, Part<Panel>(window, "SearchSlot"));
        Assert.True(search.Width >= 239.5, $"search is {search.Width} wide");
        var parts = new List<(string Name, Rect Box)>
        {
            ("logo", Box(window, Part<Button>(window, "LibraryMenuButton"))),
            ("search", search),
            ("add", Box(window, Part<Panel>(window, "AddSlot"))),
            ("tools", Box(window, Part<Panel>(window, "Tray"))),
            ("captions", Box(window, Part<WindowButtons>(window, "Captions"))),
        };
        parts.AddRange(Places(window).Select((p, i) => ($"place {i}", Box(window, p))));
        foreach (var (name, box) in parts)
        {
            Assert.True(box.Left >= 0 && box.Right <= header.Right + 0.5 && box.Top >= 0 && box.Bottom <= header.Bottom + 0.5,
                $"{name} {box} leaves the header {header}");
        }

        for (var i = 0; i < parts.Count; i++)
        {
            for (var j = i + 1; j < parts.Count; j++)
            {
                var both = parts[i].Box.Intersect(parts[j].Box);
                Assert.False(both is { Width: > 0.5, Height: > 0.5 }, $"{parts[i].Name} {parts[i].Box} on {parts[j].Name} {parts[j].Box}");
            }
        }

        // No word of a tool is cut.
        foreach (var text in Header(window).GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible && t.Opacity > 0))
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"{text.Text} is cut");
    }

    // docs/design/boards/endfield-dark.html at 1440 x 900, as a browser lays it out.
    [AvaloniaFact]
    public async Task The_spaces_are_the_drawings()
    {
        await using var f = await OpenAsync(1440);
        var window = f.Window;

        void Near(Rect wanted, Rect got, string what) => Assert.True(
            Math.Abs(wanted.X - got.X) <= 1 && Math.Abs(wanted.Y - got.Y) <= 1 && Math.Abs(wanted.Right - got.Right) <= 1
            && Math.Abs(wanted.Bottom - got.Bottom) <= 1, $"{what}: drawn {wanted}, is {got}");

        var header = Header(window);
        Near(new Rect(0, 0, 1440, 116), Box(window, header), "header");
        Assert.Equal(262, Part<Control>(window, "Plate").Bounds.Width);   // 240 and the strip behind its slant
        var caps = Caps(window).Select(c => Box(window, c)).ToList();
        Assert.Equal(325, caps[0].Center.X, 1.0);
        Assert.Equal(9, caps[0].Y, 1.0);
        Assert.Equal(21, caps[0].Height, 0.5);
        for (var i = 1; i < 4; i++) Assert.Equal(100, caps[i].Center.X - caps[i - 1].Center.X, 1.0);
        var icon = Places(window)[0].GetVisualDescendants().OfType<ThemeIcon>().Single();
        Assert.Equal(46, icon.Size);   // drawn 42; the game's glyphs are twice their key cap
        Assert.Equal(57, Box(window, icon).Center.Y, 1.0);
        Near(new Rect(708.8, 12, 416.2, 38), Box(window, f.Named<TextBox>("SearchText")), "search");
        Near(new Rect(1134.9, 10, 165.1, 42), Box(window, Part<Panel>(window, "AddSlot")), "add files");
        // The theme button keeps room for its other name too, so the tools' pill begins a few px further left.
        var tools = Box(window, Part<Panel>(window, "Tray"));
        Near(new Rect(896.9, 67, 530.1, 36), tools.WithX(896.9).WithWidth(tools.Right - 896.9), "tools");
        Assert.InRange(tools.X, 893, 898);
        Near(new Rect(20, 22, 151, 67), Box(window, Part<Button>(window, "LibraryMenuButton")), "logo");
        Near(new Rect(1308, 0, 132, 38), Box(window, Part<WindowButtons>(window, "Captions")), "window buttons");
    }

    [AvaloniaTheory]
    [InlineData(900, 900)]
    [InlineData(1040, 900)]
    [InlineData(1440, 900)]
    [InlineData(900, 560)]
    public async Task Big_numbers_fit(int width, int height)
    {
        await using var f = await OpenAsync(width, height);
        foreach (var place in f.Page.Places) place.Count = place.Key == "tags" ? 1_000_000 : 500_000;
        TagChipsTests.Pump(f);
        Snapshots.Capture(f.Window, $"ef-dark-header-big-{width}" + (height < 700 ? "-low" : ""));

        var caps = Caps(f.Window);
        Assert.Equal(4, caps.Count);
        var boxes = caps.Select(c => Box(f.Window, c)).ToList();
        foreach (var cap in caps)
        {
            var text = cap.GetVisualDescendants().OfType<TextBlock>().Single();
            Assert.True(text.TextLayout.Width <= text.Bounds.Width + 0.5, $"{text.Text} is cut");
        }

        Assert.Equal(500_000.ToString("N0", CultureInfo.CurrentCulture), caps[0].GetVisualDescendants().OfType<TextBlock>().Single().Text);
        for (var i = 1; i < boxes.Count; i++) Assert.True(boxes[i - 1].Right < boxes[i].Left, $"{boxes[i - 1]} touches {boxes[i]}");
        NothingCovered(f.Window);
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public async Task The_header_fills_any_width(double scale)
    {
        await using var f = await OpenAsync(3840);
        f.Window.Background = Brushes.Magenta;
        f.Window.SetRenderScaling(scale);
        TagChipsTests.Pump(f);

        var field = Part<Control>(f.Window, "Field");
        Assert.InRange(field.Bounds.Width, f.Window.ClientSize.Width - 0.5, f.Window.ClientSize.Width + 1);
        using var frame = Snapshots.Capture(f.Window, $"ef-dark-header-wide-{scale * 100:0}");
        // The field's own dots, out to the right edge: the row at 64 is between the upper buttons and the tools.
        var last = 240 + (28 * Math.Floor((f.Window.ClientSize.Width - 2 - 240) / 28));
        for (var back = 0; back < 4; back++)
        {
            var dot = last - (28 * back);
            var (x, y) = ((int)(dot * scale) + 1, (int)(64 * scale) + 1);
            Assert.True(Pixel(frame, x, y) != Pixel(frame, x - 8, y), $"no dot at {dot},64");
        }

        var bottom = (int)(116 * scale) - 1;
        for (var y = 0; y < bottom; y += 3)
        {
            for (var x = (int)(frame.PixelSize.Width * 0.7); x < frame.PixelSize.Width; x++)
                Assert.False(Pixel(frame, x, y) == 0xFFFF00FF, $"the window shows through at {x},{y}");
        }
    }

    // Long numbers crowd the places; when they shrink again, the header goes back to what it was.
    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    public async Task A_crowded_header_recovers_when_the_numbers_shrink(double scale)
    {
        await using var f = await OpenAsync(920);   // at 900 the places are crowded already at 125 %
        f.Window.SetRenderScaling(scale);

        List<Rect> With(int count)
        {
            // Tags takes the long number; the others half of it, as long as the narrowest header has room for.
            foreach (var place in f.Page.Places) place.Count = place.Key == "tags" || count < 100 ? count : count / 2;
            TagChipsTests.Pump(f);
            return [.. Places(f.Window).Select(p => Box(f.Window, p))];
        }

        var before = With(5);
        Assert.DoesNotContain("tight", Header(f.Window).Classes);
        With(1_000_000);
        Assert.Contains("tight", Header(f.Window).Classes);
        NothingCovered(f.Window);

        var after = With(5);

        Assert.DoesNotContain("tight", Header(f.Window).Classes);
        Assert.Equal(before, after);
    }

    // The crosses of the field are a whole number of device pixels, on device pixels, at every scale.
    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    public async Task The_crosses_of_the_field_are_sharp(double scale)
    {
        await using var f = await OpenAsync(1440);
        f.Window.SetRenderScaling(scale);
        TagChipsTests.Pump(f);
        using var frame = Snapshots.Capture(f.Window, $"ef-dark-header-cross-{scale * 100:0}");

        // The upright arm of the cross drawn at 1240,58, in the black disc.
        var (middle, y) = ((int)(1240 * scale), (int)(55 * scale));
        var around = Enumerable.Range(middle - 4, 9).Select(x => Pixel(frame, x, y)).ToList();
        var lit = around.Where(p => p != 0xFF000000).ToList();
        Assert.True(lit.Count == (int)Math.Round(scale) && lit.Distinct().Count() == 1,
            string.Join(" ", around.Select(p => $"{p & 0xFFFFFF:X6}")));
    }

    // The height lines start where their origin says: nothing left of it or above it, and no second picture.
    [AvaloniaFact]
    public void The_height_lines_are_one_picture_at_their_origin()
    {
        var lines = new ContourLines { Ink = Brushes.White, Origin = new Vector(30, 10), Zoom = 0.1 };
        var window = new Window { Width = 300, Height = 100, Background = Brushes.Black, Content = lines };
        try
        {
            window.Show();
            Avalonia.Threading.Dispatcher.UIThread.RunJobs();
            using var frame = Snapshots.Capture(window, "ef-contour-origin");

            var drawn = (from y in Enumerable.Range(0, 100) from x in Enumerable.Range(0, 300)
                where Pixel(frame, x, y) != 0xFF000000 select new Point(x, y)).ToList();
            Assert.NotEmpty(drawn);
            // The picture is 2200 x 420.
            Assert.All(drawn, p => Assert.True(p is { X: >= 30 and < 250, Y: >= 10 and < 52 }, $"drawn at {p}"));
        }
        finally
        {
            window.Close();
        }
    }

    // The drawing's lines (.play::before): on the left, gone at 62 % of the pill. Words must stay readable on them.
    [AvaloniaFact]
    public async Task Add_files_has_its_height_lines_at_the_left()
    {
        await using var f = await OpenAsync(1440);
        var pill = Box(f.Window, Part<Panel>(f.Window, "AddSlot"));
        var words = Part<Panel>(f.Window, "AddSlot").GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible);
        var text = Box(f.Window, words);

        // Darker than the pill's yellow by a line, where neither the ring nor a word nor the menu's disc stands.
        int Lined(WriteableBitmap frame, double left, double right) => (from y in Enumerable.Range((int)pill.Y + 2, (int)pill.Height - 4)
            from x in Enumerable.Range((int)left, (int)(right - left))
            let red = (Pixel(frame, x, y) >> 16) & 0xFF
            where red is > 0x90 and < 0xF4
            select x).Count();

        using (var frame = Snapshots.Capture(f.Window, "ef-header-add-lines"))
        {
            Assert.True(Lined(frame, pill.X + 36, text.X - 1) + Lined(frame, pill.X + 36, pill.X + (pill.Width * 0.45)) > 20,
                "no lines on the left");
            Assert.Equal(0, Lined(frame, Math.Max(text.Right + 2, pill.X + (pill.Width * 0.64)), pill.Right - 42));
        }

        // Behind the words: every pixel there, with the words taken away, keeps 4.5 : 1 against their ink.
        var ink = ((ISolidColorBrush)words.Foreground!).Color;
        words.Opacity = 0;
        TagChipsTests.Pump(f);
        using var bare = Snapshots.Capture(f.Window, "ef-header-add-lines-bare");
        for (var y = (int)text.Top; y < (int)text.Bottom; y++)
        {
            for (var x = (int)text.Left; x < (int)text.Right; x++)
            {
                var pixel = Pixel(bare, x, y);
                var behind = Color.FromRgb((byte)(pixel >> 16), (byte)(pixel >> 8), (byte)pixel);
                var ratio = (Luminance(behind) + 0.05) / (Luminance(ink) + 0.05);
                Assert.True(ratio >= 4.5, $"{ratio:0.0} : 1 at {x},{y}");
            }
        }

        static double Luminance(Color c)
        {
            static double Linear(byte v) => v <= 10 ? v / 3294.6 : Math.Pow((v / 255.0 + 0.055) / 1.055, 2.4);
            return (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        }
    }

    // Device pixels round each measured width; the header must still settle, in every arrangement.
    [AvaloniaTheory]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(1.75)]
    public async Task The_layout_comes_to_rest_at_any_scale(double scale)
    {
        await using var f = await OpenAsync(1440);
        f.Window.SetRenderScaling(scale);
        foreach (var width in new[] { 1440, 1155, 1040, 960, 900 })
        {
            WholeLook.Resize(f.Window, width, 900);
            TagChipsTests.Pump(f);
            NothingCovered(f.Window);
        }
    }

    // The drawing shades the whole yellow pill (.play:hover), whichever half the pointer is on.
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Add_files_is_shaded_whole_under_the_pointer(bool overMenu)
    {
        await using var f = await OpenAsync(1440);
        var pill = Box(f.Window, Part<Panel>(f.Window, "AddSlot"));
        // Above the words on the left, above the dark disc on the right.
        var points = new[] { new Point(pill.X + 70, pill.Y + 3), new Point(pill.Right - 21, pill.Y + 3) };

        uint[] Blues()
        {
            TagChipsTests.Pump(f);
            using var frame = Snapshots.Capture(f.Window, "ef-header-add-hover");
            return [.. points.Select(p => Pixel(frame, (int)p.X, (int)p.Y) & 0xFF)];
        }

        var before = Blues();
        f.Window.MouseMove(new Point(overMenu ? pill.Right - 21 : pill.X + 70, pill.Center.Y));
        var after = Blues();

        Assert.All(after.Zip(before), p => Assert.True(p.First > p.Second + 20, $"blue {p.Second} -> {p.First}"));
    }

    [AvaloniaFact]
    public async Task The_field_follows_the_mode()
    {
        await using var f = await OpenAsync(1440);
        var pill = Box(f.Window, Part<Panel>(f.Window, "AddSlot"));
        var words = Part<Panel>(f.Window, "AddSlot").GetVisualDescendants().OfType<TextBlock>().Single(t => t.IsEffectivelyVisible);
        var textLeft = Box(f.Window, words).X;

        WriteableBitmap Frame()
        {
            TagChipsTests.Pump(f);
            return Snapshots.Capture(f.Window, "ef-header-mode");
        }

        // In the black disc, between search and tools; a dot of the field's third row; the middle of the broken ring.
        (uint Disc, uint Dot, uint Ring) Field(WriteableBitmap frame) =>
            (Pixel(frame, 1190, 62), Pixel(frame, 1193, 65), Pixel(frame, 769, 55));

        static uint Grey(uint pixel) => (pixel >> 8) & 0xFF;

        // A height line of the yellow pill, left of its words.
        Point line;
        uint lined;
        (uint Disc, uint Dot, uint Ring) dark;
        using (var frame = Frame())
        {
            dark = Field(frame);
            (line, lined) = (from y in Enumerable.Range((int)pill.Y + 2, (int)pill.Height - 4)
                from x in Enumerable.Range((int)pill.X + 36, (int)(textLeft - pill.X) - 37)
                let pixel = Pixel(frame, x, y)
                where ((pixel >> 16) & 0xFF) is > 0x90 and < 0xF4
                orderby (pixel >> 16) & 0xFF
                select (new Point(x, y), pixel)).First();
        }

        App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.Light);
        using var after = Frame();
        var light = Field(after);

        Assert.Equal(0xFF000000, dark.Disc);
        Assert.Equal(0xFFFFFFFF, light.Disc);
        // Light marks on black, then dark ones on white.
        Assert.True(Grey(dark.Dot) > 16 && Grey(light.Dot) < 240, $"dot {dark.Dot:X8} -> {light.Dot:X8}");
        Assert.True(Grey(dark.Ring) > 16 && Grey(light.Ring) < 240, $"ring {dark.Ring:X8} -> {light.Ring:X8}");
        // The pill and its lines have one look for both modes.
        Assert.Equal(lined, Pixel(after, (int)line.X, (int)line.Y));
    }

    public static TheoryData<bool, int> Modes() => new() { { true, 1440 }, { true, 900 }, { false, 1440 }, { false, 900 } };

    [AvaloniaTheory, MemberData(nameof(Modes))]
    public async Task The_colour_line_is_there_once(bool dark, int width)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        await using var f = await OpenAsync(width);
        var mode = dark ? "dark" : "light";

        void OnlyUnderThePlate(string page)
        {
            TagChipsTests.Pump(f);
            using var frame = Snapshots.Capture(f.Window, $"ef-{mode}-header-{width}-{page}");
            var seen = 0;
            for (var y = 0; y < frame.PixelSize.Height; y++)
            {
                for (var x = 0; x < frame.PixelSize.Width; x++)
                {
                    if (Pixel(frame, x, y) != Pink) continue;
                    seen++;
                    Assert.True(x < 80 && y is >= 110 and < 115, $"pink at {x},{y} on {page}");
                }
            }

            Assert.True(seen >= 80 * 4, $"{seen} pink pixels on {page}");
        }

        OnlyUnderThePlate("library");
        f.Page.Places.Single(p => p.Key == "tags").OpenCommand.Execute(null);
        OnlyUnderThePlate("tags");
        f.Page.Places.Single(p => p.Key == "trash").OpenCommand.Execute(null);
        OnlyUnderThePlate("trash");
    }

    [AvaloniaTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_start_page_has_no_colour_line(bool dark)
    {
        App.Themes.Apply(EndfieldTheme.ThemeKey, dark ? ThemeMode.Dark : ThemeMode.Light);
        var window = new Window
        {
            Width = 1440,
            Height = 900,
            Content = new StartPage { DataContext = new StartPageViewModel(new FakeDialogService(), _ => Task.CompletedTask) },
        };
        try
        {
            window.Show();
            await WholeLook.SettleAsync(window);
            using var frame = Snapshots.Capture(window, $"ef-{(dark ? "dark" : "light")}-start-nocolour");
            for (var y = 0; y < frame.PixelSize.Height; y++)
            {
                for (var x = 0; x < frame.PixelSize.Width; x++) Assert.NotEqual(Pink, Pixel(frame, x, y));
            }
        }
        finally
        {
            window.Close();
        }
    }
}
