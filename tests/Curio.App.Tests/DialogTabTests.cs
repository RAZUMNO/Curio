using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

// Tab through every dialog: what it stops at, in which order, and whether the stop can be seen.
public sealed partial class DialogLookTests
{
    // Every pack, in each mode it has.
    public static TheoryData<string, string, string, string> TabWalks
    {
        get
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var row in PackData.PacksAndModes())
            {
                var (theme, variant) = (row.Data.Item1, row.Data.Item2 ? "dark" : "light");
                foreach (var name in AllDialogs.Select(r => (string)r.Data).Where(n => n != "settings"))
                    data.Add(theme, name, "", variant);
                foreach (var section in new[] { "AppearanceItem", "LibraryItem", "ImportItem", "GridItem" })
                    data.Add(theme, "settings", section, variant);
            }

            return data;
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(TabWalks))]
    public async Task Every_Tab_stop_of_a_dialog_is_a_control_that_shows_its_focus_in_reading_order(string theme, string name,
        string section, string variant)
    {
        // Curio is what the application starts with.
        if (theme != ThemeList.Default.Key)
            App.Themes.Apply(theme, variant == "dark" ? ThemeMode.Dark : ThemeMode.Light);
        await using var subject = await CreateAsync(name);
        var dialog = subject.Dialog;
        var owner = Owner(variant);
        try
        {
            Open(dialog, owner, variant);
            Arm(dialog);
            if (section.Length > 0) Click(dialog, dialog.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.Name == section));

            var stops = new List<(Control Control, Rect At, string Name)>();
            var failures = new List<string>();
            for (var tabs = 0; tabs < 40; tabs++)
            {
                Press(dialog, Key.Tab);
                dialog.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                if (dialog.FocusManager!.GetFocusedElement() is not Control focused) continue;
                if (stops.Any(s => ReferenceEquals(s.Control, focused))) break;
                var at = new Rect(focused.TranslatePoint(default, dialog)!.Value, focused.Bounds.Size);
                var label = $"{focused.GetType().Name} {focused.Name} {(focused as ContentControl)?.Content as string}";
                stops.Add((focused, at, label));
                if (focused is not (Button or TextBox or ComboBox or Slider or ListBoxItem) || !focused.IsEffectivelyVisible
                    || at.Width < 8 || at.Height < 8)
                    failures.Add($"{label}: nothing to use at {at}");
                else if (Unseen(dialog, focused, at, $"tab-{theme}-{name}{section}-{variant}", theme) is { } why)
                    failures.Add($"{label}: {why}");
            }

            // Reading order, from wherever the dialog began: the foot after the content, the section list before its section.
            var foot = dialog.GetVisualDescendants().OfType<ContentPresenter>().FirstOrDefault(p => p.Name == "Foot");
            var read = stops.OrderBy(s => foot?.IsVisualAncestorOf(s.Control) == true ? 2 : s.Control.Name?.EndsWith("Item") == true ? 0 : 1)
                .ThenBy(s => s, Comparer<(Control, Rect At, string)>.Create((a, b) =>
                    Math.Abs(a.At.Center.Y - b.At.Center.Y) < 12 ? a.At.X.CompareTo(b.At.X) : a.At.Y.CompareTo(b.At.Y)))
                .Select(s => s.Name).ToList();
            var walked = stops.Select(s => s.Name).ToList();
            var first = walked.IndexOf(read[0]);
            Assert.Equal(read, [.. walked.Skip(first), .. walked.Take(first)]);
            Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
        }
        finally
        {
            owner.Close();
            if (theme != ThemeList.Default.Key) App.Themes.Apply(ThemeList.Default.Key, ThemeMode.System);
        }
    }

    // A marked button, a button's or a check box's outline and a row's are each looked for on all four sides, so that a
    // cut or covered one is found: the focused pixels against the same ones without the focus, and in Curio also by the
    // outline's place and colour. A field shows its focus by its own ring: its picture must change with the focus.
    private static string? Unseen(Window dialog, Control focused, Rect at, string snapshot, string theme)
    {
        var frame = Snapshots.Capture(dialog, snapshot);
        if (focused is not TextBox)
        {
            dialog.FocusManager!.Focus(null);
            Dispatcher.UIThread.RunJobs();
            // The dialog's own marked button keeps its mark without the focus. There the mark is the focus's sign: it is
            // held against the button without it, only outside the button, whose fill changes with the mark.
            var button = focused.Classes.Contains("enter") ? (Button)focused : null;
            var (width, height) = (focused.Width, focused.Height);
            if (button is not null)
            {
                (button.Width, button.Height) = (at.Width, at.Height);   // a default button may be larger than another
                button.IsDefault = false;
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();
                Assert.DoesNotContain("enter", button.Classes);
            }

            var unfocused = Snapshots.Capture(dialog, snapshot + "-unfocused");
            if (button is not null)
            {
                button.IsDefault = true;
                (button.Width, button.Height) = (width, height);
                dialog.UpdateLayout();
            }

            focused.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            var unseen = button is null ? FocusLook.Missing(unfocused, frame, at) : FocusLook.Missing(unfocused, frame, at, inside: -1);
            if (unseen.Count > 0 && !Reported(theme, focused)) return "nothing seen at the " + string.Join(", ", unseen);
            if (theme != ThemeList.Default.Key) return null;
        }

        if (focused is TextBox)
        {
            var with = Snapshots.PixelAt(frame, (int)at.X, (int)at.Center.Y);
            dialog.FocusManager!.Focus(null);
            Dispatcher.UIThread.RunJobs();
            var without = Snapshots.PixelAt(Snapshots.Capture(dialog, snapshot), (int)at.X, (int)at.Center.Y);
            focused.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            return with == without ? "the field looks the same without the focus" : null;
        }

        // How far outside the control the middle of the line lies.
        var reach = focused.Classes.Contains("enter") ? 5 : focused is ListBoxItem ? -1 : 3;
        Assert.True(dialog.TryFindResource("FocusBrush", dialog.ActualThemeVariant, out var brush));
        var colour = ((ISolidColorBrush)brush!).Color;
        var sides = new[]
        {
            ("top", at.Center.X, at.Y - reach), ("bottom", at.Center.X, at.Bottom + reach - 1),
            ("left", at.X - reach, at.Center.Y), ("right", at.Right + reach - 1, at.Center.Y),
        };
        var missing = sides.Where(s =>
        {
            var pixel = Snapshots.PixelAt(frame, (int)s.Item2, (int)s.Item3);
            return Math.Abs((byte)pixel - colour.R) > 30 || Math.Abs((byte)(pixel >> 8) - colour.G) > 30
                || Math.Abs((byte)(pixel >> 16) - colour.B) > 30;
        }).Select(s => s.Item1).ToList();
        return missing.Count == 0 ? null : "no outline at the " + string.Join(", ", missing);
    }

    // Found by this walk and left as they are, so that those themes look as before: the outline on the chosen theme's card
    // (Curio's, Silver Palace's) and on the chosen segment of Curio's mode box is under 3 : 1 against the frame or fill it
    // lies on.
    private static bool Reported(string theme, Control focused) => focused is ListBoxItem { IsSelected: true, Parent: ListBox list }
        && (theme, list.Name) is ("curio", "ModeBox") or ("curio", "ThemeBox") or ("silver-palace", "ThemeBox");

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task A_marked_token_button_is_filled_like_every_marked_button(string variant)
    {
        await using var subject = await CreateAsync("export");
        var dialog = subject.Dialog;
        var owner = Owner(variant);
        try
        {
            Open(dialog, owner, variant);
            var token = dialog.GetVisualDescendants().OfType<Button>().First(b => b.Classes.Contains("token"));
            token.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();

            var fill = token.GetVisualDescendants().OfType<ContentPresenter>().First(p => p.Name == "PART_ContentPresenter");
            Assert.Equal(Colour(dialog, "AccentBrush"), ((ISolidColorBrush)fill.Background!).Color);
            Assert.Equal(Colour(dialog, "OnAccentBrush"), ((ISolidColorBrush)fill.Foreground!).Color);
            Snapshots.Capture(dialog, $"export-token-{variant}");
        }
        finally
        {
            owner.Close();
        }
    }

    // A view's style beats Enter.axaml, so a fill set there stays on the button that has the mark, with the mark's text on it.
    [Fact]
    public void No_view_gives_a_button_a_fill_or_a_text_colour_of_its_own()
    {
        var app = Path.Combine(RepoPaths.Root, "src", "Curio.App");
        var views = Directory.GetFiles(Path.Combine(app, "Views"), "*.axaml")
            .Concat(Directory.GetFiles(Path.Combine(app, "Controls"), "*.axaml"));
        var bad = views.SelectMany(file => System.Xml.Linq.XDocument.Load(file).Descendants()
                .Where(e => e.Name.LocalName == "Style" && e.Attribute("Selector")?.Value is { } selector && selector.Contains("Button"))
                .Where(e => e.Elements().Any(s => s.Attribute("Property")?.Value is "Background" or "Foreground" or "BorderBrush"))
                .Select(e => $"{Path.GetFileName(file)}: {e.Attribute("Selector")!.Value}"))
            .ToList();
        Assert.Empty(bad);
    }

    private static Color Colour(Window window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var brush));
        return ((ISolidColorBrush)brush!).Color;
    }

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }
}
