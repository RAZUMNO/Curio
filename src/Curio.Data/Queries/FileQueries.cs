using System.Globalization;
using System.Text;
using Curio.Core.Import;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Queries;

/// <summary>What a grid tile shows of a file.</summary>
public sealed record TileInfo(long Id, string Mime, string Ext, int? Width, int? Height, long? DurationMs, int? FrameCount, DecodeState State, string Status);

/// <summary>Read queries of the UI over the library's files.</summary>
public static class FileQueries
{
    /// <summary>Ids per statement.</summary>
    private const int Chunk = 500;

    /// <summary>Whether the library holds any file, whatever its status. Runs on a worker thread.</summary>
    public static Task<bool> AnyAsync(SqliteDatabase db, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT EXISTS(SELECT 1 FROM files)";
            return cmd.ExecuteScalar() is long and not 0;
        }, ct);
    }

    /// <summary>
    /// The tile information of <paramref name="ids"/>, in the order asked, without the ids that no longer exist: one
    /// statement per 500 ids. Runs on a worker thread.
    /// </summary>
    public static Task<IReadOnlyList<TileInfo>> GetTilesAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return Task.Run(() => Read(db, ids, ct), ct);
    }

    private static IReadOnlyList<TileInfo> Read(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)
    {
        var found = new Dictionary<long, TileInfo>(ids.Count);
        if (ids.Count > 0)
        {
            using var c = db.OpenReader();
            for (var start = 0; start < ids.Count; start += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                var count = Math.Min(Chunk, ids.Count - start);
                var sql = new StringBuilder("SELECT id, mime, ext, width, height, duration_ms, frame_count, decode_state, status FROM files WHERE id IN (");
                for (var i = 0; i < count; i++) sql.Append(i == 0 ? "$p" : ",$p").Append(i.ToString(CultureInfo.InvariantCulture));
                using var cmd = c.Cmd(sql.Append(')').ToString());
                for (var i = 0; i < count; i++) cmd.P("$p" + i.ToString(CultureInfo.InvariantCulture), ids[start + i]);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    found[id] = new TileInfo(id, r.GetString(1), r.GetString(2), (int?)r.GetInt64OrNull(3), (int?)r.GetInt64OrNull(4),
                        r.GetInt64OrNull(5), (int?)r.GetInt64OrNull(6), FilesRepository.DecodeStateFromDb(r.GetString(7)), r.GetString(8));
                }
            }
        }

        var tiles = new List<TileInfo>(found.Count);
        foreach (var id in ids)
        {
            if (found.TryGetValue(id, out var tile)) tiles.Add(tile);
        }

        return tiles;
    }
}
