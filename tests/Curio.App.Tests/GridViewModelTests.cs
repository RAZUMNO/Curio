using Avalonia.Headless.XUnit;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

public sealed class GridViewModelTests : IAsyncDisposable
{
    private readonly HostFixture _fixture = new();
    private readonly FakeSearchEngine _search = new();
    private LibraryHost? _host;

    private async Task<LibraryHost> HostAsync(HostOptions? options = null) => _host ??= await _fixture.OpenAsync(create: true, options);

    private async Task<GridViewModel> GridAsync(IUiDispatcher? dispatcher = null) =>
        new(await HostAsync(), Ui(dispatcher ?? ImmediateUiDispatcher.Instance, _fixture.Tmp.Path), _search);

    public async ValueTask DisposeAsync()
    {
        if (_host is not null) await _host.DisposeAsync();
        _fixture.Dispose();
    }

    private static string Done(int count) =>
        count == 1 ? Strings.StatusItemCountOne : string.Format(CultureInfo.CurrentCulture, Strings.StatusItemCount, count);

    private static string Streaming(int count) => count == 1
        ? Strings.StatusItemCountStreamingOne
        : string.Format(CultureInfo.CurrentCulture, Strings.StatusItemCountStreaming, count);

    private static long[] Ids(long from, int count) => [.. Enumerable.Range(0, count).Select(i => from + i)];

    private static long[] Shown(GridViewModel grid) => [.. Enumerable.Range(0, grid.Items.Count).Select(grid.Items.IdAt)];

    [Fact]
    public async Task Streams_the_real_library_in_order()
    {
        var host = await HostAsync();
        await SeedAsync(host, 600);
        var grid = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, _fixture.Tmp.Path));

        await grid.RunAsync(Everything);

        Assert.Equal(600, grid.Items.Count);
        Assert.Equal(600, grid.Items.IdAt(0));
        Assert.Equal(1, grid.Items.IdAt(599));
        Assert.Equal(Done(600), grid.CountText);
    }

    [Fact]
    public async Task First_chunk_posts_before_stream_ends()
    {
        var grid = await GridAsync();

        var run = grid.RunAsync(Everything);
        var stream = await _search.NextAsync();
        stream.Send(1, 2, 3);
        await UntilAsync(() => grid.Items.Count == 3, "the first chunk");

        Assert.False(run.IsCompleted);
        stream.Finish();
        await run;
    }

    [Fact]
    public async Task New_search_cancels_previous()
    {
        var grid = await GridAsync();
        var first = grid.RunAsync(Everything);
        var old = await _search.NextAsync();
        old.Send(1, 2);
        await UntilAsync(() => grid.Items.Count == 2);

        var second = grid.RunAsync(Everything with { View = LibraryView.Trash });
        var next = await _search.NextAsync();

        Assert.True(old.Token.IsCancellationRequested);
        Assert.True(old.Left.Task.IsCompleted, "the new stream opened before the old one was left");
        Assert.Equal(LibraryView.Trash, next.Request.View);
        next.Send(7);
        next.Finish();
        await Task.WhenAll(first, second);
        Assert.Equal([7L], Shown(grid));
        Assert.Equal(Done(1), grid.CountText);
    }

    [Fact]
    public async Task A_chunk_posted_by_a_cancelled_search_never_lands()
    {
        var ui = new QueuedUiDispatcher();
        var dispatcher = new CountingQueue(ui);
        var grid = await GridAsync(dispatcher);
        var first = grid.RunAsync(Everything);
        var old = await _search.NextAsync();
        old.Send(1, 2);
        await UntilAsync(() => dispatcher.Posts > 0, "the posted chunk");   // queued, not yet run

        var second = grid.RunAsync(Everything);
        var next = await _search.NextAsync();
        ui.RunAll();
        Assert.Empty(Shown(grid));

        next.Send(9);
        next.Finish();
        await Task.WhenAll(first, second);
        ui.RunAll();
        Assert.Equal([9L], Shown(grid));
        Assert.Equal(Done(1), grid.CountText);
    }

    [Fact]
    public async Task Two_quick_searches_end_with_the_last_one()
    {
        var host = await HostAsync();
        var grid = await GridAsync();

        var first = grid.RunAsync(Everything);
        var second = grid.RunAsync(Everything);
        var third = grid.RunAsync(Everything with { View = LibraryView.Trash });
        FakeStream stream;
        do
        {
            stream = await _search.NextAsync();
            if (stream.Request.View != LibraryView.Trash) continue;
            stream.Send(4, 5);
            stream.Finish();
        }
        while (stream.Request.View != LibraryView.Trash);
        await Task.WhenAll(first, second, third);

        Assert.Equal([4L, 5L], Shown(grid));
        Assert.Equal(Done(2), grid.CountText);
        Assert.Equal(0, host.Maintenance.ActiveSearches);
    }

    [Fact]
    public async Task Count_text_while_streaming_and_done()
    {
        var grid = await GridAsync();

        var run = grid.RunAsync(Everything);
        Assert.Equal(Streaming(0), grid.CountText);
        var stream = await _search.NextAsync();
        stream.Send(Ids(1, 1_234));
        await UntilAsync(() => grid.CountText == Streaming(1_234), "the streaming count");
        stream.Finish();
        await run;

        Assert.Equal(Done(1_234), grid.CountText);
        Assert.EndsWith("…", Streaming(1_234));
    }

    [Fact]
    public async Task Search_hooks_bracket_stream()
    {
        var host = await HostAsync();
        var grid = await GridAsync();

        var run = grid.RunAsync(Everything);
        var stream = await _search.NextAsync();
        Assert.Equal(1, host.Maintenance.ActiveSearches);
        stream.Finish();
        await run;
        Assert.Equal(0, host.Maintenance.ActiveSearches);

        var cancelled = grid.RunAsync(Everything);
        await _search.NextAsync();
        await grid.CloseAsync();
        await cancelled;
        Assert.Equal(0, host.Maintenance.ActiveSearches);
    }

    [Fact]
    public async Task Search_failure_shows_message()
    {
        var host = await HostAsync();
        var grid = await GridAsync();
        var failures = new List<string>();
        grid.Failed += failures.Add;

        var run = grid.RunAsync(Everything);
        var stream = await _search.NextAsync();
        stream.Send(1, 2, 3);
        await UntilAsync(() => grid.Items.Count == 3);
        stream.Fail(new InvalidOperationException("boom"));
        await run;

        Assert.Equal(["boom"], failures);
        Assert.Empty(Shown(grid));
        Assert.Equal(Done(0), grid.CountText);
        Assert.Equal(0, host.Maintenance.ActiveSearches);
    }

    [Fact]
    public async Task A_broken_database_fails_the_search_without_crashing()
    {
        var host = await HostAsync();
        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "ALTER TABLE files RENAME TO gone";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        var grid = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, _fixture.Tmp.Path));
        var failures = new List<string>();
        grid.Failed += failures.Add;

        await grid.RunAsync(Everything);

        Assert.Contains("files", Assert.Single(failures));
        Assert.Empty(grid.Items);
    }

    [Fact]
    public async Task Deleted_notices_are_passed_on()
    {
        var grid = await GridAsync();
        _search.Notices = [new DeletedHashNotice(HashAlgoFilter.Md5, false, null)];
        var found = new List<IReadOnlyList<DeletedHashNotice>>();
        grid.DeletedFound += found.Add;

        var run = grid.RunAsync(Everything);
        (await _search.NextAsync()).Finish();
        await run;

        Assert.Equal(_search.Notices, Assert.Single(found));
    }

    [Fact]
    public async Task Close_cancels_and_awaits_the_stream_and_refuses_new_searches()
    {
        var host = await HostAsync();
        var ui = new QueuedUiDispatcher();
        var grid = await GridAsync(ui);
        var run = grid.RunAsync(Everything);
        var stream = await _search.NextAsync();
        stream.Send(1);

        await grid.CloseAsync();

        Assert.True(stream.Left.Task.IsCompleted);
        Assert.True(run.IsCompleted);
        Assert.Equal(0, host.Maintenance.ActiveSearches);
        ui.RunAll();
        Assert.Empty(grid.Items);
        await grid.RunAsync(Everything);
        Assert.Equal(0, host.Maintenance.ActiveSearches);
    }

    [AvaloniaFact]
    public async Task First_paint_starts_maintenance_once()
    {
        var delays = new List<TimeSpan>();
        var options = new HostOptions
        {
            Ffmpeg = _fixture.NoFfmpeg(),
            MaintenanceDelay = (span, ct) =>
            {
                lock (delays) delays.Add(span);
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            },
        };
        var host = await HostAsync(options);
        var page = new LibraryPageViewModel(host, Ui(AvaloniaUiDispatcher.Instance, _fixture.Tmp.Path));
        var grid = Assert.IsType<GridViewModel>(page.Grid);
        var raised = 0;
        grid.FirstPaint += () => raised++;

        grid.Painted();
        grid.Painted();

        Assert.Equal(1, raised);
        await UntilAsync(() => { lock (delays) return delays.Count > 0; }, "maintenance to start");
        lock (delays) Assert.Equal([MaintenanceRunner.StartDelay], delays);
        await page.CloseSearchAsync();
    }

    [AvaloniaFact]
    public async Task View_switch_searches()
    {
        var host = await HostAsync();
        await SeedAsync(host, 3);
        await SeedAsync(host, 2, "archived");
        await SeedAsync(host, 1, "trashed");
        var page = new LibraryPageViewModel(host, Ui(AvaloniaUiDispatcher.Instance, _fixture.Tmp.Path));
        var grid = Assert.IsType<GridViewModel>(page.Grid);
        var bar = Assert.IsType<SearchBarViewModel>(page.Search);
        await UntilAsync(() => page.StatusText == Done(3), "the inbox");

        page.SelectedView = page.NavItems[1];
        await UntilAsync(() => page.StatusText == Done(5), "all files");
        bar.Text = "size:1000";
        page.SelectedView = page.NavItems[2];
        await UntilAsync(() => page.StatusText == Done(1), "the trash");
        Assert.Equal("size:1000", bar.Text);
        Assert.Single(grid.Items);
        await page.CloseSearchAsync();
    }

    // On the UI thread, as the app runs the page: with posts run where they are made, a reading asked from a worker thread
    // could take the place of the typed search before its notice.
    [AvaloniaFact]
    public async Task The_page_shows_deleted_notices_and_failures_in_the_search_bar()
    {
        var host = await HostAsync();
        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT INTO known_hashes(algo, hash, status, first_seen) VALUES('md5', x'00112233445566778899aabbccddeeff', 'deleted', 0)";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        var page = new LibraryPageViewModel(host, Ui(AvaloniaUiDispatcher.Instance, _fixture.Tmp.Path));
        var bar = page.Search!;

        bar.Text = "md5:00112233445566778899aabbccddeeff";
        bar.SubmitNow();
        await UntilAsync(() => bar.DeletedMessages.Count == 1, "the notice");
        Assert.Equal(Strings.SearchDeleted, bar.DeletedMessages[0]);

        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "ALTER TABLE files RENAME TO gone";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        bar.Text = "";
        bar.SubmitNow();
        await UntilAsync(() => bar.Hint?.StartsWith(string.Format(Strings.SearchFailed, ""), StringComparison.Ordinal) == true, "the failure");
        Assert.False(page.IsEmpty);
        await page.CloseSearchAsync();
    }

    [Fact]
    public async Task A_reading_asked_while_a_new_search_still_streams_is_a_new_search_too()
    {
        var grid = await GridAsync();
        _search.Notices = [new DeletedHashNotice(HashAlgoFilter.Md5, false, null)];
        var found = 0;
        grid.DeletedFound += _ => found++;
        var failures = new List<string>();
        grid.Failed += failures.Add;
        var first = grid.RunAsync(Everything);
        var old = await _search.NextAsync();
        old.Send(1, 2);
        await UntilAsync(() => grid.Items.Count == 2);

        var second = grid.RefreshAsync();   // an Undo
        var next = await _search.NextAsync();
        next.Send(1);
        next.Fail(new InvalidOperationException("boom"));
        await Task.WhenAll(first, second);

        Assert.Empty(grid.Items);           // the partial list does not count as the result
        Assert.False(grid.FoundNothing);
        Assert.Equal(["boom"], failures);
        Assert.Equal(2, found);             // the deleted-file lines are asked for again
    }

    [Avalonia.Headless.XUnit.AvaloniaFact]
    public async Task A_new_search_drops_the_selection_and_appending_brings_none_back()
    {
        var ui = new QueuedUiDispatcher();
        var grid = await GridAsync(ui);
        grid.Selection.Source = grid.Items;
        var first = grid.RunAsync(Everything);
        var stream = await _search.NextAsync();
        stream.Send(1, 2, 3);
        stream.Finish();
        await first;
        ui.RunAll();
        grid.Selection.SelectRange(0, 1);
        Assert.Equal([1L, 2], grid.SelectedIds());

        var second = grid.RunAsync(Everything);
        stream = await _search.NextAsync();
        Assert.Equal(0, grid.Selection.Count);
        stream.Send(1, 2);
        stream.Send(3, 4);
        stream.Finish();
        await second;
        ui.RunAll();

        Assert.Equal(4, grid.Items.Count);
        Assert.Equal(0, grid.Selection.Count);
        Assert.Empty(grid.SelectedIds());
    }

    /// <summary>The real engine, held after its first chunk until the reader gives up.</summary>
    private sealed class HeldSearch(ISearchEngine real) : ISearchEngine
    {
        public TaskCompletionSource Holding { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var chunk in real.StreamIdsAsync(request, ct))
            {
                yield return chunk;
                Holding.TrySetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            }
        }

        public Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct) =>
            real.DeletedHashesAsync(query, ct);
    }

    [Fact]
    public async Task Close_ends_a_real_stream_that_is_in_the_middle()
    {
        var host = await HostAsync();
        await SeedAsync(host, 2_000);
        var search = new HeldSearch(host.Search);
        var grid = new GridViewModel(host, Ui(ImmediateUiDispatcher.Instance, _fixture.Tmp.Path), search);
        var run = grid.RunAsync(Everything);
        await search.Holding.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.False(run.IsCompleted);

        await grid.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(run.IsCompleted);
        Assert.Equal(0, host.Maintenance.ActiveSearches);
    }

    /// <summary>Counts what was posted to a queued dispatcher.</summary>
    private sealed class CountingQueue(QueuedUiDispatcher inner) : IUiDispatcher
    {
        private int _posts;

        public int Posts => Volatile.Read(ref _posts);

        public void Post(Action action)
        {
            inner.Post(action);
            Interlocked.Increment(ref _posts);
        }
    }
}
