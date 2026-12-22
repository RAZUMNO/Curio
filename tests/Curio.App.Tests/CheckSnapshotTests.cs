using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Tests;

public class CheckSnapshotTests
{
    [AvaloniaFact]
    public async Task Check_panel()
    {
        await using var f = await CheckFixture.CreateAsync();
        File.Delete(await f.ImportAsync("holiday-beach.png", 11));
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), TestContext.Current.CancellationToken);
        await f.SqlAsync("INSERT INTO findings(kind, detail, found_at) VALUES ('move_leftovers', 'D:\\Old media', 1)");
        var vm = await f.PanelAsync(f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance }) ;
        var window = new Window { Width = 300, Height = 640, Content = new LibraryCheckPanel { DataContext = vm } };
        window.Show();
        try
        {
            for (var i = 0; i < 500 && vm.Count != 2; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(10, TestContext.Current.CancellationToken);
            }

            Dispatcher.UIThread.RunJobs();
            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains("holiday-beach.png", texts);
            Assert.Contains(Strings.CheckMissing, texts);
            Assert.Contains(Strings.CheckLeftovers, texts);
            var frame = Snapshots.Capture(window, "check-panel");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
        }
        finally
        {
            window.Close();
        }
    }
}
