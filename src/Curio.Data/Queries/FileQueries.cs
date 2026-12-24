using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Curio.Core.Import;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Queries;

/// <summary>What a grid tile shows of a file. <paramref name="Name"/>: the first name it arrived under, with its ending.</summary>
public sealed record TileInfo(long Id, string Mime, string Ext, int? Width, int? Height, long? DurationMs, int? FrameCount, DecodeState State, string Status,
    string? Name = null);

/// <summary>A name the file arrived under.</summary>
public sealed record FileName(string Name, string Source, long FirstSeenMs);

/// <summary>A row of <c>known_hashes</c> about a file; <paramref name="IsReplacement"/>: the file replaced the bytes of this hash.</summary>
public sealed record FileHashRow(string Algo, string Hex, string Status, bool IsReplacement);

/// <summary>Everything the inspector shows of a file.</summary>
public sealed record FileDetails(long Id, string Mime, string Ext, long Size, int? Width, int? Height, long? DurationMs, int? FrameCount,
    bool? HasAudio, long ImportedAt, long ModifiedAt, string Status, DecodeState DecodeState, IReadOnlyList<FileName> Names,
    IReadOnlyList<FileHashRow> KnownHashes);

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

    /// <summary>
    /// One file's columns, its arrival names (oldest first) and the known hashes that name it, or null when there is no
    /// such file. Runs on a worker thread.
    /// </summary>
    public static Task<FileDetails?> GetDetailsAsync(SqliteDatabase db, long id, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run(() => ReadDetails(db, id, ct), ct);
    }

    /// <summary>
    /// The total size in bytes of <paramref name="ids"/> (ids that no longer exist count nothing): one statement per 500
    /// ids, cancellable between them. Runs on a worker thread.
    /// </summary>
    public static Task<long> GetTotalSizeAsync(SqliteDatabase db, IReadOnlyList<long> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(ids);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            var total = 0L;
            for (var start = 0; start < ids.Count; start += Chunk)
            {
                ct.ThrowIfCancellationRequested();
                using var cmd = InIds(c, "SELECT coalesce(sum(size), 0) FROM files WHERE id IN (", ids, start);
                total += (long)cmd.ExecuteScalar()!;
            }

            return total;
        }, ct);
    }

    // One chunk of ids, each bound as a parameter, after a statement that ends in "IN (".
    private static SqliteCommand InIds(SqliteConnection c, string select, IReadOnlyList<long> ids, int start)
    {
        var count = Math.Min(Chunk, ids.Count - start);
        var sql = new StringBuilder(select);
        for (var i = 0; i < count; i++) sql.Append(i == 0 ? "$p" : ",$p").Append(i.ToString(CultureInfo.InvariantCulture));
        var cmd = c.Cmd(sql.Append(')').ToString());
        for (var i = 0; i < count; i++) cmd.P("$p" + i.ToString(CultureInfo.InvariantCulture), ids[start + i]);
        return cmd;
    }

    private static FileDetails? ReadDetails(SqliteDatabase db, long id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var c = db.OpenReader();
        var names = new List<FileName>();
        var hashes = new List<FileHashRow>();
        using (var cmd = c.Cmd("SELECT name, source, first_seen FROM file_names WHERE file_id = $id ORDER BY first_seen, id").P("$id", id))
        {
            using var r = cmd.ExecuteReader();
            while (r.Read()) names.Add(new FileName(r.GetString(0), r.GetString(1), r.GetInt64(2)));
        }

        ct.ThrowIfCancellationRequested();
        // Two selects, each on its own partial index.
        using (var cmd = c.Cmd("""
            SELECT algo, hash, status, replacement FROM (
              SELECT algo, hash, status, 0 AS replacement FROM known_hashes WHERE file_id = $id
              UNION ALL
              SELECT algo, hash, status, 1 FROM known_hashes WHERE replaced_by_file_id = $id AND file_id IS NOT $id)
            ORDER BY replacement, CASE algo WHEN 'sha256' THEN 0 WHEN 'md5' THEN 1 ELSE 2 END,
                     CASE status WHEN 'in_library' THEN 0 ELSE 1 END, hash
            """).P("$id", id))
        {
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                hashes.Add(new FileHashRow(r.GetString(0), Convert.ToHexStringLower(r.GetBlobOrNull(1)!), r.GetString(2), r.GetInt64(3) == 1));
            }
        }

        using var file = c.Cmd("""
            SELECT mime, ext, size, width, height, duration_ms, frame_count, has_audio, imported_at, modified_at, status, decode_state
              FROM files WHERE id = $id
            """).P("$id", id);
        using var row = file.ExecuteReader();
        if (!row.Read()) return null;
        return new FileDetails(id, row.GetString(0), row.GetString(1), row.GetInt64(2), (int?)row.GetInt64OrNull(3), (int?)row.GetInt64OrNull(4),
            row.GetInt64OrNull(5), (int?)row.GetInt64OrNull(6), row.GetInt64OrNull(7) is { } audio ? audio != 0 : null,
            row.GetInt64(8), row.GetInt64(9), row.GetString(10), FilesRepository.DecodeStateFromDb(row.GetString(11)), names, hashes);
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
                using var cmd = InIds(c, """
                    SELECT id, mime, ext, width, height, duration_ms, frame_count, decode_state, status,
                           (SELECT name FROM file_names WHERE file_id = files.id ORDER BY id LIMIT 1)
                      FROM files WHERE id IN (
                    """, ids, start);
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    var id = r.GetInt64(0);
                    found[id] = new TileInfo(id, r.GetString(1), r.GetString(2), (int?)r.GetInt64OrNull(3), (int?)r.GetInt64OrNull(4),
                        r.GetInt64OrNull(5), (int?)r.GetInt64OrNull(6), FilesRepository.DecodeStateFromDb(r.GetString(7)), r.GetString(8),
                        r.IsDBNull(9) ? null : r.GetString(9));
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
