using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Themes;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Data.Import;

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

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-check-full-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-check-full-light")]
    [InlineData(ThemeMode.Light, 900, 560, "mda-check-full-900-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "mda-check-full-900-dark")]
    public Task Full_panel(ThemeMode mode, int width, int height, string name) =>
        PanelSnapshots.TakeAsync(RightPaneTab.Check, mode, width, height, name, FillAsync);

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "mda-check-empty-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "mda-check-empty-light")]
    public Task Empty_panel(ThemeMode mode, int width, int height, string name) =>
        PanelSnapshots.TakeAsync(RightPaneTab.Check, mode, width, height, name, _ => Task.CompletedTask);

    internal static async Task FillAsync(FolderFixture f)
    {
        var ct = TestContext.Current.CancellationToken;
        var path = PanelSnapshots.Picture(f, PanelSnapshots.LongName(".png"), 11);
        await f.Host.Pipeline.ImportAsync(new ImportRequest(path, Path.GetFileName(path), false), ct);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path, ct)));
        File.Delete(f.Host.Session.Layout.StoredPath(sha, "png"));
        await f.Host.Check.VerifyAllAsync(new Progress<double>(), ct);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO findings(kind, detail, found_at) VALUES ('move_leftovers', 'D:\\Old media', 1)";
            return cmd.ExecuteNonQuery();
        }, ct);
        var check = f.Page.CheckPanel!;
        await check.RefreshAsync();
        await f.UntilAsync(() => check.Count >= 2, "the findings");
    }
}
