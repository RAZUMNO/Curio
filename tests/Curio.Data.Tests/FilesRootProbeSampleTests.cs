using Curio.Core.Time;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>
/// Which rows the files-folder probe looks for. It runs at every open, before the first paint, so it reads only the rows
/// it takes: on 500,000 files a scan of the table costs seconds (M1b benchmark).
/// </summary>
public sealed class FilesRootProbeSampleTests : IAsyncLifetime
{
    private readonly TempDir _tmp = new();
    private LibrarySession _session = null!;

    public async ValueTask InitializeAsync() =>
        _session = await LibrarySession.CreateAsync(_tmp.File("lib"), SystemClock.Instance, new FileStore());

    public async ValueTask DisposeAsync()
    {
        await _session.DisposeAsync();
        _tmp.Dispose();
    }

    private List<long> Sample(bool includeReported = false)
    {
        using var c = _session.Db.OpenReader();
        var shas = FilesRootProbe.Sample(c, includeReported).Select(s => s.Sha.ToHex()).ToList();
        return
        [
            .. shas.Select(hex =>
            {
                using var cmd = c.Cmd("SELECT id FROM files WHERE sha256 = $s").P("$s", Convert.FromHexString(hex));
                return (long)cmd.ExecuteScalar()!;
            }),
        ];
    }

    private void Run(string sql) => _session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        return cmd.ExecuteNonQuery();
    }).GetAwaiter().GetResult();

    [Fact]
    public void A_small_library_is_sampled_across_all_its_rows()
    {
        var ids = SearchSeed.InsertMany(_session.Db, 20, (_, _) => { });

        Assert.Equal(Enumerable.Range(0, 16).Select(i => ids[i * 20 / 16]), Sample());
    }

    [Fact]
    public void A_large_library_is_sampled_across_its_ids()
    {
        var ids = SearchSeed.InsertMany(_session.Db, 1_600, (_, _) => { });

        var sample = Sample();

        Assert.Equal(Enumerable.Range(0, 16).Select(i => ids[i * 100]), sample);
    }

    // Purged files leave holes in the ids: the sample still has its sixteen rows.
    [Fact]
    public void Holes_in_the_ids_do_not_shrink_the_sample()
    {
        var ids = SearchSeed.InsertMany(_session.Db, 1_000, (_, _) => { });
        Run($"DELETE FROM files WHERE id > {ids[39]} AND id < {ids[999]}");

        var sample = Sample();

        Assert.Equal(16, sample.Distinct().Count());
        Assert.Contains(ids[999], sample);
    }

    [Fact]
    public void Linked_files_and_files_already_reported_are_not_sampled()
    {
        var ids = SearchSeed.InsertMany(_session.Db, 40, (f, i) => f.Storage = i % 2 == 0 ? "linked" : "store");
        Run($"INSERT INTO findings(kind, file_id, found_at) VALUES('{LibraryCheck.Missing}', {ids[1]}, 0), ('{LibraryCheck.HashMismatch}', {ids[3]}, 0)");

        var stored = ids.Where((_, i) => i % 2 == 1).ToList();
        Assert.Equal(Enumerable.Range(0, 16).Select(i => stored[2 + i * 18 / 16]), Sample());
        Assert.Equal(Enumerable.Range(0, 16).Select(i => stored[i * 20 / 16]), Sample(includeReported: true));
    }

    [Fact]
    public void The_sample_is_sought_not_scanned()
    {
        SearchSeed.InsertMany(_session.Db, 100, (_, _) => { });
        using var c = _session.Db.OpenReader();
        using var cmd = c.Cmd("EXPLAIN QUERY PLAN " + FilesRootProbe.SampleSql)
            .P("$from", 1).P("$all", 0).P("$missing", LibraryCheck.Missing).P("$mismatch", LibraryCheck.HashMismatch).P("$limit", 1);
        var plan = new List<string>();
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) plan.Add(r.GetString(3));
        }

        Assert.Contains("SEARCH files USING INTEGER PRIMARY KEY (rowid>?)", plan);
        Assert.DoesNotContain(plan, l => l.Contains("TEMP B-TREE", StringComparison.Ordinal) || l.StartsWith("SCAN", StringComparison.Ordinal));
    }
}
