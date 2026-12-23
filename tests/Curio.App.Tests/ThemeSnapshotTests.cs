using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Themes;
using Xunit;

namespace Curio.App.Tests;

public class ThemeSnapshotTests
{
    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void The_gallery(ThemeMode mode, string name)
    {
        App.Themes.Apply("curio", mode);
        var window = ThemeGallery.Create();
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            // One control shows the keyboard's outline.
            window.GetVisualDescendants().OfType<Button>().First().Focus(Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();

            var frame = Snapshots.Capture(window, $"mda-gallery-{name}");

            Assert.True(Snapshots.DistinctColors(frame) >= 16);
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void The_enter_outline_in_a_dialog(ThemeMode mode, string name)
    {
        App.Themes.Apply("curio", mode);
        var dialog = new Views.ConfirmDialog("Clear unused tags?",
            "3 tags are on no file: lonely, test, untitled. This cannot be undone.", "Clear", cancelByDefault: true);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(dialog, $"mda-enter-default-{name}");

            dialog.FindControl<Button>("ConfirmButton")!.Focus(Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(dialog, $"mda-enter-moved-{name}");

            Assert.Contains("enter", dialog.FindControl<Button>("ConfirmButton")!.Classes);
        }
        finally
        {
            dialog.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "dark")]
    [InlineData(ThemeMode.Light, "light")]
    public void The_popups(ThemeMode mode, string name)
    {
        App.Themes.Apply("curio", mode);
        var combo = new ComboBox { ItemsSource = new[] { "Newest first", "Size", "Resolution" }, SelectedIndex = 0, Width = 160 };
        var target = new Button { Content = "Menu", Margin = new Avalonia.Thickness(200, 0, 0, 0) };
        var tipped = new Button { Content = "Tip", Margin = new Avalonia.Thickness(380, 0, 0, 0) };
        ToolTip.SetTip(tipped, "Light theme is on. Switch to dark");
        var menu = new MenuFlyout
        {
            Items =
            {
                new MenuItem { Header = "Close library" },
                new MenuItem { Header = "Open another" },
                new Separator(),
                new MenuItem { Header = "Settings" },
            },
        };
        var window = new Window { Content = new Panel { Children = { combo, target, tipped } }, Width = 640, Height = 300 };
        window[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] =
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("SurfaceBaseBrush");
        try
        {
            combo.VerticalAlignment = target.VerticalAlignment = tipped.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top;
            combo.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
            window.Show();
            Dispatcher.UIThread.RunJobs();
            combo.IsDropDownOpen = true;
            menu.ShowAt(target);
            ToolTip.SetIsOpen(tipped, true);
            Dispatcher.UIThread.RunJobs();

            Snapshots.Capture(window, $"mda-popups-{name}");

            Assert.Equal(3, window.GetVisualDescendants().OfType<ComboBoxItem>().Count());
        }
        finally
        {
            menu.Hide();
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
