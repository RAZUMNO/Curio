using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Repositories;

namespace Curio.App.Tests;

public class CheckPageTests
{
    private static async Task PumpAsync(Func<bool> condition)
    {
        for (var i = 0; i < 2000; i++)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.Fail("timed out");
    }

    // A stored file with no row whose bytes were deleted before: the check holds it for review.
    private static async Task PlantDeletedAsync(CheckFixture f)
    {
        var path = Path.Combine(f.Tmp, "gone.png");
        using (var img = ReviewFixture.Photo(400, 300, 31)) img.WriteToFile(path);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken)));
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Deleted, null, null, null, false), 1);
            return 0;
        }, TestContext.Current.CancellationToken);
        var stored = f.Host.Session.Layout.StoredPath(sha, "png");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(path, stored);
    }

    [AvaloniaFact]
    public async Task The_tab_counts_findings_and_a_check_that_holds_a_file_shows_it_in_review()
    {
        await using var f = await CheckFixture.CreateAsync();
        var page = new LibraryPageViewModel(f.Host, f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance });
        try
        {
            var check = page.CheckPanel!;
            var review = page.Review!;
            await PumpAsync(() => page.Grid!.FoundNothing);
            Assert.Equal(Strings.RightPaneCheck, page.CheckHeader);

            // Found outside the panel: read when the tab is looked at.
            await f.SqlAsync($"INSERT INTO findings(kind, path, found_at) VALUES ('unknown_in_trash', '{Path.Combine(f.Host.Session.Layout.TrashDir, "x")}', 1)");
            page.RightPane.SelectedTab = RightPaneTab.Check;
            await PumpAsync(() => check.Count == 1);
            Assert.Equal(string.Format(System.Globalization.CultureInfo.CurrentCulture, Strings.RightPaneCheckCount, 1), page.CheckHeader);

            await PlantDeletedAsync(f);
            var run = check.CheckCommand.ExecuteAsync(null);
            await PumpAsync(() => run.IsCompleted && review.Count == 1);
        }
        finally
        {
            var closing = Task.WhenAll(page.CheckPanel!.CloseAsync(), page.Review!.CloseAsync(), page.CloseSearchAsync(),
                page.Inspector!.CloseAsync(), page.Jobs!.CloseAsync(), page.Import!.CloseAsync());
            await PumpAsync(() => closing.IsCompleted);
        }
    }
}
