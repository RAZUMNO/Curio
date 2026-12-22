using Curio.Core.Jobs;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Library;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class JobStoreTests
{
    [Fact]
    public async Task Finished_jobs_of_no_batch_go_with_the_failed_ones()
    {
        using var tmp = new TempDir();
        await using var session = await Library.LibrarySession.CreateAsync(tmp.File("lib"), new FakeClock(1_000), new Curio.Media.Files.FileStore());
        var store = new JobStore(session.Db, session.Clock);
        var failed = await store.AddAsync("preview_loop", "a", 0, null);
        var inBatch = await store.AddAsync("preview_loop", "b", 0, 7);
        var queued = await store.AddAsync("preview_loop", "c", 0, null);
        foreach (var id in new[] { failed, inBatch })
        {
            await store.SetStateAsync(id, JobState.Running);
            await store.SetStateAsync(id, JobState.Failed, error: "boom");
        }

        await store.DeleteFinishedAsync("preview_loop");

        using var c = session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT id FROM jobs ORDER BY id";
        using var r = cmd.ExecuteReader();
        var left = new List<long>();
        while (r.Read()) left.Add(r.GetInt64(0));
        Assert.Equal([inBatch, queued], left);
    }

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
    public async Task Count_batch_counts_all_and_finished_jobs()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        var states = new[] { JobState.Done, JobState.Failed, JobState.Cancelled, JobState.Running, JobState.Queued };
        foreach (var state in states) await store.SetStateAsync(await store.AddAsync("import", "{}", 0, 7), state);
        await store.AddAsync("import", "{}", 0, 8);

        Assert.Equal((5, 3), await store.CountBatchAsync(7));
        Assert.Equal((1, 0), await store.CountBatchAsync(8));
        Assert.Equal((0, 0), await store.CountBatchAsync(9));
    }

    [Fact]
    public async Task Delete_batch_keeps_unfinished_jobs()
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
        var running = await store.AddAsync("import", "{}", 0, 7);
        await store.SetStateAsync(running, JobState.Running);
        var otherBatch = await store.AddAsync("import", "{}", 0, 8);
        await store.SetStateAsync(otherBatch, JobState.Done, outcome: "imported");
        var noBatch = await store.AddAsync("import", "{}", 0, null);
        await store.SetStateAsync(noBatch, JobState.Failed, error: "boom");

        await store.DeleteBatchAsync(7);

        Assert.Equal(new[] { queued, running, otherBatch, noBatch }, ReadJobs(s).Keys.Order());
    }

    [Fact]
    public async Task Batch_ids_increase_and_survive_reopen_and_deletion()
    {
        using var tmp = new TempDir();
        long first, second;
        await using (var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore()))
        {
            var store = new JobStore(s.Db, s.Clock);
            first = await store.NextBatchIdAsync();
            second = await store.NextBatchIdAsync();
            var job = await store.AddAsync("import", "{}", 0, second);
            await store.SetStateAsync(job, JobState.Done, outcome: "Imported");
            await store.DeleteBatchAsync(second);
            Assert.Empty(ReadJobs(s));
        }

        Assert.Equal(1, first);
        Assert.Equal(2, second);
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(6), new FileStore());
        Assert.Equal(3, await new JobStore(again.Db, again.Clock).NextBatchIdAsync());   // never reused, though no job names 2 now
    }

    [Fact]
    public async Task Batch_ids_start_above_any_batch_in_the_jobs()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        await store.AddAsync("import", "{}", 0, 40);   // e.g. a batch id an M1a build chose

        Assert.Equal(41, await store.NextBatchIdAsync());
        Assert.Equal(42, await store.NextBatchIdAsync());
    }

    [Fact]
    public async Task Concurrent_batch_ids_are_unique()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);

        var ids = await Task.WhenAll(Enumerable.Range(0, 64).Select(_ => Task.Run(store.NextBatchIdAsync, TestContext.Current.CancellationToken)));

        Assert.Equal(Enumerable.Range(1, 64).Select(i => (long)i), ids.Order());
    }

    [Fact]
    public async Task List_batch_and_open_batches()
    {
        using var tmp = new TempDir();
        await using var s = await LibrarySession.CreateAsync(tmp.Path, new FakeClock(5), new FileStore());
        var store = new JobStore(s.Db, s.Clock);
        var a1 = await store.AddAsync("import", "{\"n\":1}", 0, 5);
        await store.AddAsync("import", "{}", 0, 3);
        var a2 = await store.AddAsync("import", "{\"n\":2}", 0, 5);
        await store.SetStateAsync(a2, JobState.Done, outcome: "Imported");
        await store.AddAsync("import", "{}", 0, null);
        var gone = await store.AddAsync("import", "{}", 0, 9);
        await store.SetStateAsync(gone, JobState.Done, outcome: "Imported");
        await store.DeleteBatchAsync(9);

        var batch = await store.ListBatchAsync(5);

        Assert.Equal([a1, a2], batch.Select(j => j.Id));
        Assert.Equal(new JobRecord(a2, "import", "{\"n\":2}", JobState.Done, "Imported", 0, 0, null, 5), batch[1]);
        Assert.Empty(await store.ListBatchAsync(9));
        Assert.Equal([3L, 5L], await store.ListOpenBatchIdsAsync());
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
