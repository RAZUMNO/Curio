using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Curio.App.Controls;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class MainWindowTests
{
    private static UiContext Ui() =>
        new(new ImmediateUiDispatcher(), new FakeDialogService(), new RecordingToastService(), new InMemorySettingsStore());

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
}
