using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Views;
using static Curio.App.Tests.TagFixture;

namespace Curio.App.Tests;

/// <summary>From the tag box to the file's chips by the keyboard, and the outline that shows where the keys are.</summary>
public class ChipKeyboardTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Tab_from_the_tag_box_goes_to_the_first_chip_and_every_part_of_it_shows_an_outline(string variant)
    {
        await using var f = await OpenAsync(variant);
        // A rule's tag (no remove) and, with two files, a tag only one of them has (add).
        await f.Host.Tags.AddAsync([f.Files[0], f.Files[1]], [Tag("moon")], null, Ct);
        await f.Host.Tags.AddAsync([f.Files[0]], [Tag("sea")], null, Ct);
        long sea = f.Query("SELECT id FROM tags WHERE name = 'sea'");
        await f.Host.Tags.AddParentAsync(sea, Tag("water"), Ct);
        TagChipsTests.Pump(f);
        await TagChipsTests.SelectAsync(f, 0, 1);
        var box = f.Named<TextBox>("TagText");
        Click(f, box);
        Assert.Same(box, Focused(f));
        Assert.True(f.Page.Tags!.Box.IsOpen);

        var chips = f.Window.GetVisualDescendants().OfType<TagChip>().Where(c => c.IsEffectivelyVisible).ToList();
        var parts = chips.SelectMany(c => c.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible)).ToList();
        Assert.Contains(parts, p => p.Name == "PART_Add");
        Assert.Contains(parts, p => p.Name == "PART_Remove");
        Assert.Contains(chips, c => c.IsImplied);
        foreach (var part in parts)
        {
            Tab(f);
            Assert.Same(part, Focused(f));
            Assert.False(f.Page.Tags.Box.IsOpen);
            AssertOutline(f, part, Snapshots.Capture(f.Window, $"chip-focus-{variant}"));
        }

        for (var i = parts.Count - 2; i >= 0; i--)
        {
            Tab(f, RawInputModifiers.Shift);
            Assert.Same(parts[i], Focused(f));
        }

        Tab(f, RawInputModifiers.Shift);
        Assert.Same(box, Focused(f));
    }

    [AvaloniaFact]
    public async Task Tab_after_a_suggestion_is_picked_and_added_goes_to_the_first_chip()
    {
        await using var f = await OpenAsync("dark");
        await f.Host.Tags.AddAsync([f.Files[1]], [Tag("moon")], null, Ct);
        await f.Host.Tags.AddAsync([f.Files[0]], [Tag("sea")], null, Ct);
        TagChipsTests.Pump(f);
        await TagChipsTests.SelectAsync(f, 0);
        var box = f.Named<TextBox>("TagText");
        Click(f, box);
        f.Window.KeyTextInput("mo");
        await f.UntilAsync(() => f.Page.Tags!.Box.IsOpen && f.Page.Tags.Box.Suggestions.Count > 0, "suggestions");
        Tab(f);   // picks
        Assert.Same(box, Focused(f));
        f.Press(Key.Enter, PhysicalKey.Enter);
        await f.UntilAsync(() => f.Page.Tags!.Idle.IsCompleted && box.Text is null or ""
            && f.Window.GetVisualDescendants().OfType<TagChip>().Count(c => c.IsEffectivelyVisible) == 2, "added");
        TagChipsTests.Pump(f);

        Tab(f);

        var first = f.Window.GetVisualDescendants().OfType<TagChip>().First(c => c.IsEffectivelyVisible);
        Assert.Same(first, (Focused(f) as Visual)?.FindAncestorOfType<TagChip>());
    }

    [AvaloniaFact]
    public async Task The_right_side_has_no_stop_that_is_not_a_control()
    {
        await using var f = await OpenAsync("dark");
        await f.Host.Tags.AddAsync([f.Files[0]], [Tag("moon"), Tag("kyosai", "artist")], null, Ct);
        TagChipsTests.Pump(f);
        await TagChipsTests.SelectAsync(f, 0);
        await f.UntilAsync(() => f.Page.Inspector!.HasFile, "the facts");
        var box = f.Named<TextBox>("TagText");
        Click(f, box);
        var right = f.Named<InspectorPanel>("InfoPane");
        var stops = new List<string>();
        while (true)
        {
            Tab(f);
            var at = (Control)Focused(f)!;
            if (!right.IsVisualAncestorOf(at)) break;
            stops.Add(at.FindAncestorOfType<TagChip>() is { } chip ? $"{chip.Text} {at.Name}"
                : at is ToggleButton { Name: "ExpanderHeader" } ? "More" : $"{(at as ContentControl)?.Content}");
            AssertOutline(f, at, Snapshots.Capture(f.Window, "chip-order"));
        }

        Assert.Equal(["moon PART_Name", "moon PART_Remove", "kyosai PART_Name", "kyosai PART_Remove", "More",
            "General", "Sensitive", "Questionable", "Explicit"], stops);
    }

    [AvaloniaFact]
    public async Task The_outline_of_a_control_scrolled_out_of_sight_is_not_drawn_over_what_is_there()
    {
        var buttons = new StackPanel();
        for (var i = 0; i < 20; i++) buttons.Children.Add(new Button { Content = $"Button {i}" });
        var scroll = new ScrollViewer { Content = buttons, Height = 100 };
        var window = new Window { Content = new StackPanel { Children = { new Border { Height = 100 }, scroll } }, Width = 300, Height = 300 };
        try
        {
            window.Show();
            TagChipsTests.Pump2(window);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            TagChipsTests.Pump2(window);
            var outline = window.GetVisualDescendants().OfType<FocusOutline>().Single();
            Assert.True(outline.IsVisible);

            scroll.Offset = new Vector(0, 200);
            TagChipsTests.Pump2(window);
            Assert.False(outline.IsVisible);

            scroll.Offset = default;
            TagChipsTests.Pump2(window);
            Assert.True(outline.IsVisible);
        }
        finally
        {
            window.Close();
        }
        await Task.CompletedTask;
    }

    [AvaloniaFact]
    public void The_outline_of_a_control_cut_by_the_viewport_is_cut_with_it()
    {
        var button = new Button { Content = "Half", Width = 100, Height = 40, Margin = new Thickness(10) };
        InScroller(button, offset: 30, (window, frame) =>
        {
            var at = button.TranslatePoint(default, window)!.Value;   // 20 px of it are above the viewport's top, at 100
            Assert.Equal(80, at.Y);
            Assert.False(IsFocus(window, frame, at.X + 50, at.Y - 3), "the top of the outline is over what is above");
            Assert.False(IsFocus(window, frame, at.X - 3, 90), "the left side is over what is above");
            Assert.False(IsFocus(window, frame, at.X + 102, 90), "the right side is over what is above");
            Assert.True(IsFocus(window, frame, at.X - 3, 110), "no left side");
            Assert.True(IsFocus(window, frame, at.X + 102, 110), "no right side");
            Assert.True(IsFocus(window, frame, at.X + 50, at.Y + 42), "no bottom");
        });
    }

    [AvaloniaFact]
    public void A_tall_control_keeps_the_outline_of_its_visible_part_when_its_middle_is_out_of_sight()
    {
        var button = new Button { Content = "Tall", Width = 100, Height = 300, Margin = new Thickness(10) };
        InScroller(button, offset: 240, (window, frame) =>
        {
            var at = button.TranslatePoint(default, window)!.Value;
            Assert.True(IsFocus(window, frame, at.X - 3, 130), "no left side");
            Assert.True(IsFocus(window, frame, at.X + 102, 130), "no right side");
            Assert.True(IsFocus(window, frame, at.X + 50, at.Y + 302), "no bottom");
            Assert.False(IsFocus(window, frame, at.X - 3, 95), "the outline is over what is above");
        });
    }

    // The control, focused by Tab, in a 100 px high viewport that starts 100 px down the window, then scrolled.
    private static void InScroller(Control control, double offset, Action<Window, WriteableBitmap> assert)
    {
        var content = new StackPanel { Children = { control, new Border { Height = 400 } } };
        var scroll = new ScrollViewer { Content = content, Height = 100 };
        var window = new Window { Content = new StackPanel { Children = { new Border { Height = 100 }, scroll } }, Width = 300, Height = 300 };
        try
        {
            window.Show();
            TagChipsTests.Pump2(window);
            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            TagChipsTests.Pump2(window);
            scroll.Offset = new Vector(0, offset);
            TagChipsTests.Pump2(window);
            assert(window, Snapshots.Capture(window, "outline-cut"));
        }
        finally
        {
            window.Close();
        }
    }

    private static bool IsFocus(Window window, WriteableBitmap frame, double x, double y)
    {
        Assert.True(window.TryFindResource("FocusBrush", window.ActualThemeVariant, out var brush));
        var colour = ((ISolidColorBrush)brush!).Color;
        var pixel = Snapshots.PixelAt(frame, (int)x, (int)y);
        return Math.Abs((byte)pixel - colour.R) < 30 && Math.Abs((byte)(pixel >> 8) - colour.G) < 30
            && Math.Abs((byte)(pixel >> 16) - colour.B) < 30;
    }

    private static void AssertChipOutline(Window window, TagChip chip, WriteableBitmap frame)
    {
        var at = chip.TranslatePoint(default, window)!.Value;
        var (w, h) = (chip.Bounds.Width, chip.Bounds.Height);
        Assert.True(IsFocus(window, frame, at.X + (w / 2), at.Y - 3), $"{chip.Text}: no top");
        Assert.True(IsFocus(window, frame, at.X + (w / 2), at.Y + h + 2), $"{chip.Text}: no bottom");
        Assert.True(IsFocus(window, frame, at.X + w + 2, at.Y + (h / 2)), $"{chip.Text}: no right side");
        Assert.True(IsFocus(window, frame, at.X - 4, at.Y + (h / 2)), $"{chip.Text}: no point");
        // A box would have its corner here: the chip's point leaves it empty.
        Assert.False(IsFocus(window, frame, at.X - 2, at.Y - 3), $"{chip.Text}: the outline is a box");
        var name = chip.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PART_Name");
        var inner = name.TranslatePoint(default, window)!.Value;
        Assert.False(IsFocus(window, frame, inner.X + 1, inner.Y + (h / 2)), $"{chip.Text}: a box is left beside the dot");
    }

    private static async Task<FolderFixture> OpenAsync(string variant)
    {
        var f = await FolderFixture.OpenAsync(3, variant, width: 1440, height: 900);
        f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
        TagChipsTests.Pump(f);
        return f;
    }

    private static object? Focused(FolderFixture f) => f.Window.FocusManager!.GetFocusedElement();

    private static void Tab(FolderFixture f, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        f.Press(Key.Tab, PhysicalKey.Tab, modifiers);
        TagChipsTests.Pump(f);
    }

    private static void Click(FolderFixture f, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), f.Window)!.Value;
        f.Window.MouseDown(at, MouseButton.Left);
        f.Window.MouseUp(at, MouseButton.Left);
        TagChipsTests.Pump(f);
    }

    /// <summary>The focus colour is on the screen on all four sides: 3 px out from the control, or for a chip's add and
    /// remove, which keep their outline inside, 1 px in. A chip's name has the whole chip outlined, in the chip's shape.</summary>
    private static void AssertOutline(FolderFixture f, Control control, WriteableBitmap frame)
    {
        Assert.True(f.Window.TryFindResource("FocusBrush", f.Window.ActualThemeVariant, out var brush));
        var colour = ((ISolidColorBrush)brush!).Color;
        var chip = control.FindAncestorOfType<TagChip>();
        if (chip is not null && control.Name == "PART_Name")
        {
            AssertChipOutline(f.Window, chip, frame);
            return;
        }

        var at = control.TranslatePoint(default, f.Window)!.Value;
        var (w, h) = (control.Bounds.Width, control.Bounds.Height);
        var out3 = chip is null ? 3 : -1;
        foreach (var (side, x, y) in new[]
        {
            ("top", at.X + (w / 2), at.Y - out3), ("bottom", at.X + (w / 2), at.Y + h + out3 - 1),
            ("left", at.X - out3, at.Y + (h / 2)), ("right", at.X + w + out3 - 1, at.Y + (h / 2)),
        })
        {
            var pixel = Snapshots.PixelAt(frame, (int)x, (int)y);
            var seen = ((byte)pixel, (byte)(pixel >> 8), (byte)(pixel >> 16));
            Assert.True(Math.Abs(seen.Item1 - colour.R) < 30 && Math.Abs(seen.Item2 - colour.G) < 30 && Math.Abs(seen.Item3 - colour.B) < 30,
                $"{control.Name} {(control as ContentControl)?.Content}: {side} is {seen}, not {colour}");
        }
    }
}
