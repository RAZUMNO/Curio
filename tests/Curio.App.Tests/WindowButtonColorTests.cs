using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Themes;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Close turns Windows' red under the pointer, the other window buttons stay quiet.</summary>
public sealed class WindowButtonColorTests
{
    private static readonly Color Red = Color.Parse("#FFC42B1C"), PressedRed = Color.Parse("#E6C42B1C");

    private static Button Named(Window window, string name) => window.GetVisualDescendants().OfType<WindowButtons>()
        .Single(b => b.IsEffectivelyVisible).FindControl<Button>(name)!;

    private static (Color Fill, Color Glyph) Colours(Button button)
    {
        var presenter = button.GetVisualDescendants().OfType<ContentPresenter>().Single(p => p.Name == "PART_ContentPresenter");
        var icon = button.GetVisualDescendants().OfType<ThemeIcon>().Single();
        return (((ISolidColorBrush)presenter.Background!).Color, ((ISolidColorBrush)icon.Foreground!).Color);
    }

    private static Point Middle(Control control, Window window) =>
        control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)!.Value;

    // Hover, press and leave on close, then hover on the button at its left.
    private static void Check(Window window, string other, string snapshot)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        var close = Named(window, "CloseButton");
        var quiet = Colours(close);
        Assert.NotEqual(Red, quiet.Fill);

        window.MouseMove(Middle(close, window));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((Red, Colors.White), Colours(close));
        Snapshots.Capture(window, snapshot);

        window.MouseDown(Middle(close, window), MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal((PressedRed, Colors.White), Colours(close));

        var light = Named(window, other);
        window.MouseMove(Middle(light, window), RawInputModifiers.LeftMouseButton);
        window.MouseUp(Middle(light, window), MouseButton.Left);   // released elsewhere: nothing closes
        window.MouseMove(Middle(light, window));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(quiet, Colours(close));
        Assert.NotEqual(Red, Colours(light).Fill);
        Assert.Equal(quiet.Glyph, Colours(light).Glyph);
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void Close_is_red_in_the_library_header(ThemeMode mode, string name) => InTheme(mode, () =>
    {
        var window = new MainWindow { DataContext = UiTestHarness.DemoShell(10), Width = 900, Height = 560 };
        try
        {
            window.Show();
            Check(window, "MaximizeButton", $"mda-close-header-{name}");
        }
        finally
        {
            window.Close();
        }
    });

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void Close_is_red_in_a_dialog_and_in_the_plain_strip(ThemeMode mode, string name) => InTheme(mode, () =>
    {
        var strip = new Window { Width = 400, Height = 200, Content = new HeaderStrip() };
        var owner = new Window { Width = 800, Height = 600 };
        var dialog = new ConfirmDialog("Clear unused tags?", "3 tags are on no file.", "Clear");
        try
        {
            strip.Show();
            Check(strip, "MaximizeButton", $"mda-close-strip-{name}");
            owner.Show();
            _ = dialog.ShowDialog(owner);
            Dispatcher.UIThread.RunJobs();
            dialog.UpdateLayout();
            // A dialog has only Close: the pointer goes off it to the title.
            var close = Named(dialog, "CloseButton");
            dialog.MouseMove(Middle(close, dialog));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal((Red, Colors.White), Colours(close));
            Snapshots.Capture(dialog, $"mda-close-dialog-{name}");
        }
        finally
        {
            dialog.Close();
            owner.Close();
            strip.Close();
        }
    });

    private static void InTheme(ThemeMode mode, Action test)
    {
        App.Themes.Apply("curio", mode);
        try
        {
            test();
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
