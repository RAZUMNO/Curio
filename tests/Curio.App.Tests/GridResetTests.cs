using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

public class GridResetTests
{
    private static long[] Ids(int count) => [.. Enumerable.Range(1, count).Select(i => (long)i)];

    private static (GridViewModel Vm, FileGrid Grid) Show(HostFixture f, Curio.App.Services.LibraryHost host)
    {
        var vm = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine());
        var view = new ResultsGrid { DataContext = vm };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (vm, new FileGrid(window, view.GetVisualDescendants().OfType<ListBox>().Single(), null));
    }

    [AvaloniaFact]
    public async Task Reset_after_End_scrolls_to_top()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var (vm, grid) = Show(f, host);
        try
        {
            vm.Items.Append(Ids(10_000));
            Dispatcher.UIThread.RunJobs();
            grid.FocusItem(0);
            grid.Press(Key.End, PhysicalKey.End);
            Assert.Equal(9_999, grid.FocusedIndex);
            Assert.True(grid.Scroll.Offset.Y > 0);
            grid.ResizeLikeUser(900);
            Dispatcher.UIThread.RunJobs();   // the panel remembers "the end"

            vm.Items.Reset();
            vm.Items.Append(Ids(50));
            Dispatcher.UIThread.RunJobs();
            grid.ResizeLikeUser(1100);
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(0, grid.Scroll.Offset.Y);
            FileGrid.AssertOnScreen(grid.Scroll, grid.List.ContainerFromIndex(0)!);

            vm.Items.Append(Ids(10_000));   // a later chunk must not bring the old offset back
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, grid.Scroll.Offset.Y);
        }
        finally
        {
            grid.Window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_first_layout_of_an_empty_grid_counts_as_the_first_paint()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var vm = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, f.Tmp.Path), new FakeSearchEngine());
        var raised = 0;
        vm.FirstPaint += () => raised++;
        var window = new Window { Width = 800, Height = 600, Content = new ResultsGrid { DataContext = vm } };

        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.Width = 700;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(1, raised);
        }
        finally
        {
            window.Close();
        }
    }
}
