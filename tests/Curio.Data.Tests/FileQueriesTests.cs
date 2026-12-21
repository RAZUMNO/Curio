using Curio.Core.Import;
using Curio.Data.Library;
using Curio.Data.Queries;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public sealed class FileQueriesTests : IAsyncDisposable
{
    private readonly TempDir _tmp = new();
    private LibrarySession? _session;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<LibrarySession> SessionAsync(int rows)
    {
        _session = await LibrarySession.CreateAsync(Path.Combine(_tmp.Path, "lib"), Curio.Core.Time.SystemClock.Instance, new FileStore());
        await _session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("""
                WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < $count)
                INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, duration_ms, frame_count, status, decode_state,
                                  imported_at, modified_at, disk_mtime)
                SELECT randomblob(32), 'store', 'png', randomblob(16), 1000, 'image/png', i, i + 1, NULL, 1, 'inbox', 'ok', i, i, i FROM n
                """, tx).P("$count", rows);
            return cmd.ExecuteNonQuery();
        }, Ct);
        return _session;
    }

    public async ValueTask DisposeAsync()
    {
        if (_session is not null) await _session.DisposeAsync();
        _tmp.Dispose();
    }

    [Fact]
    public async Task Returns_rows_in_requested_order()
    {
        var s = await SessionAsync(5);

        var tiles = await FileQueries.GetTilesAsync(s.Db, [4, 1, 5], Ct);

        Assert.Equal([4L, 1L, 5L], tiles.Select(t => t.Id));
        var first = tiles[0];
        Assert.Equal(("image/png", "png", 4, 5, (long?)null, 1, DecodeState.Ok, "inbox"),
            (first.Mime, first.Ext, first.Width!.Value, first.Height!.Value, first.DurationMs, first.FrameCount!.Value, first.State, first.Status));
    }

    [Fact]
    public async Task Skips_missing_ids()
    {
        var s = await SessionAsync(3);

        var tiles = await FileQueries.GetTilesAsync(s.Db, [9, 2, 100, 3], Ct);

        Assert.Equal([2L, 3L], tiles.Select(t => t.Id));
        Assert.Empty(await FileQueries.GetTilesAsync(s.Db, [], Ct));
    }

    [Fact]
    public async Task Chunks_over_500_ids()
    {
        var s = await SessionAsync(1_201);
        long[] ids = [.. Enumerable.Range(1, 1_201).Select(i => (long)i).Reverse()];

        var tiles = await FileQueries.GetTilesAsync(s.Db, ids, Ct);

        Assert.Equal(ids, tiles.Select(t => t.Id));
    }
}
