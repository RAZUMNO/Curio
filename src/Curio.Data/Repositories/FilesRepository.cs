using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Sql;

namespace Curio.Data.Repositories;

/// <summary>
/// A file to store. <paramref name="ReanalysisDue"/>: its analysis should be done again later (it found no render capacity
/// free, <see cref="ImageAnalysis.Busy"/>), so the commit that stores it also sets the library's
/// <see cref="Curio.Data.Library.SettingsRepository.ReanalysisDueKey"/> (plan Task 6b). Not kept in Import review.
/// A file made from an analysis is built with <see cref="FromAnalysis"/>, which carries the Busy bit over, so no path that
/// stores an analysis can leave it behind.
/// </summary>
public sealed record NewFile(Hash256 Sha256, Md5Hash Md5, string Ext, long Size, string Mime, int? Width, int? Height,
    long? DurationMs, int? FrameCount, bool? HasAudio, ulong? PHash, Hash256? PixelHash, string? PixelHashDecoder,
    DecodeState DecodeState, long DiskMtime, int? MotwZone, bool ReanalysisDue = false)
{
    /// <summary>The file to store for these bytes and their analysis: its columns, and <see cref="ReanalysisDue"/> when the analysis was Busy.</summary>
    public static NewFile FromAnalysis(Hash256 sha256, Md5Hash md5, string ext, long size, string mime, ImageAnalysis a, long diskMtime, int? motwZone) =>
        new(sha256, md5, ext, size, mime, a.Width, a.Height, a.DurationMs, a.FrameCount, a.HasAudio, a.PHash, a.PixelHash,
            a.PixelHashDecoder, a.State, diskMtime, motwZone, ReanalysisDue: a.Busy);
}

public sealed record FileRow(long Id, Hash256 Sha256, string Ext, long Size, string Status, string? RestoreStatus, long? TrashedAt,
    long DiskMtime, Hash256? PixelHash, string? PixelHashDecoder, ulong? PHash);

/// <summary>What a file's thumbnails are made from (<c>ThumbnailService</c>).</summary>
public sealed record ThumbSource(Hash256 Sha256, string Ext, string Mime, string Status, DecodeState DecodeState, long? ThumbTimeMs,
    int? FrameCount = null, long? DurationMs = null);

public static class FilesRepository
{
    private const string Columns = "id, sha256, ext, size, status, restore_status, trashed_at, disk_mtime, pixel_hash, pixel_hash_decoder, phash";

    public static string ToDb(DecodeState s) => s switch
    {
        DecodeState.Ok => "ok",
        DecodeState.Unsupported => "unsupported",
        DecodeState.Quarantined => "quarantined",
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Unknown decode state."),
    };

    public static DecodeState DecodeStateFromDb(string s) => s switch
    {
        "ok" => DecodeState.Ok,
        "unsupported" => DecodeState.Unsupported,
        "quarantined" => DecodeState.Quarantined,
        _ => throw new InvalidDataException($"Unknown decode_state '{s}' in the library database."),
    };

    public static long Insert(SqliteConnection c, SqliteTransaction? tx, NewFile f, long nowMs)
    {
        using var cmd = c.Cmd("""
            INSERT INTO files(sha256, storage, ext, md5, size, mime, width, height, duration_ms, frame_count, has_audio,
                              phash, pixel_hash, pixel_hash_decoder, status, decode_state, imported_at, modified_at, disk_mtime, motw_zone)
            VALUES($sha, 'store', $ext, $md5, $size, $mime, $w, $h, $dur, $fc, $audio,
                   $ph, $px, $pxd, 'inbox', $ds, $now, $now, $mt, $motw)
            RETURNING id
            """, tx)
            .P("$sha", f.Sha256.ToArray()).P("$ext", f.Ext).P("$md5", f.Md5.ToArray()).P("$size", f.Size).P("$mime", f.Mime)
            .P("$w", f.Width).P("$h", f.Height).P("$dur", f.DurationMs).P("$fc", f.FrameCount)
            .P("$audio", f.HasAudio is null ? null : f.HasAudio.Value ? 1 : 0)
            .P("$ph", f.PHash is null ? null : unchecked((long)f.PHash.Value))
            .P("$px", f.PixelHash?.ToArray()).P("$pxd", f.PixelHashDecoder).P("$ds", ToDb(f.DecodeState))
            .P("$now", nowMs).P("$mt", f.DiskMtime).P("$motw", f.MotwZone);
        return (long)cmd.ExecuteScalar()!;
    }

    public static FileRow? GetById(SqliteConnection c, SqliteTransaction? tx, long id) =>
        Many(c.Cmd($"SELECT {Columns} FROM files WHERE id=$id", tx).P("$id", id)).FirstOrDefault();

    public static ThumbSource? GetThumbSource(SqliteConnection c, SqliteTransaction? tx, long id)
    {
        using var cmd = c.Cmd("SELECT sha256, ext, mime, status, decode_state, thumb_time_ms, frame_count, duration_ms FROM files WHERE id=$id", tx).P("$id", id);
        using var r = cmd.ExecuteReader();
        return r.Read()
            ? new ThumbSource(Hash256.FromBytes(r.GetBlobOrNull(0)!), r.GetString(1), r.GetString(2), r.GetString(3), DecodeStateFromDb(r.GetString(4)),
                r.GetInt64OrNull(5), r.IsDBNull(6) ? null : r.GetInt32(6), r.GetInt64OrNull(7))
            : null;
    }

    /// <summary>
    /// Stores the time the file's thumbnail shows (<c>thumb_time_ms</c>; null: automatic) and bumps <c>modified_at</c>. The
    /// stored thumbnails are the caller's (<c>ThumbnailService.ChooseThumbTimeAsync</c>).
    /// </summary>
    public static Task<int> SetThumbTimeAsync(SqliteDatabase db, long fileId, long? thumbTimeMs, long nowMs)
    {
        ArgumentNullException.ThrowIfNull(db);
        return db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("UPDATE files SET thumb_time_ms=$t, modified_at=$now WHERE id=$id", tx)
                .P("$t", thumbTimeMs).P("$now", nowMs).P("$id", fileId);
            return cmd.ExecuteNonQuery();
        });
    }

    public static FileRow? GetBySha(SqliteConnection c, SqliteTransaction? tx, Hash256 sha) =>
        Many(c.Cmd($"SELECT {Columns} FROM files WHERE sha256=$s AND storage='store'", tx).P("$s", sha.ToArray())).FirstOrDefault();

    /// <summary>Stored files whose SHA-256 starts with the byte <paramref name="shard"/>.</summary>
    public static IReadOnlyList<FileRow> ListShard(SqliteConnection c, SqliteTransaction? tx, byte shard)
    {
        var lo = new byte[Hash256.Size];
        lo[0] = shard;
        if (shard == 0xFF)
            return Many(c.Cmd($"SELECT {Columns} FROM files WHERE storage='store' AND sha256 >= $lo ORDER BY id", tx).P("$lo", lo));
        var hi = new byte[Hash256.Size];
        hi[0] = (byte)(shard + 1);
        return Many(c.Cmd($"SELECT {Columns} FROM files WHERE storage='store' AND sha256 >= $lo AND sha256 < $hi ORDER BY id", tx)
            .P("$lo", lo).P("$hi", hi));
    }

    /// <summary>
    /// Stores the analysis of a file stored <c>unsupported</c> that now reads (plan Task 6b): its size, duration, frame count,
    /// audio, pHash and pixel hash with its decoder, and <c>decode_state = 'ok'</c>. Only while the row is still
    /// <c>unsupported</c> with status <paramref name="status"/> (the file the analysis read); false when it is not, or gone.
    /// The hash rows are the caller's.
    /// </summary>
    public static bool SetAnalysis(SqliteConnection c, SqliteTransaction? tx, long id, string status, ImageAnalysis a)
    {
        ArgumentNullException.ThrowIfNull(a);
        if (a.State != DecodeState.Ok) throw new ArgumentException("Only an analysis that read the file is stored.", nameof(a));
        using var cmd = c.Cmd("""
            UPDATE files SET width=$w, height=$h, duration_ms=$dur, frame_count=$fc, has_audio=$audio, phash=$ph,
                             pixel_hash=$px, pixel_hash_decoder=$pxd, decode_state='ok'
             WHERE id=$id AND decode_state='unsupported' AND status=$status
            """, tx)
            .P("$w", a.Width).P("$h", a.Height).P("$dur", a.DurationMs).P("$fc", a.FrameCount)
            .P("$audio", a.HasAudio is null ? null : a.HasAudio.Value ? 1 : 0)
            .P("$ph", a.PHash is null ? null : unchecked((long)a.PHash.Value))
            .P("$px", a.PixelHash?.ToArray()).P("$pxd", a.PixelHash is null ? null : a.PixelHashDecoder)
            .P("$id", id).P("$status", status);
        return cmd.ExecuteNonQuery() == 1;
    }

    public static void UpdateDiskMtime(SqliteConnection c, SqliteTransaction? tx, long id, long mtime)
    {
        using var cmd = c.Cmd("UPDATE files SET disk_mtime=$m WHERE id=$id", tx).P("$m", mtime).P("$id", id);
        cmd.ExecuteNonQuery();
    }

    public static void SetStatus(SqliteConnection c, SqliteTransaction? tx, long id, string status, string? restoreStatus, long? trashedAt, long nowMs)
    {
        using var cmd = c.Cmd("UPDATE files SET status=$s, restore_status=$r, trashed_at=$t, modified_at=$now WHERE id=$id", tx)
            .P("$s", status).P("$r", restoreStatus).P("$t", trashedAt).P("$now", nowMs).P("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static List<FileRow> Many(SqliteCommand cmd)
    {
        using (cmd)
        using (var r = cmd.ExecuteReader())
        {
            var list = new List<FileRow>();
            while (r.Read())
            {
                var px = r.GetBlobOrNull(8);
                var ph = r.GetInt64OrNull(10);
                list.Add(new FileRow(r.GetInt64(0), Hash256.FromBytes(r.GetBlobOrNull(1)!), r.GetString(2), r.GetInt64(3), r.GetString(4),
                    r.GetStringOrNull(5), r.GetInt64OrNull(6), r.GetInt64(7), px is null ? null : Hash256.FromBytes(px), r.GetStringOrNull(9),
                    ph is null ? null : unchecked((ulong)ph.Value)));
            }

            return list;
        }
    }
}
