using Curio.Core.Tags;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

/// <summary>Closing the service before the database: nothing of it is left writing.</summary>
public class TagServiceCloseTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TagRequest A = new(new TagRef("", "a"), "a");

    private sealed class Reports(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    [Fact]
    public async Task A_running_edit_is_cancelled_and_awaited_and_nothing_runs_after()
    {
        using var tmp = new TempDir();
        await using var session = await SearchTestKit.NewLibrary(tmp);
        var files = SearchSeed.InsertMany(session.Db, 12_000, (_, _) => { });
        var tags = await TagService.OpenAsync(session.Db, new TagIndex(session.Db), new FakeClock(1));
        Task? closing = null;

        var result = await tags.AddAsync(files, [A], new Reports(_ => closing ??= tags.DisposeAsync().AsTask()), Ct);

        Assert.True(result.Cancelled);
        Assert.Equal(5_000, result.Changed);
        await closing!.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        TagSeed.AssertCounts(session.Db);
        var after = await tags.AddAsync(files, [A], null, Ct);
        Assert.Equal((0, true), (after.Changed, after.Cancelled));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tags.EnsureTagAsync(A, Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tags.DeleteAsync([1], Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => result.Undo!.UndoAsync(null, Ct));
        await tags.DisposeAsync();   // a second close does nothing
    }

    [Fact]
    public async Task A_running_undo_is_finished_before_the_close_ends()
    {
        using var tmp = new TempDir();
        await using var session = await SearchTestKit.NewLibrary(tmp);
        var files = SearchSeed.InsertMany(session.Db, 12_000, (_, _) => { });
        var tags = await TagService.OpenAsync(session.Db, new TagIndex(session.Db), new FakeClock(1));
        var added = await tags.AddAsync(files, [A], null, Ct);
        Task? closing = null;
        var closedDuring = false;

        var undone = await added.Undo!.UndoAsync(new Reports(_ =>
        {
            closing ??= tags.DisposeAsync().AsTask();
            closedDuring |= closing.IsCompleted;
        }), Ct);
        await closing!.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.False(closedDuring);
        Assert.Equal(12_000, undone.Restored);
        TagSeed.AssertCounts(session.Db);
    }
}
