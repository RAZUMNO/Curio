using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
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
    public void Start(ThemeMode mode, int width, int height, string name) => WithStart(mode, width, height, (window, _) =>
    {
        var logo = Visible<ContentControl>(window).Single(c => c.Name == "StartLogo");
        Assert.True(logo.Bounds is { Width: >= 64, Height: >= 64 });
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
        Snapshots.Capture(window, name);
    });

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-start-damaged-dark")]
    [InlineData(ThemeMode.Light, 900, 560, "mda-start-damaged-light")]
    public void Start_with_a_damaged_library(ThemeMode mode, int width, int height, string name) => WithStart(mode, width, height, (window, shell) =>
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
        Snapshots.Capture(window, name);
    });

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, "mda-opening-dark")]
    [InlineData(ThemeMode.Light, "mda-opening-light")]
    public async Task Opening(ThemeMode mode, string name)
    {
        App.Themes.Apply("curio", mode);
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

    private static void WithStart(ThemeMode mode, int width, int height, Action<MainWindow, ShellViewModel> check)
    {
        App.Themes.Apply("curio", mode);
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
