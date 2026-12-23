using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Data.Folders;
using Curio.Data.Sql;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

/// <summary>What an import does to the folders is read along with its progress, not at every one of its notes.</summary>
public class FolderImportNewsTests
{
    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(3);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The waits between two readings during an import, ended by hand; every other wait is over at once.
    private sealed class Waits
    {
        private readonly List<TaskCompletionSource> _held = [];

        public Task Delay(TimeSpan time, CancellationToken ct)
        {
            if (time != ReadEvery) return Task.CompletedTask;
            var done = new TaskCompletionSource();
            ct.Register(() => done.TrySetCanceled(ct));
            _held.Add(done);
            return done.Task;
        }

        public void End()
        {
            foreach (var wait in _held.ToArray()) wait.TrySetResult();
            _held.Clear();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // Long enough for a reading that was asked for to be shown.
    private static async Task PumpAsync()
    {
        for (var i = 0; i < 30; i++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10, Ct);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static Task UntilAsync(Func<bool> condition) => SearchTestSupport.UntilAsync(() =>
    {
        Dispatcher.UIThread.RunJobs();
        return condition();
    });

    private static async Task UntilDoneAsync(Task task)
    {
        await SearchTestSupport.UntilAsync(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return task.IsCompleted;
        });
        await task;
    }

    // As an import does it: the row is committed by another writer, which then tells the folders.
    private static async Task ImportIntoAsync(FolderFixture f, long folder, long file, int position)
    {
        var told = 0;
        void Told(FoldersChanged change) => Interlocked.Increment(ref told);
        f.Host.Folders.Changed += Told;
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("INSERT INTO folder_files (folder_id, file_id, position, added_at) VALUES ($f, $i, $p, 1)", tx)
                .P("$f", folder).P("$i", file).P("$p", position);
            return cmd.ExecuteNonQuery();
        }, Ct);
        f.Host.Folders.Committed(false, false, [folder]);
        await f.UntilAsync(() => Volatile.Read(ref told) > 0, "the news");
        f.Host.Folders.Changed -= Told;
    }

    private static long[] Ids(FolderFixture f) => [.. Enumerable.Range(0, f.Page.Grid!.Items.Count).Select(f.Page.Grid.Items.IdAt)];

    [AvaloniaFact]
    public async Task An_import_into_the_open_folder_in_My_order_is_read_once_per_wait_and_a_move_at_once()
    {
        var waits = new Waits();
        await using var f = await FolderFixture.OpenAsync(8, delay: waits.Delay);
        var fate = await f.FolderAsync("Fate");
        await f.PutAsync(fate, f.Files[..3]);
        await f.OpenFolderAsync("Fate", 3);
        f.Search.SortIndex = (int)SortKey.FolderOrder;
        await f.UntilAsync(() => Ids(f).SequenceEqual(f.Files[..3]), "the folder's order");
        await PumpAsync();
        waits.End();

        await ImportIntoAsync(f, fate, f.Files[3], 1_000_000);
        await f.ShowsAsync(4);   // the first at once

        await ImportIntoAsync(f, fate, f.Files[4], 2_000_000);
        await ImportIntoAsync(f, fate, f.Files[5], 3_000_000);
        await PumpAsync();
        Assert.Equal(4, f.Page.Grid!.Items.Count);
        waits.End();
        await f.ShowsAsync(6);

        // Within the wait that follows, what the user moves shows at once.
        await f.Page.Grid.MoveToAsync([f.Files[5]], 0);
        await f.UntilAsync(() => Ids(f)[0] == f.Files[5], "the moved file first");
    }

    [AvaloniaFact]
    public async Task Imported_tree_news_reads_the_review_list_once_per_wait()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var waits = new Waits();
        var page = new LibraryPageViewModel(f.Host, f.Ui with { Delay = waits.Delay });
        try
        {
            await f.NearMatchAsync();
            await page.Review!.RefreshAsync();
            var readings = 0;
            page.Review.Reading = () => Interlocked.Increment(ref readings);
            waits.End();

            async Task NewsAsync()
            {
                var told = 0;
                void Told(FoldersChanged change) => Interlocked.Increment(ref told);
                f.Host.Folders.Changed += Told;
                f.Host.Folders.Committed(true, false, []);
                await UntilAsync(() => Volatile.Read(ref told) > 0);
                f.Host.Folders.Changed -= Told;
                await PumpAsync();
            }

            await NewsAsync();
            Assert.Equal(1, readings);
            await NewsAsync();
            await NewsAsync();
            Assert.Equal(1, readings);
            waits.End();
            await PumpAsync();
            Assert.Equal(2, readings);

            // A folder the user makes names a place for a held file: at once.
            await f.Host.Folders.CreateAsync(null, "Art", Ct);
            await PumpAsync();
            Assert.Equal(3, readings);
        }
        finally
        {
            waits.End();
            await page.Jobs!.CloseAsync();
            await page.CloseSearchAsync();
            await page.Inspector!.CloseAsync();
            await page.Review!.CloseAsync();
        }
    }

    // What a reading writes down (what was asked, which readings run) is also read by the UI thread: only it may write.
    [AvaloniaFact]
    public async Task A_second_reading_of_the_review_list_is_started_on_the_UI_thread()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var panel = new ImportReviewViewModel(f.Host, f.Ui);
        await UntilDoneAsync(panel.RefreshAsync());
        var ui = Environment.CurrentManagedThreadId;
        var threads = new List<int>();
        panel.Starting = () => { lock (threads) threads.Add(Environment.CurrentManagedThreadId); };

        var first = panel.RefreshAsync();
        var second = panel.RefreshAsync();
        await UntilDoneAsync(Task.WhenAll(first, second));

        lock (threads) Assert.Equal([ui, ui], threads);
        await UntilDoneAsync(panel.CloseAsync());
    }

    [AvaloniaFact]
    public async Task Only_one_reading_of_the_review_list_runs_and_one_waits()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var panel = new ImportReviewViewModel(f.Host, f.Ui);
        await UntilDoneAsync(panel.RefreshAsync());

        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var readings = 0;
        panel.Reading = () =>
        {
            Interlocked.Increment(ref readings);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        var first = panel.RefreshAsync();
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), Ct));
        await f.PreviouslyDeletedAsync();
        var second = panel.RefreshAsync();
        var third = panel.RefreshAsync();
        await PumpAsync();
        Assert.Equal(1, readings);
        Assert.False(second.IsCompleted);

        release.Set();
        await UntilDoneAsync(Task.WhenAll(first, second, third));
        Assert.Equal(2, readings);
        Assert.Equal(2, panel.Items.Count);
        await UntilDoneAsync(panel.CloseAsync());
    }
}
