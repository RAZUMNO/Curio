using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The Start and the Opening page as they stand in the window; read the PNGs in artifacts/snapshots.</summary>
public class StartSnapshotTests
{
    private static IEnumerable<T> Visible<T>(Visual root) where T : Visual =>
        root.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible);

    private static Button Named(Visual root, string name) => Visible<Button>(root).Single(b => b.Name == name);

    private static double Top(Visual of, Visual root) => of.TranslatePoint(default, root)!.Value.Y;

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-start-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-start-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, "sp-start", "silver-palace")]
    [InlineData(ThemeMode.Dark, 900, 560, "sp-start-900", "silver-palace")]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-start-900-dark")]
    [InlineData(ThemeMode.Dark, 1440, 900, "ef-dark-start", "endfield")]
    [InlineData(ThemeMode.Light, 1440, 900, "ef-light-start", "endfield")]
    [InlineData(ThemeMode.Dark, 900, 560, "ef-dark-start-900", "endfield")]
    [InlineData(ThemeMode.Light, 900, 560, "ef-light-start-900", "endfield")]
    public void Start(ThemeMode mode, int width, int height, string name, string key = "curio") => WithStart(mode, width, height, (window, _) =>
    {
        var logo = Visible<ContentControl>(window).Single(c => c.Name == "StartLogo");
        Assert.Equal(LogoSide(key, height), logo.Bounds.Width);
        Assert.Equal(LogoSide(key, height), logo.Bounds.Height);
        // "Curio" once: the header of this page holds only the window buttons.
        Assert.Single(Visible<TextBlock>(window), t => t.Text == Strings.AppTitle);
        Assert.Single(Visible<WindowButtons>(window));
        Assert.Contains("enter", Named(window, "CreateButton").Classes);
        Assert.Contains("quiet", Named(window, "OpenButton").Classes);
        Assert.DoesNotContain(Visible<Button>(window), b => b.Name == "RestoreButton");
        // One column, on one left edge.
        var column = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "StartColumn");
        Assert.Equal(420, column.Bounds.Width, 0.5);
        foreach (var part in new Control[] { logo, Named(window, "CreateButton") })
            Assert.Equal(column.TranslatePoint(default, window)!.Value.X, part.TranslatePoint(default, window)!.Value.X, 0.5);
        if (key == "silver-palace")
        {
            Assert.Equal(height >= 700, Visible<Backdrop>(window).Single().Art);
            var found = LookChecks.Contrast(window, name);
            Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
            SkyReachesTheTop(window);
        }

        if (key == "endfield")
        {
            TheRoundScreenStandsBehind(window);
            var found = LookChecks.Contrast(window, name);
            Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
        }

        Snapshots.Capture(window, name);
    }, key);

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-start-damaged-dark")]
    [InlineData(ThemeMode.Light, 900, 560, "mda-start-damaged-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "sp-start-damaged", "silver-palace")]
    [InlineData(ThemeMode.Dark, 900, 560, "ef-dark-start-damaged", "endfield")]
    [InlineData(ThemeMode.Light, 900, 560, "ef-light-start-damaged", "endfield")]
    public void Start_with_a_damaged_library(ThemeMode mode, int width, int height, string name, string key = "curio") => WithStart(mode, width, height, (window, shell) =>
    {
        var start = (StartPageViewModel)shell.CurrentPage!;
        start.ShowFailure(OpenFailure.Unreadable, "database disk image is malformed");
        start.OfferRestore(() => Task.CompletedTask, older: true);
        shell.ToastHost.Show(new ToastMessage("Restored the backup of 21 December.", []));
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        var error = Visible<TextBlock>(window).Single(t => t.Text == start.ErrorText);
        Assert.True(Top(error, window) < Top(Named(window, "CreateButton"), window));
        var restore = Named(window, "RestoreButton");
        Assert.True(restore.TranslatePoint(new Point(restore.Bounds.Width, restore.Bounds.Height), window)!.Value is { X: <= 900, Y: <= 560 });
        // All of the page is in the window: nothing of the column is pushed out.
        var column = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "StartColumn");
        Assert.True(Top(column, window) >= 0 && Top(column, window) + column.Bounds.Height <= height,
            $"the column from {Top(column, window)}, {column.Bounds.Height} high");
        Assert.Equal(LogoSide(key, height), Visible<ContentControl>(window).Single(c => c.Name == "StartLogo").Bounds.Width);
        Snapshots.Capture(window, name);
    }, key);

    // A low window has the small logo, where the theme has two sizes.
    private static double LogoSide(string key, int height) => key != "silver-palace" ? 64 : height < 700 ? 96 : 168;

    // Endfield: the round screen of the main menu, behind the column in the middle of what the header strip leaves.
    private static void TheRoundScreenStandsBehind(MainWindow window)
    {
        var field = Assert.Single(Visible<Curio.App.Themes.Endfield.RadarField>(window));
        Assert.Equal(Curio.App.Themes.Endfield.RadarPart.Page, field.Part);
        var column = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name is "StartColumn" or "OpeningColumn");
        var centre = field.TranslatePoint(new Point(field.Bounds.Width / 2, field.Bounds.Height / 2), window)!.Value;
        var middle = column.TranslatePoint(new Point(column.Bounds.Width / 2, column.Bounds.Height / 2), window)!.Value;
        Assert.Equal(middle.X, centre.X, 1.0);
        Assert.Equal(middle.Y, centre.Y, 1.0);
    }

    // Behind the window's buttons is the page's own sky: no step in its colour where the header strip ends, and the
    // strip still drags the window.
    private static void SkyReachesTheTop(MainWindow window)
    {
        using var frame = Snapshots.Capture(window, "sp-sky");
        var header = window.GetVisualDescendants().OfType<HeaderStrip>().Single();
        var edge = (int)header.Bounds.Height;
        int Steps(int y) => Enumerable.Range(0, frame.PixelSize.Width).Count(x =>
        {
            var above = Snapshots.PixelAt(frame, x, y - 1);
            var below = Snapshots.PixelAt(frame, x, y);
            return Enumerable.Range(0, 3).Any(i => Math.Abs((int)((above >> (8 * i)) & 0xFF) - (int)((below >> (8 * i)) & 0xFF)) > 2);
        });

        // A painted sky changes a little from row to row: no more there than in the rows beside it.
        var usual = new[] { edge - 6, edge - 4, edge + 4, edge + 6 }.Max(Steps);
        Assert.True(Steps(edge) < usual + (frame.PixelSize.Width / 50), $"a step at {Steps(edge)} of {frame.PixelSize.Width} pixels, beside it {usual}");
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(new Point(300, 10)));
        Assert.Contains(hit.GetSelfAndVisualAncestors().OfType<Control>(), c => c.Name == "Strip");
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "mda-opening-dark")]
    [InlineData(ThemeMode.Light, "mda-opening-light")]
    [InlineData(ThemeMode.Dark, "sp-opening", "silver-palace")]
    [InlineData(ThemeMode.Dark, "ef-dark-opening", "endfield")]
    [InlineData(ThemeMode.Light, "ef-light-opening", "endfield")]
    public async Task Opening(ThemeMode mode, string name, string key = "curio")
    {
        App.Themes.Apply(key, mode);
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        var window = new MainWindow { DataContext = shell, Width = 900, Height = 560 };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.OpenForTests = async (_, progress, ct) =>
        {
            progress.Report(OpenStage.Repairing);
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        };
        var delay = new TaskCompletionSource();
        var asked = TimeSpan.Zero;
        var wait = OpeningPage.Wait;
        OpeningPage.Wait = (time, ct) =>
        {
            asked = time;
            return delay.Task.WaitAsync(ct);
        };
        try
        {
            window.Show();
            var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            Dispatcher.UIThread.RunJobs();
            var column = window.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "OpeningColumn");
            Assert.Equal(0, column.Opacity);   // a quick opening shows nothing that would flash

            Assert.Equal(TimeSpan.FromMilliseconds(200), asked);
            delay.SetResult();
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, column.Opacity);
            Assert.Contains(Visible<TextBlock>(window), t => t.Text == Strings.OpenStageRepairing);
            Assert.Single(Visible<ProgressBar>(window));
            Assert.Single(Visible<TextBlock>(window), t => t.Text == Strings.AppTitle);
            Snapshots.Capture(window, name);
            if (key == "silver-palace") SkyReachesTheTop(window);
            if (key == "endfield")
            {
                TheRoundScreenStandsBehind(window);
                var found = LookChecks.Contrast(window, name + "-bare");
                Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
            }

            gate.TrySetResult();
            await open;
        }
        finally
        {
            OpeningPage.Wait = wait;
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    private static void WithStart(ThemeMode mode, int width, int height, Action<MainWindow, ShellViewModel> check,
        string key = "curio")
    {
        App.Themes.Apply(key, mode);
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        var window = new MainWindow { DataContext = shell, Width = width, Height = height };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            check(window, shell);
        }
        finally
        {
            window.Close();
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
