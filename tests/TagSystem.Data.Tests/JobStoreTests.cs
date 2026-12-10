using TagSystem.Core.Jobs;
using TagSystem.Data.Repositories;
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
}
