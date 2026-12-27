using System.Diagnostics;
using Curio.Data.Sql;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// What the writer's update hook (<see cref="WriteQueue.CountedRowsWritten"/>) costs a large write of rows it does not
/// count (docs/benchmarks/md-look.md): one statement that updates 100,000 tags.
/// </summary>
[Trait("Category", "Performance")]
public class WriteHookBenchmark(ITestOutputHelper output)
{
    private const int Runs = 9;

    [Fact]
    public async Task Updating_100_000_tags()
    {
        await using var lib = await FolderLib.NewAsync();
        lib.Execute("""
            WITH RECURSIVE r(n) AS (SELECT 1 UNION ALL SELECT n + 1 FROM r WHERE n < 100000)
            INSERT INTO tags(group_id, name, sort_key, display, created_at)
            SELECT (SELECT min(id) FROM tag_groups), 't' || n, 't' || n, 't' || n, 0 FROM r
            """);
        var ms = new List<double>();
        long bytes = 0;
        for (var i = 0; i <= Runs; i++)
        {
            var (took, allocated) = await lib.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.Cmd("UPDATE tags SET match_count = match_count + 1", tx);
                cmd.Prepare();
                var before = GC.GetAllocatedBytesForCurrentThread();
                var sw = Stopwatch.StartNew();
                cmd.ExecuteNonQuery();
                return (sw.Elapsed.TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - before);
            }, TestContext.Current.CancellationToken);
            if (i == 0) continue;   // warm
            ms.Add(took);
            bytes = allocated;
        }

        var (median, worst) = Measure.Summary(ms);
        output.WriteLine($"100,000 tags updated: median {Measure.Format(median)} ms, worst {Measure.Format(worst)} ms, {bytes} bytes allocated");
    }
}
