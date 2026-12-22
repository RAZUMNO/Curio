using Microsoft.Data.Sqlite;
using Curio.Core.Hashing;
using Curio.Data.Sql;

namespace Curio.Data.Repositories;

/// <summary>One library check result (spec §4, §8). A finding about a file without a row has no <see cref="FileId"/>.</summary>
public sealed record Finding(long Id, string Kind, long? FileId, string? Path, string? Detail);

/// <summary>A finding and, when it is about a file row, the row's first name, hash, extension and status.</summary>
public sealed record FindingWithFile(Finding Finding, string? Name, Hash256? Sha256, string? Ext, string? Status);

/// <summary>
/// The <c>findings</c> table: one row per problem (<c>ux_findings</c>). A re-check adds no duplicate, so the first
/// <c>found_at</c> stays (the detail is the latest), and clears rows whose problem is gone.
/// </summary>
public static class FindingsRepository
{
    /// <summary>
    /// Records a problem. When the same (kind, file, path) is already recorded, it keeps its first <c>found_at</c> and takes
    /// the new detail (e.g. the SHA-256 of other wrong bytes). A finding for a file whose row is gone meanwhile (purged) is
    /// not recorded.
    /// </summary>
    public static void Add(SqliteConnection c, SqliteTransaction? tx, string kind, long? fileId, string? path, string? detail, long now)
    {
        using var cmd = c.Cmd("""
            INSERT INTO findings(kind, file_id, path, detail, found_at)
            SELECT $k, $f, $p, $d, $now WHERE $f IS NULL OR EXISTS (SELECT 1 FROM files WHERE id=$f)
            ON CONFLICT DO UPDATE SET detail = excluded.detail
            """, tx).P("$k", kind).P("$f", fileId).P("$p", path).P("$d", detail).P("$now", now);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The file checked fine: its findings go.</summary>
    public static void ClearFile(SqliteConnection c, SqliteTransaction? tx, long fileId)
    {
        using var cmd = c.Cmd("DELETE FROM findings WHERE file_id=$f", tx).P("$f", fileId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The file's one current problem: its other findings go, this one is added (or kept with its first time).</summary>
    internal static void SetFile(SqliteConnection c, SqliteTransaction? tx, long fileId, string kind, string path, string? detail, long now)
    {
        using (var cmd = c.Cmd("DELETE FROM findings WHERE file_id=$f AND NOT (kind=$k AND path=$p)", tx).P("$f", fileId).P("$k", kind).P("$p", path))
            cmd.ExecuteNonQuery();
        Add(c, tx, kind, fileId, path, detail, now);
    }

    /// <summary>
    /// The findings without a file row whose path lies under <paramref name="prefix"/> become exactly
    /// <paramref name="current"/>: those no longer found go, new ones are added, those found again keep their first time.
    /// One part of the library (a shard, <c>.trash</c>, <c>.staging</c>) is re-checked as a whole, so its absent problems are gone.
    /// </summary>
    internal static void ReplaceUnder(SqliteConnection c, SqliteTransaction? tx, string prefix, IReadOnlyCollection<PathFinding> current, long now)
    {
        var keep = current.Select(p => (p.Kind, p.Path)).ToHashSet();
        var stale = new List<long>();
        using (var cmd = c.Cmd("SELECT id, kind, path FROM findings WHERE file_id IS NULL AND path IS NOT NULL AND substr(path, 1, length($p)) = $p", tx)
                   .P("$p", prefix))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!keep.Contains((r.GetString(1), r.GetString(2)))) stale.Add(r.GetInt64(0));
            }
        }

        using (var del = c.Cmd("DELETE FROM findings WHERE id=$id", tx).P("$id", 0L))
        {
            foreach (var id in stale)
            {
                del.Parameters["$id"].Value = id;
                del.ExecuteNonQuery();
            }
        }

        foreach (var p in current) Add(c, tx, p.Kind, null, p.Path, p.Detail, now);
    }

    /// <summary>The library-wide finding (no file, no path), such as a failed <c>quick_check</c>: recorded, or cleared when <paramref name="detail"/> is null.</summary>
    internal static void SetLibrary(SqliteConnection c, SqliteTransaction? tx, string kind, string? detail, long now)
    {
        if (detail is not null)
        {
            Add(c, tx, kind, null, null, detail, now);
            return;
        }

        using var cmd = c.Cmd("DELETE FROM findings WHERE kind=$k AND file_id IS NULL AND path IS NULL", tx).P("$k", kind);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// The finding about one path without a file row that is not re-checked with its folder's contents (a folder that could
    /// not be listed): recorded, or cleared when <paramref name="detail"/> is null.
    /// </summary>
    internal static void SetPath(SqliteConnection c, SqliteTransaction? tx, string kind, string path, string? detail, long now)
    {
        if (detail is not null)
        {
            Add(c, tx, kind, null, path, detail, now);
            return;
        }

        using var cmd = c.Cmd("DELETE FROM findings WHERE kind=$k AND file_id IS NULL AND path=$p", tx).P("$k", kind).P("$p", path);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// The findings without a file row whose path does not start with <paramref name="prefix"/> (the files root) go: they
    /// were found under an earlier files root, which no check looks at any more.
    /// </summary>
    internal static void ForgetPathsOutside(SqliteConnection c, SqliteTransaction? tx, string prefix)
    {
        using var cmd = c.Cmd("DELETE FROM findings WHERE file_id IS NULL AND path IS NOT NULL AND substr(path, 1, length($p)) <> $p", tx).P("$p", prefix);
        cmd.ExecuteNonQuery();
    }

    /// <summary>
    /// A files-root move's switch: every finding whose path lies under <paramref name="oldPrefix"/> (with or without a file
    /// row) gets the same path under <paramref name="newPrefix"/>, where the files now are under the same names. A rewrite
    /// that would repeat a finding already recorded there is skipped; the caller then forgets path findings outside the new
    /// root (<see cref="ForgetPathsOutside"/>).
    /// </summary>
    internal static void MovePathsUnder(SqliteConnection c, SqliteTransaction? tx, string oldPrefix, string newPrefix)
    {
        using var cmd = c.Cmd("""
            UPDATE OR IGNORE findings SET path = $new || substr(path, length($old) + 1)
             WHERE path IS NOT NULL AND substr(path, 1, length($old)) = $old
            """, tx).P("$old", oldPrefix).P("$new", newPrefix);
        cmd.ExecuteNonQuery();
    }

    /// <summary>The library check found other bytes than the row's in this file's copy, and no later check cleared it.</summary>
    internal static bool HasHashMismatch(SqliteConnection c, SqliteTransaction? tx, long fileId)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM findings WHERE file_id=$f AND kind='hash_mismatch')", tx).P("$f", fileId);
        return (long)cmd.ExecuteScalar()! == 1;
    }

    public static HashSet<long> FileIdsWithFindings(SqliteConnection c)
    {
        var ids = new HashSet<long>();
        using var cmd = c.Cmd("SELECT DISTINCT file_id FROM findings WHERE file_id IS NOT NULL");
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    /// <summary>Every finding with what the Check tab shows of its file row, oldest first, in one statement.</summary>
    public static IReadOnlyList<FindingWithFile> ListWithFiles(SqliteConnection c)
    {
        var list = new List<FindingWithFile>();
        using var cmd = c.Cmd("""
            SELECT f.id, f.kind, f.file_id, f.path, f.detail,
                   (SELECT n.name FROM file_names n WHERE n.file_id = f.file_id ORDER BY n.first_seen, n.id LIMIT 1),
                   files.sha256, files.ext, files.status
              FROM findings f LEFT JOIN files ON files.id = f.file_id
             ORDER BY f.id
            """);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var finding = new Finding(r.GetInt64(0), r.GetString(1), r.GetInt64OrNull(2), r.GetStringOrNull(3), r.GetStringOrNull(4));
            list.Add(new FindingWithFile(finding, r.GetStringOrNull(5), r.IsDBNull(6) ? null : Hash256.FromBytes((byte[])r.GetValue(6)),
                r.GetStringOrNull(7), r.GetStringOrNull(8)));
        }

        return list;
    }

    public static IReadOnlyList<Finding> List(SqliteConnection c)
    {
        var list = new List<Finding>();
        using var cmd = c.Cmd("SELECT id, kind, file_id, path, detail FROM findings ORDER BY id");
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new Finding(r.GetInt64(0), r.GetString(1), r.GetInt64OrNull(2), r.GetStringOrNull(3), r.GetStringOrNull(4)));
        return list;
    }
}

/// <summary>A finding about a path that no file row names (a stored file without a row, a file in <c>.trash</c>, a held file).</summary>
internal sealed record PathFinding(string Kind, string Path, string? Detail);
