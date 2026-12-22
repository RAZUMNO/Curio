using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class JobsSnapshotTests
{
    [AvaloniaFact]
    public async Task Jobs_panel_report()
    {
        await using var f = await JobsFixture.CreateAsync();
        var panel = f.Panel(AvaloniaUiDispatcher.Instance);
        var finished = await f.EnqueueAsync("a.png", "b.png", "kept-1.jpg", "kept-2.jpg", "bad-file.png", "near-copy.png");
        var running = await f.EnqueueAsync("c.png", "hold.png");
        var window = new Window { Width = 320, Height = 640, Content = new JobsPanel { DataContext = panel } };
        window.Show();
        try
        {
            await PumpAsync(() => panel.Batches.Count == 2 && panel.Batches.Any(b => b.Finished) && panel.Batches.Any(b => b.Done == 1 && !b.Finished));
            panel.Batches.Single(b => b.BatchId == finished).IsExpanded = true;
            await PumpAsync(() => window.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible && t.Text == "near-copy.png"));

            var texts = window.GetVisualDescendants().OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text).ToList();
            Assert.Contains(string.Format(Strings.ReportImported, 4), texts);
            Assert.Contains(string.Format(Strings.ReportKeptNoRecycleBin, 2), texts);
            Assert.Contains("bad-file.png", texts);
            Assert.Contains(string.Format(Strings.JobsProgress, 1, 2), texts);
            // A screen reader reads a problem row as its file and what happened (final review J-M7).
            var rows = window.GetVisualDescendants().OfType<ListBoxItem>().ToList();
            Assert.NotEmpty(rows);
            Assert.All(rows, row =>
            {
                var problem = Assert.IsType<ReportProblemRow>(row.DataContext);
                Assert.Equal($"{problem.Name}. {problem.Text}", Avalonia.Automation.AutomationProperties.GetName(row));
            });
            var frame = Snapshots.Capture(window, "jobs-panel-report");
            Assert.True(Snapshots.DistinctColors(frame) >= 3);
            Assert.Equal(running, panel.Batches[0].BatchId);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task PumpAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1500; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("timed out");
    }
}
