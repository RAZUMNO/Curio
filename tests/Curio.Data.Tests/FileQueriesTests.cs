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

    private Task<int> RunAsync(string sql) => _session!.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.Cmd(sql, tx);
        return cmd.ExecuteNonQuery();
    }, Ct);

    [Fact]
    public async Task GetTiles_returns_the_first_arrival_name()
    {
        var s = await SessionAsync(2);
        // The first to arrive, even when a later row was first seen earlier: as the export names a file.
        await RunAsync("""
            INSERT INTO file_names(file_id, name, source, first_seen) VALUES
              (1, 'first.png', 'import', 200), (1, 'second.png', 'download', 100), (2, 'other.gif', 'import', 1)
            """);

        var tiles = await FileQueries.GetTilesAsync(s.Db, [1, 2], Ct);

        Assert.Equal(["first.png", "other.gif"], tiles.Select(t => t.Name));
    }

    [Fact]
    public async Task A_file_without_names_has_none()
    {
        var s = await SessionAsync(1);

        Assert.Null(Assert.Single(await FileQueries.GetTilesAsync(s.Db, [1], Ct)).Name);
    }

    [Fact]
    public async Task Details_include_names_and_hashes()
    {
        var s = await SessionAsync(2);
        await RunAsync("UPDATE files SET has_audio = 0, duration_ms = 5000, decode_state = 'unsupported', status = 'archived', modified_at = 77 WHERE id = 2");
        await RunAsync("""
            INSERT INTO file_names(file_id, name, source, first_seen) VALUES
              (2, 'later.png', 'download', 300), (2, 'first.png', 'import', 100), (2, 'second.png', 'import', 200), (1, 'other.png', 'import', 1)
            """);
        await RunAsync("""
            INSERT INTO known_hashes(algo, hash, status, file_id, first_seen) VALUES
              ('pixel', x'CC', 'in_library', 2, 1), ('sha256', x'BB', 'same_pixels', 2, 2), ('sha256', x'AA', 'in_library', 2, 3),
              ('md5', x'DD', 'in_library', 2, 4), ('sha256', x'EE', 'in_library', 1, 5)
            """);

        var d = (await FileQueries.GetDetailsAsync(s.Db, 2, Ct))!;

        Assert.Equal((2L, "image/png", "png", 1000L, 2, 3, (long?)5000, 1, (bool?)false),
            (d.Id, d.Mime, d.Ext, d.Size, d.Width!.Value, d.Height!.Value, d.DurationMs, d.FrameCount!.Value, d.HasAudio));
        Assert.Equal((2L, 77L, "archived", DecodeState.Unsupported), (d.ImportedAt, d.ModifiedAt, d.Status, d.DecodeState));
        Assert.Equal([new FileName("first.png", "import", 100), new FileName("second.png", "import", 200), new FileName("later.png", "download", 300)], d.Names);
        Assert.Equal(
            [
                new FileHashRow("sha256", "aa", "in_library", false), new FileHashRow("sha256", "bb", "same_pixels", false),
                new FileHashRow("md5", "dd", "in_library", false), new FileHashRow("pixel", "cc", "in_library", false),
            ],
            d.KnownHashes);
    }

    [Fact]
    public async Task Details_include_replacement_rows()
    {
        var s = await SessionAsync(2);
        await RunAsync("""
            INSERT INTO known_hashes(algo, hash, status, file_id, replaced_by_file_id, first_seen) VALUES
              ('sha256', x'01', 'replaced', NULL, 2, 1), ('sha256', x'02', 'replaced', NULL, 1, 2)
            """);

        var d = (await FileQueries.GetDetailsAsync(s.Db, 2, Ct))!;

        Assert.Equal([new FileHashRow("sha256", "01", "replaced", true)], d.KnownHashes);
        Assert.Empty(d.Names);
    }

    [Fact]
    public async Task Missing_id_is_null()
    {
        var s = await SessionAsync(1);

        Assert.Null(await FileQueries.GetDetailsAsync(s.Db, 9, Ct));
    }

    [Fact]
    public async Task Total_size_sums_the_existing_ids_over_chunks()
    {
        var s = await SessionAsync(1_201);
        long[] ids = [.. Enumerable.Range(1, 1_300).Select(i => (long)i)];

        Assert.Equal(1_201_000, await FileQueries.GetTotalSizeAsync(s.Db, ids, Ct));
        Assert.Equal(0, await FileQueries.GetTotalSizeAsync(s.Db, [], Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => FileQueries.GetTotalSizeAsync(s.Db, ids, new CancellationToken(true)));
    }
}
