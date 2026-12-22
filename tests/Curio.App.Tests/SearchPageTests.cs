using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>The search bar and the grid as parts of the real window over a real library.</summary>
public class SearchPageTests
{
    [AvaloniaFact]
    public async Task The_library_page_searches_paints_and_closes()
    {
        using var f = new HostFixture();
        var delays = new List<TimeSpan>();
        var options = new HostOptions
        {
            Ffmpeg = f.NoFfmpeg(),
            MaintenanceDelay = (span, ct) =>
            {
                lock (delays) delays.Add(span);
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
        };
        var shell = new ShellViewModel(AvaloniaUiDispatcher.Instance, new FakeDialogService(),
            new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")), f.Platform())
        {
            OpenForTests = (request, progress, ct) => LibraryHost.OpenAsync(request, f.Platform(), progress, ct, options),
        };
        var window = new MainWindow { DataContext = shell };
        window.Show();
        try
        {
            await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, Create: true));
            var page = Assert.IsType<LibraryPageViewModel>(shell.CurrentPage);
            var view = UiTestHarness.LibraryPageOf(window);
            await PumpAsync(() => page.IsEmpty && view.FindControl<TextBlock>("EmptyState")!.IsEffectivelyVisible
                && view.GetVisualDescendants().OfType<ResultsGrid>().Any());
            await PumpAsync(() => { lock (delays) return delays.Count > 0; });   // first paint of an empty library

            var bar = page.Search!;
            bar.Text = "name:nothing";
            bar.SubmitNow();
            await PumpAsync(() => view.FindControl<TextBlock>("EmptyState")!.Text == Curio.App.Resources.Strings.EmptyNoMatch);

            await SeedAsync(page.Host!, 40);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(page.Grid!.Items);   // the grid does not refresh by itself
            view.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "SearchText").Text = "";
            bar.SubmitNow();
            await PumpAsync(() => page.Grid.Items.Count == 40 && view.GetVisualDescendants().OfType<ListBoxItem>()
                .Count(i => i.DataContext is FileTile && i.IsEffectivelyVisible) > 10);
            lock (delays) Assert.Equal([MaintenanceRunner.StartDelay], delays);
            var frame = Snapshots.Capture(window, "library-search");
            Assert.True(Snapshots.DistinctColors(frame) >= 4);

            var host = page.Host!;
            var grid = page.Grid;
            var running = grid.RunAsync(new SearchRequest(null, LibraryView.All, SortOrder.Default));
            var closing = shell.CloseLibraryAsync();
            await PumpAsync(() => closing.IsCompleted);
            await closing;
            Assert.True(running.IsCompleted);
            Assert.Equal(0, host.Maintenance.ActiveSearches);

            var count = grid.Items.Count;
            await grid.RunAsync(new SearchRequest(null, LibraryView.Trash, SortOrder.Default));   // a closed grid ignores it
            Assert.Equal(count, grid.Items.Count);
        }
        finally
        {
            var close = shell.CloseLibraryAsync();
            await PumpAsync(() => close.IsCompleted);
            window.Close();
        }
    }

    private static async Task PumpAsync(Func<bool> condition)
    {
        var start = Environment.TickCount64;
        while (true)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out");
            await Task.Delay(10);
        }
    }
}
