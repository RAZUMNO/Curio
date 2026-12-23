using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ShellSnapshotTests
{
    private const string ToastText = "Imported 12 files.";

    private static (MainWindow Window, ShellViewModel Shell) Show(AppSettingsStore settings, PlatformServices? platform = null,
        FakeDialogService? dialogs = null, int? demo = null)
    {
        var shell = UiTestHarness.Shell(settings, platform, dialogs, null, demo);
        var window = new MainWindow { DataContext = shell };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, shell);
    }

    private static void Settle() => Dispatcher.UIThread.RunJobs();

    /// <summary>What the user can see of <typeparamref name="T"/> in <paramref name="root"/>.</summary>
    private static IReadOnlyList<T> Visible<T>(Visual root) where T : Visual =>
        [.. root.GetVisualDescendants().OfType<T>().Where(v => v.IsEffectivelyVisible)];

    private static bool ShowsText(Visual root, string? text) => Visible<TextBlock>(root).Any(t => t.Text == text);

    private static bool ShowsButton(Visual root, string label) => Visible<Button>(root).Any(b => b.Content as string == label);

    [AvaloniaFact]
    public void Start_page_snapshot()
    {
        using var tmp = new TempDir();
        var (window, _) = Show(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        try
        {
            Assert.IsType<StartPageViewModel>(window.DataContext is ShellViewModel s ? s.CurrentPage : null);
            Assert.True(ShowsButton(window, Strings.StartCreate));
            Assert.True(ShowsButton(window, Strings.StartOpen));
            var frame = Snapshots.Capture(window, "shell-start");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Start_page_with_an_error_snapshot()
    {
        using var tmp = new TempDir();
        var (window, shell) = Show(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        try
        {
            var start = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
            start.ShowFailure(OpenFailure.Unreadable, "database disk image is malformed");
            Settle();

            Assert.True(start.HasError);
            Assert.True(ShowsText(window, start.ErrorText));
            var frame = Snapshots.Capture(window, "shell-start-error");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Opening_page_snapshot()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var (window, shell) = Show(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.OpenForTests = async (_, progress, ct) =>
        {
            progress.Report(OpenStage.Migrating);
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        };
        try
        {
            var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            Settle();

            var opening = Assert.IsType<OpeningPageViewModel>(shell.CurrentPage);
            Assert.Equal(Strings.OpenStageMigrating, opening.StageText);
            Assert.True(ShowsText(window, Strings.OpenStageMigrating));
            var bar = Assert.Single(Visible<ProgressBar>(window));
            Assert.True(bar.IsIndeterminate);
            Assert.False(ShowsButton(window, Strings.CommonCancel));   // no Cancel during Migrating
            var frame = Snapshots.Capture(window, "shell-opening-migrating");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);

            gate.TrySetResult();
            await open;
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Library_page_empty_snapshot()
    {
        using var tmp = new TempDir();
        var (window, shell) = Show(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), demo: 0);
        try
        {
            var library = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            var page = UiTestHarness.LibraryPageOf(window);
            Assert.Equal(5, Visible<ListBoxItem>(page.FindControl<ListBox>("NavigationList")!).Count);
            Assert.Equal(4, Visible<TabItem>(page.FindControl<TabControl>("RightTabs")!).Count);
            Assert.True(ShowsText(page, library.StatusText));
            var frame = Snapshots.Capture(window, "shell-library-empty");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Library_page_with_banner_and_toast_snapshot()
    {
        using var tmp = new TempDir();
        var (window, shell) = Show(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), demo: 600);
        try
        {
            shell.AddBanner(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.FilesRoot));
            shell.ToastHost.Show(new ToastMessage(ToastText, []));
            Settle();

            var banner = Assert.Single(shell.Banners);
            Assert.NotNull(shell.ToastHost.Current);
            Assert.True(ShowsText(window, banner.Text));
            Assert.True(ShowsText(window, ToastText));
            var frame = Snapshots.Capture(window, "shell-library-banner-toast");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            window.Close();
        }
    }
}
