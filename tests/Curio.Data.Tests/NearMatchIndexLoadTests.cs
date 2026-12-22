using System.Diagnostics;
using Curio.Data.Import;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>M1a benchmark (docs/benchmarks/m1-library.md): near-match index load from the DB. Reports numbers; asserts no budget.</summary>
[Collection(Performance.BenchmarkCollection.Name)]
public class NearMatchIndexLoadTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_index_load_time_and_memory_at_500k()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var file = c.Cmd("""
                INSERT INTO files(sha256, ext, md5, size, mime, phash, status, decode_state, imported_at, modified_at, disk_mtime)
                VALUES($sha, 'jpg', $md5, 1, 'image/jpeg', $ph, 'inbox', 'ok', 1, 1, 1) RETURNING id
                """, tx);
            using var known = c.Cmd("""
                INSERT INTO known_hashes(algo, hash, status, file_id, phash, do_not_reimport, first_seen)
                VALUES('sha256', $sha, 'in_library', $id, $ph, 0, 1)
                """, tx);
            var rng = new Random(7);
            var sha = new byte[32];
            var md5 = new byte[16];
            for (var i = 0; i < 500_000; i++)
            {
                rng.NextBytes(sha);
                rng.NextBytes(md5);
                var ph = rng.NextInt64();
                file.Parameters.Clear();
                file.P("$sha", sha).P("$md5", md5).P("$ph", ph);
                var id = (long)file.ExecuteScalar()!;
                known.Parameters.Clear();
                known.P("$sha", sha).P("$id", id).P("$ph", ph);
                known.ExecuteNonQuery();
            }

            return 0;
        }, TestContext.Current.CancellationToken);

        var sw = Stopwatch.StartNew();
        await using var near = new NearMatchIndex(f.Session.Db, f.Session.Clock);
        using var index = await near.GetAsync();
        var ms = sw.ElapsedMilliseconds;
        var line = $"NearMatchIndex load: {index.Count} entries in {ms} ms, {index.ApproxBytes / 1048576.0:F1} MB";
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
        Assert.Equal(500_000, index.Count);
    }
}
