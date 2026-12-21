using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class MainWindowTests
{
    private static UiContext Ui(PlatformServices? platform = null) =>
        new(new ImmediateUiDispatcher(), new FakeDialogService(), new RecordingToastService(), new InMemorySettingsStore())
        {
            Platform = platform,
        };

    private static MainWindow ShowWindow(int demoItems)
    {
        var shell = new ShellViewModel(Ui(), new NoHostFactory());
        shell.StartDemo(demoItems);
        var window = new MainWindow();
        window.Bind(shell, new ToastHostViewModel(new FakeToastService()));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    /// <summary>Never opens a library: the pages here are set by <see cref="ShellViewModel.StartDemo"/>.</summary>
    private sealed class NoHostFactory : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private static Color TokenColor(MainWindow window, string key)
    {
        Assert.True(window.TryFindResource(key, window.ActualThemeVariant, out var value));
        return Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
    }

    private static Color BackgroundOf(Panel panel)
    {
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(panel.Background);
        return brush.Color;
    }

    private static Color BackgroundOf(MainWindow window)
    {
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(window.Background);
        return brush.Color;
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Shell_has_three_panes_and_renders(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow? window = null;
        try
        {
            window = ShowWindow(1000);

            Assert.Equal(220, TestTree.Named<DockPanel>(window, "Sidebar").Bounds.Width, 0.5);
            Assert.Equal(300, TestTree.Named<DockPanel>(window, "Inspector").Bounds.Width, 0.5);
            Assert.Equal(6, TestTree.Named<ListBox>(window, "NavList").ItemCount);
            Assert.False(TestTree.Named<TextBlock>(window, "EmptyState").IsVisible);
            var grid = (VirtualizingUniformGrid)TestTree.Named<ListBox>(window, "FileGrid").ItemsPanelRoot!;
            Assert.True(grid.RealizedCount > 0);

            var frame = Snapshots.Capture(window, $"main-window-{variant}");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
        }
    }

    [AvaloniaFact]
    public void Empty_library_shows_the_empty_state()
    {
        var window = ShowWindow(0);
        try
        {
            Assert.True(TestTree.Named<TextBlock>(window, "EmptyState").IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Without_mica_the_window_and_sidebar_use_the_solid_token(string variant)
    {
        var app = Application.Current!;
        var previous = app.RequestedThemeVariant;
        app.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        MainWindow? window = null;
        try
        {
            window = ShowWindow(0);   // the headless platform never grants Mica
            Assert.DoesNotContain("mica", window.Classes);
            var token = TokenColor(window, "SurfaceRaisedBrush");
            Assert.NotEqual(Colors.Transparent, token);
            Assert.Equal(token, BackgroundOf(window));
            Assert.Equal(token, BackgroundOf(TestTree.Named<DockPanel>(window, "Sidebar")));
        }
        finally
        {
            window?.Close();
            app.RequestedThemeVariant = previous;
        }
    }

    [AvaloniaFact]
    public void With_mica_the_window_and_sidebar_are_transparent()
    {
        var window = ShowWindow(0);
        try
        {
            window.Classes.Add("mica");   // MainWindow adds this only when Windows 11 grants Mica
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Colors.Transparent, BackgroundOf(window));
            Assert.Equal(Colors.Transparent, BackgroundOf(TestTree.Named<DockPanel>(window, "Sidebar")));
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Two clicks on the X. The first cancels the close and disposes the library; the second arrives while that dispose is
    /// still running and must be ignored — the window stays open until the library is really gone, and then closes once.
    /// The dispose is held open by the start-up maintenance's delay, the one part of it a test controls: the maintenance
    /// waits for the gate, and the host's dispose waits for the maintenance.
    /// </summary>
    [AvaloniaFact]
    public async Task Closing_twice_disposes_the_library_once_and_keeps_the_window_open_until_it_is_done()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var steps = new StepLog();
        var options = f.Options(steps) with
        {
            MaintenanceDelay = (span, ct) => span == MaintenanceRunner.StartDelay
                ? gate.Task
                : Task.Delay(Timeout.InfiniteTimeSpan, ct),
        };
        var platform = f.Platform();
        var shell = new ShellViewModel(Ui(platform: platform), new GatedHostFactory(f, options));
        var window = new MainWindow();
        window.Bind(shell, new ToastHostViewModel(new FakeToastService()));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: false));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            page.RunFirstPaint();   // start-up maintenance now waits for the gate, so the dispose waits for it too
            Assert.NotNull(shell.Host);

            window.Close();
            window.Close();   // the second click lands while the library is still being disposed

            Assert.True(shell.IsClosing);
            Assert.True(window.IsVisible);   // the window stayed open: the second request was ignored
            Assert.Equal(0, DisposeCount(steps));

            gate.SetResult();   // the dispose may finish now
            await WaitUntilAsync(() => !window.IsVisible);

            Assert.False(window.IsVisible);
            Assert.Equal(1, DisposeCount(steps));   // and it ran exactly once
            Assert.Null(shell.Host);
        }
        finally
        {
            gate.TrySetResult();
            window.Close();
        }
    }

    private static int DisposeCount(StepLog steps) => steps.Steps.Count(s => s == "dispose.library");

    /// <summary>Opens the fixture's library with options the test controls.</summary>
    private sealed class GatedHostFactory(HostFixture f, HostOptions options) : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
            LibraryHost.OpenAsync(request, f.Platform(), progress, ct, options);
    }

    /// <summary>Pumps the UI thread until <paramref name="condition"/> holds, or gives up after five seconds.</summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var clock = Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < 5000)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// The toast host's data context is the host view-model, not the shell's: with the shell's context every binding in the
    /// toast host fails, the empty toast border stays in the corner and a real toast's text never shows. And a second toast
    /// must replace the first one's text and buttons, not keep showing them.
    /// </summary>
    [AvaloniaFact]
    public void The_window_shows_a_toast_through_its_host()
    {
        var shell = new ShellViewModel(Ui(), new NoHostFactory());
        shell.StartDemo(0);
        var service = new ToastService(new ImmediateUiDispatcher());
        var host = new ToastHostViewModel(service);
        var window = new MainWindow();
        window.Bind(shell, host);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var toast = TestTree.Named<Border>(window, "Toast");
            var text = TestTree.Named<TextBlock>(window, "ToastText");
            var actions = TestTree.Named<StackPanel>(window, "ToastActions");
            Assert.False(toast.IsVisible);                       // no toast: nothing in the corner

            service.Show(new ToastMessage("Restored the backup of the library.",
                [new ToastAction("Open it", () => Task.CompletedTask)]));
            Dispatcher.UIThread.RunJobs();

            Assert.True(toast.IsVisible);
            Assert.True(text.IsVisible);
            Assert.Equal("Restored the backup of the library.", text.Text);
            Assert.True(actions.IsVisible);

            service.Show(new ToastMessage("A second toast.", []));   // queued behind the first: one at a time
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("Restored the backup of the library.", text.Text);

            host.Dismiss();                                          // the first goes, the second shows
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("A second toast.", text.Text);              // the bound text follows the new toast
            Assert.False(actions.IsVisible);                         // and so does the row of buttons
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// The four panes are stacked in one Grid, so all four would be up at once unless the page shows only the slot of the
    /// selected tab.
    /// </summary>
    [AvaloniaFact]
    public void The_right_pane_shows_only_the_selected_tabs_slot()
    {
        var shell = new ShellViewModel(Ui(), new NoHostFactory());
        shell.StartDemo(0);
        var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
        var inspector = new TextBlock();
        var jobs = new TextBlock();
        var review = new TextBlock();
        var check = new TextBlock();
        page.InspectorSlot = inspector;
        page.JobsSlot = jobs;
        page.ReviewSlot = review;
        page.CheckSlot = check;

        var window = new MainWindow();
        window.Bind(shell, new ToastHostViewModel(new FakeToastService()));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            var info = TestTree.Named<ContentControl>(window, "InspectorPane");
            var jobsPane = TestTree.Named<ContentControl>(window, "JobsPane");
            var reviewPane = TestTree.Named<ContentControl>(window, "ReviewPane");
            var checkPane = TestTree.Named<ContentControl>(window, "CheckPane");

            Assert.Same(inspector, info.Content);
            Assert.True(info.IsVisible);
            Assert.False(jobsPane.IsVisible);
            Assert.False(reviewPane.IsVisible);
            Assert.False(checkPane.IsVisible);

            // The tab strip follows the view-model, and the panes follow the tab strip.
            var tabs = TestTree.Named<ListBox>(window, "PaneTabs");
            page.RightPane.SelectedTab = RightPaneTab.Jobs;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1, tabs.SelectedIndex);

            Assert.False(info.IsVisible);
            Assert.True(jobsPane.IsVisible);
            Assert.Same(jobs, jobsPane.Content);
            Assert.False(reviewPane.IsVisible);
            Assert.False(checkPane.IsVisible);

            page.RightPane.SelectedTab = RightPaneTab.Check;
            Dispatcher.UIThread.RunJobs();
            Assert.False(jobsPane.IsVisible);
            Assert.True(checkPane.IsVisible);
            Assert.Same(check, checkPane.Content);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// Folders, Smart folders and Downloads are placeholders: the whole item is disabled, not only its text, so they cannot
    /// be selected or focused, and the tooltip still explains why.
    /// </summary>
    [AvaloniaFact]
    public void The_placeholder_navigation_entries_are_disabled_on_their_item()
    {
        var window = ShowWindow(0);
        try
        {
            var nav = TestTree.Named<ListBox>(window, "NavList");
            for (var index = 0; index < 3; index++)
            {
                Assert.True(nav.ContainerFromIndex(index)!.IsEnabled, $"entry {index} must be usable");
            }

            for (var index = 3; index < 6; index++)
            {
                var item = nav.ContainerFromIndex(index)!;
                Assert.False(item.IsEnabled, $"entry {index} is a placeholder and must be disabled");

                // …and it still says why, over a disabled control.
                var text = item.GetVisualDescendants().OfType<TextBlock>().Single();
                Assert.Equal(Strings.NavLater, ToolTip.GetTip(text));
            }
        }
        finally
        {
            window.Close();
        }
    }
}
