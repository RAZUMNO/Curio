using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Themes;
using Xunit;

namespace Curio.App.Tests;

public class ThemeSnapshotTests
{
    // Curio's pictures keep their names; Silver Palace has one version.
    public static TheoryData<string, ThemeMode, string, string> Looks() => new()
    {
        { "curio", ThemeMode.Dark, "mda-", "-dark" },
        { "curio", ThemeMode.Light, "mda-", "-light" },
        { "silver-palace", ThemeMode.Dark, "sp-", "" },
        { "endfield", ThemeMode.Dark, "ef-dark-", "" },
        { "endfield", ThemeMode.Light, "ef-light-", "" },
    };

    [AvaloniaTheory, MemberData(nameof(Looks))]
    public void The_gallery(string key, ThemeMode mode, string prefix, string suffix)
    {
        App.Themes.Apply(key, mode);
        var window = ThemeGallery.Create();
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            // One control shows the keyboard's outline.
            window.GetVisualDescendants().OfType<Button>().First().Focus(Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();

            var frame = Snapshots.Capture(window, $"{prefix}gallery{suffix}");

            Assert.True(Snapshots.DistinctColors(frame) >= 16);
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory, MemberData(nameof(Looks))]
    public void The_enter_outline_in_a_dialog(string key, ThemeMode mode, string prefix, string suffix)
    {
        App.Themes.Apply(key, mode);
        var dialog = new Views.ConfirmDialog("Clear unused tags?",
            "3 tags are on no file: lonely, test, untitled. This cannot be undone.", "Clear", cancelByDefault: true);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(dialog, $"{prefix}enter-default{suffix}");

            dialog.FindControl<Button>("ConfirmButton")!.Focus(Avalonia.Input.NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Snapshots.Capture(dialog, $"{prefix}enter-moved{suffix}");

            Assert.Contains("enter", dialog.FindControl<Button>("ConfirmButton")!.Classes);
        }
        finally
        {
            dialog.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory, MemberData(nameof(Looks))]
    public void The_popups(string key, ThemeMode mode, string prefix, string suffix)
    {
        App.Themes.Apply(key, mode);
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
        window[!Avalonia.Controls.Primitives.TemplatedControl.FontSizeProperty] =
            new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("FontSizeBody");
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

            Snapshots.Capture(window, $"{prefix}popups{suffix}");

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
