using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

/// <summary>The drop-down choices by the keyboard: closed and open.</summary>
public class ComboKeysTests
{
    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public async Task Up_and_Down_change_Play_in_grid_closed_and_move_a_visible_highlight_in_the_open_list(string variant)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var window = new SettingsWindow
        {
            DataContext = vm, RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        window.Show();
        try
        {
            Pump(window);
            Click(window, window.GetVisualDescendants().OfType<ListBoxItem>().Single(i => i.Name == "GridItem"));
            var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "PlayBox");
            for (var i = 0; i < 30 && !box.IsFocused; i++) Press(window, Key.Tab, PhysicalKey.Tab);
            Assert.True(box.IsFocused);

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.False(box.IsDropDownOpen);
            Assert.Same(vm.PlayOptions[1], vm.SelectedPlayOption);

            // Opened by the keyboard and by the mouse.
            Press(window, Key.Space, PhysicalKey.Space);
            MovesAndPicks(window, box, vm, from: 1, variant);
            Click(window, box);
            MovesAndPicks(window, box, vm, from: 2, variant);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Up_and_Down_change_the_kind_of_review_items_shown()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        var window = new Window { Width = 320, Height = 640, Content = new ImportReviewPanel { DataContext = vm } };
        window.Show();
        try
        {
            Pump(window);
            var box = window.GetVisualDescendants().OfType<ComboBox>().Single(c => c.Name == "KindFilter");
            box.Focus(NavigationMethod.Tab);
            Assert.True(box.IsFocused);

            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, box.SelectedIndex);
            Press(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, box.SelectedIndex);

            Press(window, Key.Space, PhysicalKey.Space);
            Assert.True(box.IsDropDownOpen);
            Press(window, Key.Down, PhysicalKey.ArrowDown);
            Press(window, Key.Enter, PhysicalKey.Enter);
            Assert.False(box.IsDropDownOpen);
            Assert.Equal(1, box.SelectedIndex);
        }
        finally
        {
            window.Close();
        }
    }

    // The open list: Down moves the highlight off the chosen line, which shows, and Enter picks that one.
    private static void MovesAndPicks(Window window, ComboBox box, SettingsViewModel vm, int from, string variant)
    {
        Assert.True(box.IsDropDownOpen);
        Press(window, Key.Down, PhysicalKey.ArrowDown);
        var line = Assert.IsType<ComboBoxItem>(window.FocusManager!.GetFocusedElement());
        Assert.Same(vm.PlayOptions[from + 1], line.DataContext);
        var host = TopLevel.GetTopLevel(line)!;
        var frame = Snapshots.Capture(host, $"combo-open-{variant}");
        var at = line.TranslatePoint(default, host)!.Value;
        Assert.True(host.TryFindResource("FocusBrush", host.ActualThemeVariant, out var brush));
        var colour = ((ISolidColorBrush)brush!).Color;
        foreach (var (x, y) in new[] { (at.X + (line.Bounds.Width / 2), at.Y + 1), (at.X + 1, at.Y + (line.Bounds.Height / 2)) })
        {
            var pixel = Snapshots.PixelAt(frame, (int)x, (int)y);
            Assert.InRange((byte)pixel, colour.R - 30, colour.R + 30);
            Assert.InRange((byte)(pixel >> 16), colour.B - 30, colour.B + 30);
        }

        Press(window, Key.Enter, PhysicalKey.Enter);
        Assert.False(box.IsDropDownOpen);
        Assert.Same(vm.PlayOptions[from + 1], vm.SelectedPlayOption);
    }

    private static void Pump(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Pump(window);
    }

    private static void Click(Window window, Control control)
    {
        var at = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        window.MouseUp(at, MouseButton.Left);
        Pump(window);
    }
}
