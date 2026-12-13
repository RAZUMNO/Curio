using TagSystem.Core.Jobs;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;
using TagSystem.Data.Library;
using TagSystem.Media.Files;

namespace TagSystem.Data.Tests;

public class JobStoreTests
{
    [Fact]
    public async Task Persists_unfinished_jobs()
    {
        using var tmp = new TempDir();
        long id;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore()))
        {
            var store = new JobStore(s.Db, s.Clock);
            id = await store.AddAsync("import", "{}", 1, 42);
            await store.SetStateAsync(id, JobState.Running);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(6), new FileStore());
        var jobs = await new JobStore(again.Db, again.Clock).LoadUnfinishedAsync();
        var job = Assert.Single(jobs);
        Assert.Equal(id, job.Id);
        Assert.Equal(JobState.Running, job.State);
        Assert.Equal(42, job.BatchId);
        Assert.Equal(1, job.Attempts);
    }

    [Fact]
    public async Task AddMany_commits_a_thousand_jobs_per_transaction()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        var payloads = Enumerable.Range(0, 2500).Select(i => $"{{\"n\":{i}}}").ToList();
        var ids = await store.AddManyAsync("import", payloads, 1, 7);
        Assert.Equal(3, store.TransactionsForTests);
        Assert.Equal(2500, ids.Count);
        Assert.True(ids.Zip(ids.Skip(1)).All(p => p.First < p.Second));
        var jobs = await store.LoadUnfinishedAsync();
        Assert.Equal(payloads, jobs.OrderBy(j => j.Id).Select(j => j.Payload));
        Assert.All(jobs, j => Assert.Equal(7, j.BatchId));
    }

    [Fact]
    public async Task Finished_states_round_trip_with_outcome_error_and_attempts()
    {
        using var tmp = new TempDir();
        long done, failed, cancelled, retried;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore()))
        {
            var store = new JobStore(s.Db, s.Clock);
            done = await store.AddAsync("import", "{}", 0, null);
            await store.SetStateAsync(done, JobState.Running);
            await store.SetStateAsync(done, JobState.Done, outcome: "imported");
            failed = await store.AddAsync("import", "{}", 0, null);
            await store.SetStateAsync(failed, JobState.Running);
            await store.SetStateAsync(failed, JobState.Failed, error: "boom");
            cancelled = await store.AddAsync("import", "{}", 0, null);
            await store.SetStateAsync(cancelled, JobState.Cancelled);
            retried = await store.AddAsync("import", "{}", 0, null);
            await store.SetStateAsync(retried, JobState.Running);
            await store.SetStateAsync(retried, JobState.Queued, error: "disk_full");
            await store.SetStateAsync(retried, JobState.Running);
            await store.SetStateAsync(retried, JobState.Done, outcome: "imported");
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(6), new FileStore());
        var rows = ReadJobs(again);
        Assert.Equal(("done", "imported", (string?)null, 1L), rows[done]);
        Assert.Equal(("failed", (string?)null, "boom", 1L), rows[failed]);
        Assert.Equal(("cancelled", (string?)null, (string?)null, 0L), rows[cancelled]);
        Assert.Equal(("done", "imported", (string?)null, 2L), rows[retried]);   // a later state clears the earlier error
        Assert.Empty(await new JobStore(again.Db, again.Clock).LoadUnfinishedAsync());
    }

    [Fact]
    public async Task DeleteBatch_removes_only_the_batchs_done_jobs()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        var done = await store.AddAsync("import", "{}", 0, 7);
        await store.SetStateAsync(done, JobState.Done, outcome: "imported");
        var failed = await store.AddAsync("import", "{}", 0, 7);
        await store.SetStateAsync(failed, JobState.Failed, error: "boom");
        var cancelled = await store.AddAsync("import", "{}", 0, 7);
        await store.SetStateAsync(cancelled, JobState.Cancelled);
        var queued = await store.AddAsync("import", "{}", 0, 7);
        var otherBatch = await store.AddAsync("import", "{}", 0, 8);
        await store.SetStateAsync(otherBatch, JobState.Done, outcome: "imported");

        await store.DeleteBatchAsync(7);

        Assert.Equal(new[] { failed, cancelled, queued, otherBatch }, ReadJobs(s).Keys.Order());
    }

    /// <summary>Every store call disposes its commands, so the library closes even while the finalizer thread lags (see <see cref="TempDir"/>).</summary>
    [Fact]
    public async Task The_library_closes_with_no_statement_of_the_store_left_open()
    {
        using var tmp = new TempDir();
        var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        await TempDir.AssertClosesWithFinalizersHeldAsync(tmp.Path,
            use: async () =>
            {
                var id = await store.AddAsync("import", "{}", 0, 7);
                await store.AddManyAsync("import", ["{}", "{}"], 0, 7);
                await store.SetStateAsync(id, JobState.Done, outcome: "imported");
                await store.DeleteBatchAsync(7);
                Assert.Equal(2, (await store.LoadUnfinishedAsync()).Count);
            },
            close: () => s.DisposeAsync().AsTask());
    }

    private static Dictionary<long, (string State, string? Outcome, string? Error, long Attempts)> ReadJobs(LibrarySession s)
    {
        var rows = new Dictionary<long, (string, string?, string?, long)>();
        using var c = s.Db.OpenReader();
        using var cmd = c.Cmd("SELECT id,state,outcome,last_error,attempts FROM jobs");
        using var r = cmd.ExecuteReader();
        while (r.Read()) rows[r.GetInt64(0)] = (r.GetString(1), r.GetStringOrNull(2), r.GetStringOrNull(3), r.GetInt64(4));
        return rows;
    }
}
