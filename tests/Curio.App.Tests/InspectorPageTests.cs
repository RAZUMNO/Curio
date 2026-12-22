using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>The inspector wired to the grid of a real library (rows without files are enough).</summary>
public sealed class InspectorPageTests
{
    [AvaloniaFact]
    public async Task The_inspector_follows_the_selection_the_trash_and_a_refresh()
    {
        using var f = new HostFixture();
        var host = await f.OpenAsync(create: true);
        await SeedAsync(host, 3);
        var page = new LibraryPageViewModel(host, Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path));
        try
        {
            var grid = page.Grid!;
            var inspector = page.Inspector!;
            grid.Selection.Source = grid.Items;   // the view does this in the app
            await PumpAsync(() => grid.Items.Count == 3);
            Assert.Equal(Strings.InspectorEmpty, inspector.Message);

            grid.Selection.Select(0);
            await PumpAsync(() => inspector.HasFile);

            grid.Selection.Select(1);
            await PumpAsync(() => inspector.TotalText is not null);
            Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.InspectorSelected, 2), inspector.Message);

            grid.Selection.Clear();
            grid.Selection.Select(0);
            await PumpAsync(() => inspector.HasFile);
            var id = grid.SelectedIds()[0];
            await host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE files SET status = 'archived' WHERE id = " + id.ToString(CultureInfo.InvariantCulture);
                return cmd.ExecuteNonQuery();
            });
            await page.Grid!.RefreshAsync();
            await PumpAsync(() => inspector.Rows.Any(r => r.Value == Strings.InspectorStatusArchived)
                || inspector.Message == Strings.InspectorEmpty);
            Assert.Equal(Strings.InspectorEmpty, inspector.Message);   // archived files left the Inbox

            grid.Selection.Select(0);
            await PumpAsync(() => inspector.HasFile);
            await grid.Commands.TrashSelectedAsync();
            await PumpAsync(() => inspector.Message == Strings.InspectorEmpty);
            Assert.False(inspector.HasFile);
        }
        finally
        {
            await page.Inspector!.CloseAsync();
            await page.Jobs!.CloseAsync();
            await page.CloseSearchAsync();
            await host.DisposeAsync();
        }
    }

    [AvaloniaFact]
    public async Task A_refresh_that_keeps_the_file_reads_it_again()
    {
        using var f = new HostFixture();
        var host = await f.OpenAsync(create: true);
        await SeedAsync(host, 1);
        var page = new LibraryPageViewModel(host, Ui(AvaloniaUiDispatcher.Instance, f.Tmp.Path));
        try
        {
            var grid = page.Grid!;
            var inspector = page.Inspector!;
            grid.Selection.Source = grid.Items;
            await PumpAsync(() => grid.Items.Count == 1);
            grid.Selection.Select(0);
            await PumpAsync(() => inspector.HasFile);
            Assert.False(inspector.HasNames);

            await host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "INSERT INTO file_names(file_id, name, source, first_seen) SELECT id, 'new.png', 'import', 1 FROM files";
                return cmd.ExecuteNonQuery();
            });
            await grid.RefreshAsync();

            await PumpAsync(() => inspector.HasNames);
            Assert.Equal("new.png", Assert.Single(inspector.Names).Name);
        }
        finally
        {
            await page.Inspector!.CloseAsync();
            await page.Jobs!.CloseAsync();
            await page.CloseSearchAsync();
            await host.DisposeAsync();
        }
    }

    private static async Task PumpAsync(Func<bool> condition)
    {
        for (var i = 0; i < 3000; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }

        Assert.Fail("timed out");
    }
}
