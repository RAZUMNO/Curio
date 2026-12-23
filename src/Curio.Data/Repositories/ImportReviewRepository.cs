using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Curio.Core.Folders;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Folders;
using Curio.Data.Sql;

namespace Curio.Data.Repositories;

/// <summary>
/// A newcomer held in Import review. The table keeps the decode state and the Mark-of-the-Web zone, so both round-trip
/// through <see cref="File"/>. It keeps no mtime (the stored file does not exist yet): <c>File.DiskMtime</c> is always 0
/// for a held item, and the consumer must set it when the file is stored.
/// </summary>
public sealed record ReviewItem(long Id, string Kind, string StagedName, NewFile File, string ArrivalName, string? SourcePath,
    long? MatchFileId, byte[]? MatchHash, int? Distance)
{
    /// <summary>The folders the file goes to when the hold ends with it in the library, each once.</summary>
    public IReadOnlyList<FolderTarget> FolderTargets { get; init; } = [];
}

public static class ImportReviewRepository
{
    private const string Columns = "id, kind, staged_name, sha256, md5, size, mime, ext, width, height, duration_ms, frame_count, has_audio, phash, pixel_hash, pixel_hash_decoder, arrival_name, source_path, match_file_id, match_hash, distance, motw_zone, decode_state, folder_target";

    public static long Add(SqliteConnection c, SqliteTransaction? tx, ReviewItem r, long nowMs)
    {
        var f = r.File;
        using var cmd = c.Cmd("""
            INSERT INTO import_review(kind, staged_name, sha256, md5, size, mime, ext, width, height, duration_ms, frame_count, has_audio,
                                      phash, pixel_hash, pixel_hash_decoder, arrival_name, source_path, match_file_id, match_hash, distance, motw_zone, decode_state, folder_target, created_at)
            VALUES($k, $sn, $sha, $md5, $size, $mime, $ext, $w, $h, $dur, $fc, $audio, $ph, $px, $pxd, $an, $sp, $mf, $mh, $d, $mz, $ds, $ft, $now)
            RETURNING id
            """, tx)
            .P("$k", r.Kind).P("$sn", r.StagedName).P("$sha", f.Sha256.ToArray()).P("$md5", f.Md5.ToArray()).P("$size", f.Size)
            .P("$mime", f.Mime).P("$ext", f.Ext).P("$w", f.Width).P("$h", f.Height).P("$dur", f.DurationMs).P("$fc", f.FrameCount)
            .P("$audio", f.HasAudio is null ? null : f.HasAudio.Value ? 1 : 0)
            .P("$ph", f.PHash is null ? null : unchecked((long)f.PHash.Value)).P("$px", f.PixelHash?.ToArray()).P("$pxd", f.PixelHashDecoder)
            .P("$an", r.ArrivalName).P("$sp", r.SourcePath).P("$mf", r.MatchFileId).P("$mh", r.MatchHash).P("$d", r.Distance)
            .P("$mz", f.MotwZone).P("$ds", FilesRepository.ToDb(f.DecodeState)).P("$ft", ToDb(r.FolderTargets)).P("$now", nowMs);
        return (long)cmd.ExecuteScalar()!;
    }

    /// <summary>The row, its folders as they are named now (<see cref="FolderRows.Resolve"/>).</summary>
    public static ReviewItem? Get(SqliteConnection c, SqliteTransaction? tx, long id) =>
        Now(c, tx, Read(c.Cmd($"SELECT {Columns} FROM import_review WHERE id=$id", tx).P("$id", id))).FirstOrDefault();

    /// <summary>Every row, as <see cref="Get"/> gives it.</summary>
    public static IReadOnlyList<ReviewItem> List(SqliteConnection c) =>
        Now(c, null, Read(c.Cmd($"SELECT {Columns} FROM import_review ORDER BY id")));

    private static List<ReviewItem> Now(SqliteConnection c, SqliteTransaction? tx, List<ReviewItem> items) =>
        [.. items.Select(i => i.FolderTargets.Count == 0
            ? i
            : i with { FolderTargets = [.. i.FolderTargets.Select(t => FolderRows.Resolve(c, tx, t))] })];

    /// <summary>
    /// Adds a place to the review row of this SHA-256, unless it names the same folders now as one that is there
    /// (<see cref="FolderRows.Resolve"/>; <see cref="FolderTarget.Since"/> alone does not make it another one). False when no
    /// row holds these bytes.
    /// </summary>
    public static bool AddFolderTarget(SqliteConnection c, SqliteTransaction? tx, byte[] sha256, FolderTarget target)
    {
        long id;
        IReadOnlyList<FolderTarget> targets;
        using (var cmd = c.Cmd("SELECT id, folder_target FROM import_review WHERE sha256=$sha ORDER BY id LIMIT 1", tx).P("$sha", sha256))
        using (var r = cmd.ExecuteReader())
        {
            if (!r.Read()) return false;
            (id, targets) = (r.GetInt64(0), Targets(r.GetInt64(0), r.GetStringOrNull(1)));
        }

        var added = FolderRows.Resolve(c, tx, target);
        if (targets.Any(t => SamePlace(FolderRows.Resolve(c, tx, t), added))) return true;
        using var update = c.Cmd("UPDATE import_review SET folder_target=$ft WHERE id=$id", tx).P("$ft", ToDb([.. targets, target])).P("$id", id);
        update.ExecuteNonQuery();
        return true;
    }

    private static bool SamePlace(FolderTarget a, FolderTarget b) =>
        a.ParentFolderId == b.ParentFolderId && a.Path.SequenceEqual(b.Path, StringComparer.Ordinal);

    public static void Delete(SqliteConnection c, SqliteTransaction? tx, long id)
    {
        using var cmd = c.Cmd("DELETE FROM import_review WHERE id=$id", tx).P("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The staged name of the review row holding this SHA-256, or null (uses <c>ix_import_review_sha</c>).</summary>
    public static string? HeldStagedName(SqliteConnection c, SqliteTransaction? tx, byte[] sha256) => Held(c, tx, sha256)?.StagedName;

    /// <summary>The staged name and kind of the review row holding this SHA-256, or null (uses <c>ix_import_review_sha</c>).</summary>
    public static (string StagedName, string Kind)? Held(SqliteConnection c, SqliteTransaction? tx, byte[] sha256)
    {
        using var cmd = c.Cmd("SELECT staged_name, kind FROM import_review WHERE sha256=$sha ORDER BY id LIMIT 1", tx).P("$sha", sha256);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetString(1)) : null;
    }

    public static IReadOnlySet<string> StagedNames(SqliteConnection c)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = c.Cmd("SELECT staged_name FROM import_review");
        using var r = cmd.ExecuteReader();
        while (r.Read()) set.Add(r.GetString(0));
        return set;
    }

    private static string? ToDb(IReadOnlyList<FolderTarget> targets) =>
        targets.Count == 0 ? null : JsonSerializer.Serialize([.. targets], JobJson.Default.ListFolderTarget);

    // Text that cannot be read costs the places, never the held file.
    private static IReadOnlyList<FolderTarget> Targets(long id, string? stored)
    {
        if (stored is null) return [];
        try
        {
            if (JsonSerializer.Deserialize(stored, JobJson.Default.ListFolderTarget) is { } read
                && read.All(t => t is not null && t.Path.All(name => name is not null)))
            {
                return read;
            }
        }
        catch (Exception e) when (e is JsonException or ArgumentException)
        {
            // Traced below.
        }

        Trace.TraceWarning($"Import review item {id}: its folders cannot be read and are left out.");
        return [];
    }

    private static List<ReviewItem> Read(SqliteCommand cmd)
    {
        using (cmd)
        using (var r = cmd.ExecuteReader())
        {
            var list = new List<ReviewItem>();
            while (r.Read())
            {
                var px = r.GetBlobOrNull(14);
                var ph = r.GetInt64OrNull(13);
                var audio = r.GetInt64OrNull(12);
                var file = new NewFile(Hash256.FromBytes(r.GetBlobOrNull(3)!), Md5Hash.FromBytes(r.GetBlobOrNull(4)!), r.GetString(7), r.GetInt64(5),
                    r.GetString(6), r.GetInt32OrNull(8), r.GetInt32OrNull(9), r.GetInt64OrNull(10), r.GetInt32OrNull(11),
                    audio is null ? null : audio == 1, ph is null ? null : unchecked((ulong)ph.Value),
                    px is null ? null : Hash256.FromBytes(px), r.GetStringOrNull(15), FilesRepository.DecodeStateFromDb(r.GetString(22)), 0, r.GetInt32OrNull(21));
                list.Add(new ReviewItem(r.GetInt64(0), r.GetString(1), r.GetString(2), file, r.GetString(16), r.GetStringOrNull(17),
                    r.GetInt64OrNull(18), r.GetBlobOrNull(19), r.GetInt32OrNull(20)) { FolderTargets = Targets(r.GetInt64(0), r.GetStringOrNull(23)) });
            }

            return list;
        }
    }
}
