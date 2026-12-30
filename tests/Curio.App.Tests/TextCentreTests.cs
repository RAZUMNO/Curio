using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Themes.Endfield;
using Curio.App.Views;
using Curio.Data.Library;
using Curio.Data.Tests;
using Curio.Online.Downloads;
using Curio.Online.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Where the capitals are drawn in buttons and fields, read from the pixels.</summary>
public class TextCentreTests
{
    private const string Capitals = "HEIT";

    // Endfield with the game's own font in front. No test holds its files: these run only where this variable names a
    // folder with copies of them.
    private const string WithGameFont = "endfield, game font";
    private const string GameFontVariable = "CURIO_GAME_FONT";

    private static TheoryData<string, double> At(params double[] scales)
    {
        var data = new TheoryData<string, double>();
        foreach (var key in ThemeList.All.Select(entry => entry.Key).Append(WithGameFont))
        {
            foreach (var scale in scales) data.Add(key, scale);
        }

        return data;
    }

    public static TheoryData<string, double> Scales() => At(1, 1.25, 1.5, 2);

    // Silver Palace's font stands in the middle at 100 %. Layout and text round to whole device pixels, and at 125 and 150 % both
    // round its capitals up, in a field by up to 1.2 px: its bounds are wider there. In device pixels.
    private static double? Own(string key, double scale) => key == "endfield" && scale == 1.25
        // Google Sans in the 40 px field reads +0.81 at 125 %.
        ? 0.85
        : key != "silver-palace" ? null : scale switch
    {
        1 => OperatingSystem.IsWindows() ? 0.85 : 0.6,
        // "Add files" reads -1.58 on Linux and -1.68 on Windows. Set lower, it would leave the search field's baseline at 150 %.
        2 => OperatingSystem.IsWindows() ? 1.75 : 1.6,
        1.25 => 1.5,
        _ => 1.85,
    };

    // The text size of the pack that shows.
    private static double BodySize => (double)Application.Current!.FindResource("FontSizeBody")!;

    // Every test here reads a pack's own font and shapes.
    private static void InPack(string key)
    {
        if (key != WithGameFont)
        {
            App.Themes.Apply(key, ThemeMode.System);
            return;
        }

        var copies = Environment.GetEnvironmentVariable(GameFontVariable);
        // With the licence: without it the font does not count as downloaded.
        var names = EndfieldTheme.GameFont.Files.Append(EndfieldTheme.GameFont.Licence)
            .Select(f => Path.GetFileName(f.Address.AbsolutePath)).ToList();
        Assert.SkipUnless(names.All(name => File.Exists(Path.Combine(copies ?? "", name))),
            $"{GameFontVariable} names no folder with the game's font.");
        var folder = Directory.CreateTempSubdirectory("curio-game-font-").FullName;
        var own = Directory.CreateDirectory(Path.Combine(folder, EndfieldTheme.GameFont.Key)).FullName;
        foreach (var name in names) File.Copy(Path.Combine(copies!, name), Path.Combine(own, name));
        // Never fetches: the files are there.
        App.Themes.Fonts = new ThemeFonts(folder, new PinnedDownload(ReleaseFeed.NewHandler(), new Version(0, 0, 0)));
        App.Themes.Apply(EndfieldTheme.ThemeKey, ThemeMode.System);
        Assert.StartsWith("HarmonyOS Sans", ((FontFamily)Application.Current!.FindResource("ContentControlThemeFontFamily")!).Name);
    }

    private static void Restore()
    {
        App.Themes.Apply(ThemeList.Default.Key, ThemeMode.System);
        App.Themes.Fonts = null;
    }

    private static void Report(string what, double scale, IEnumerable<Ink> measured) =>
        TestContext.Current.TestOutputHelper?.WriteLine(
            string.Create(CultureInfo.InvariantCulture, $"MEASURE {what} {scale}: {string.Join("; ", measured)}"));

    [AvaloniaTheory, MemberData(nameof(Scales))]
    public void Capitals_stand_in_the_middle_of_buttons_and_fields(string key, double scale)
    {
        var allowed = Own(key, scale) ?? (scale == 1 ? 0.6 : 0.8);
        Button Make(string name, params string[] classes)
        {
            var button = new Button { Name = name, Content = Capitals };
            button.Classes.AddRange(classes);
            return button;
        }

        InPack(key);   // before the buttons: one of them takes the pack's body size
        var tall = Make("main40", "main");
        tall.Height = 40;
        var open = Make("quiet36", "quiet");
        (open.Height, open.FontSize) = (36, BodySize);
        var search = new TextBox { Name = "field40", Text = Capitals, Height = 40, Width = 80 };
        var row = new Control[]
        {
            Make("plain"), Make("main", "main"), Make("danger", "danger"), Make("quiet"), open,
            new TextBox { Name = "field", Text = Capitals, Width = 80 },
            new TextBox { Name = "empty", PlaceholderText = Capitals, Width = 80 },
            new ComboBox { Name = "combo", ItemsSource = new[] { Capitals }, SelectedIndex = 0, Width = 100 },
            tall, search,
        };

        // Windows rasterizes the same font a little differently: at 125 % its tall button reads 0.83 (Linux 0.72).
        if (OperatingSystem.IsWindows() && scale == 1.25) allowed = Own(key, scale) ?? 0.85;

        try
        {
            var measured = Measure(row, scale);
            Report(key + " buttons and fields", scale, measured);
            var wrong = measured.Where(m => Math.Abs(m.Offset) > allowed).ToList();

            Assert.True(wrong.Count == 0, string.Join("; ", wrong));
        }
        finally
        {
            Restore();
        }
    }

    // A dialog's button is outlined while it lacks Enter's mark: the text must not move when the mark comes or goes.
    [AvaloniaTheory, MemberData(nameof(Scales))]
    public void A_row_of_buttons_has_one_baseline_marked_or_not(string key, double scale)
    {
        InPack(key);
        try
        {
            // Made in the pack: the quiet button takes its body size.
            var plain = new Button { Name = "plain", Content = Capitals };
            var main = new Button { Name = "main", Content = Capitals, Classes = { "main" }, IsDefault = true };
            var quiet = new Button { Name = "quiet36", Content = Capitals, Classes = { "quiet" }, Height = 36, FontSize = BodySize };
            var other = new Button { Name = "other", Content = Capitals, Classes = { "main" } };
            Control[] row = [plain, main, quiet, other];

            var marked = Measure(row, scale, window => EnterMark.Attach(window));
            var unmarked = Measure([new Button { Name = "main", Content = Capitals, Classes = { "main" } }], scale);

            Report(key + " row", scale, marked);
            Assert.Single(marked.Select(m => m.Baseline).Distinct());
            Assert.Equal(marked[0].Baseline, unmarked[0].Baseline);
        }
        finally
        {
            Restore();
        }
    }

    // The header's row as the app draws it: the search field, "Add files" and, on the start page, the two buttons.
    [AvaloniaTheory, MemberData(nameof(Scales))]
    public async Task Add_files_and_the_search_field_share_a_baseline(string key, double scale)
    {
        using var library = new HostFixture();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(library.Tmp.Path, "settings.json")), library.Platform());
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, library.Platform(), p, ct, library.Options());
        await shell.OpenLibraryAsync(new HostOpenRequest(library.Root, true));
        var window = new MainWindow { DataContext = shell, Width = 1440, Height = 900 };
        try
        {
            InPack(key);
            window.Show();
            window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            var add = window.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "AddFilesButton");
            var search = window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == "SearchText");
            search.Text = Capitals;
            // A pack may draw height lines behind "Add files"; here they would be read as the words' ink.
            foreach (var lines in window.GetVisualDescendants().OfType<Curio.App.Themes.Endfield.ContourLines>())
                lines.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var frame = window.CaptureRenderedFrame()!;

            var button = Read(frame, window, add, scale);
            var field = Read(frame, window, search, scale);

            Report(key + " header", scale, [button, field]);

            // One device px apart at 200 %, where that is half a px: a field and a button round their baseline apart.
            Assert.InRange(button.Baseline - field.Baseline, 0, scale == 2 ? 1 : 0);
            // At 200 % the px of padding that centres the capitals at 100 % is two, and lifts them up to a px over.
            var allowed = Own(key, scale) ?? (scale == 1 ? 0.6 : scale == 2 ? 1.2 : 0.8);
            Assert.InRange(button.Offset, -allowed, allowed);
            Assert.InRange(field.Offset, -allowed, allowed);
        }
        finally
        {
            // The library first: closing the window starts its own close, which nothing here could wait for.
            await shell.CloseLibraryAsync();
            window.Close();
            Restore();
        }
    }

    // Settings and the export dialog: a field and the button beside it, as high as the field.
    [AvaloniaTheory, MemberData(nameof(Scales))]
    public void A_field_and_the_button_beside_it_share_a_baseline(string key, double scale)
    {
        InPack(key);
        try
        {
            var padding = (Thickness)Application.Current!.FindResource("BesideButtonPadding")!;
            var row = Measure(
            [
                new TextBox { Name = "field", Text = Capitals, Width = 80 },
                new Button { Name = "beside", Content = Capitals, MinHeight = 34, Padding = padding },
            ], scale);

            Report(key + " beside", scale, row);
            Assert.Equal(row[0].Baseline, row[1].Baseline);
        }
        finally
        {
            Restore();
        }
    }

    private sealed record Ink(string Name, double Offset, double Baseline)
    {
        public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Name} {Offset:+0.00;-0.00}");
    }

    private static List<Ink> Measure(Control[] controls, double scale, Action<Window>? prepare = null)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(12) };
        foreach (var control in controls)
        {
            control.VerticalAlignment = VerticalAlignment.Top;
            panel.Children.Add(control);
        }

        var window = new Window { Content = panel, Width = 1200, Height = 80 };
        prepare?.Invoke(window);
        try
        {
            window.Show();
            window.SetRenderScaling(scale);
            Dispatcher.UIThread.RunJobs();
            // A pack may draw height lines on a main button; here they would be read as the words' ink.
            foreach (var lines in window.GetVisualDescendants().OfType<Curio.App.Themes.Endfield.ContourLines>())
                lines.IsVisible = false;
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            using var frame = window.CaptureRenderedFrame()!;
            return [.. controls.Select(c => Read(frame, window, c, scale))];
        }
        finally
        {
            window.Close();
        }
    }

    private static Ink Read(Avalonia.Media.Imaging.WriteableBitmap frame, Window window, Control control, double scale)
    {
        // A field's icon is left of its text.
        var text = control.GetVisualDescendants().OfType<Control>().First(c =>
            c.IsEffectivelyVisible && (c is TextBlock { Text.Length: > 0 } || c is TextPresenter { Text.Length: > 0 }));
        var box = control.TranslatePoint(default, window)!.Value;
        var from = text.TranslatePoint(default, window)!.Value.X;
        var left = (int)Math.Floor(from * scale);
        var right = (int)Math.Ceiling((from + Math.Min(text.Bounds.Width, 40)) * scale);
        // Inside the lines and outlines of the control.
        var top = (int)Math.Round(box.Y * scale) + (int)Math.Ceiling(3 * scale);
        var bottom = (int)Math.Round((box.Y + control.Bounds.Height) * scale) - (int)Math.Ceiling(3 * scale);

        using var pixels = frame.Lock();
        int At(int x, int y) => Marshal.ReadInt32(pixels.Address, y * pixels.RowBytes + x * 4);
        static int Difference(int a, int b) =>
            Enumerable.Range(0, 3).Sum(i => Math.Abs(((a >> (8 * i)) & 0xFF) - ((b >> (8 * i)) & 0xFF)));
        // The fill may run from light to dark downwards: each row is read against its own ground, beside the text.
        var beside = left - (int)Math.Ceiling(2 * scale);
        var rows = Enumerable.Range(top, bottom - top)
            .Select(y => (Y: y, Ink: Enumerable.Range(left, right - left).Max(x => Difference(At(x, y), At(beside, y)))))
            .ToList();
        var full = rows.Max(r => r.Ink);
        var inked = rows.Where(r => r.Ink > full / 10).ToList();
        var first = inked[0].Y + 1 - (double)inked[0].Ink / full;
        var last = inked[^1].Y + (double)inked[^1].Ink / full;
        var middle = (box.Y + control.Bounds.Height / 2) * scale;
        return new Ink(control.Name!, (first + last) / 2 - middle, Math.Round(last));
    }
}
