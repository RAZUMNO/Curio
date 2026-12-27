using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Sql;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// The UI thread's cost of a scroll step on the Tags page with 100,000 tags: the layout of the new rows and putting in what
/// was read for them. The reading runs on workers and is not counted, nor is the headless platform's software rendering,
/// which lands in whichever step is running when a frame is due (the app draws with the GPU).
/// </summary>
[Trait("Category", "Performance")]
public class TagsPagePerformanceTests(ITestOutputHelper output)
{
    [AvaloniaTheory]
    [InlineData(120.0, 8.0)]   // one mouse-wheel notch
    [InlineData(800.0, 16.0)]  // one page
    public async Task Scroll_step_over_100000_tags_stays_under_budget(double stepPx, double budgetMs)
    {
        var posted = new QueuedUiDispatcher();
        await using var f = await TagsPageFixture.OpenAsync(posted);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < 100000)
            INSERT INTO tags(group_id, name, sort_key, display, created_at)
            SELECT 1, printf('t%06d', i), printf('t%06d', i), printf('t%06d', i), i FROM n
            """, tx).ExecuteNonQuery(), TestContext.Current.CancellationToken);
        var view = new TagsPage { DataContext = f.Tags };
        var window = new Window { Width = 1280, Height = 800, Content = view };
        window.Show();
        try
        {
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");

            async Task SettleAsync()
            {
                do
                {
                    await f.Tags.Idle;
                    posted.RunAll();
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                }
                while (posted.Count > 0 || !f.Tags.Idle.IsCompleted);
            }

            await SettleAsync();
            Assert.Equal(100_000, f.Tags.Rows.Count);
            var list = view.FindControl<ListBox>("TagList")!;
            var scroll = (ScrollViewer)list.Scroll!;
            var watch = new Stopwatch();

            async Task StepAsync(int i)
            {
                watch.Start();
                scroll.Offset = new Vector(0, i * stepPx);
                window.UpdateLayout();
                posted.RunAll();   // asks for the new rows
                watch.Stop();
                await f.Tags.Idle;
                watch.Start();
                posted.RunAll();   // puts them in
                window.UpdateLayout();
                watch.Stop();
                Dispatcher.UIThread.RunJobs();   // the render, when one is due
            }

            for (var i = 1; i <= 30; i++) await StepAsync(i);   // warm-up (JIT, containers)
            watch.Reset();
            for (var i = 31; i <= 130; i++) await StepAsync(i);
            var avg = watch.Elapsed.TotalMilliseconds / 100;

            var shown = list.GetRealizedContainers().Where(c => c.IsEffectivelyVisible).ToList();
            output.WriteLine($"Tags page, 100,000 tags, {stepPx}px step: {avg:F2} ms ({shown.Count} rows made)");
            Assert.NotEmpty(shown);
            Assert.All(shown, c =>
            {
                var row = (TagRowViewModel)c.DataContext!;
                Assert.True(row.IsLoaded);
                Assert.Equal(row.Name, c.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Classes.Contains("cellName")).Text);
            });
            Assert.True(avg < budgetMs, $"avg {avg:F2} ms per {stepPx}px step (budget {budgetMs} ms)");
        }
        finally
        {
            window.Close();
        }
    }
}
