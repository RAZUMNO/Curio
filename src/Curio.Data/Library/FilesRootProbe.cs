using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// Whether the folder at the files root can be used as this library's: it must be reachable
/// (<see cref="LibraryPaths.CanReachFilesRoot"/>) and, when the library has files, show that it is theirs. A drive that
/// comes back empty, or another folder or another library at the same path, must not pass: every file would look missing,
/// and the library check would take over the strangers. Read-only.
/// </summary>
internal static class FilesRootProbe
{
    private const int SampleSize = 16;

    /// <summary>
    /// A sample of rows spread by id (those the library check already reported missing or changed left out) is looked for.
    /// One file at its place (store, <c>.trash</c> or <c>.staging</c>) is proof enough. With none found, the folder still
    /// passes when a sampled row's shard folder is there and holds no stored file the library does not know: files deleted
    /// outside the app leave that, which is the library check's to report.
    /// </summary>
    public static bool IsUsable(IFileStore files, SqliteDatabase db, LibraryLayout layout)
    {
        try
        {
            if (!LibraryPaths.CanReachFilesRoot(files, layout.FilesRoot)) return false;
            using var c = db.OpenReader();
            var sample = Sample(c);
            if (sample.Count == 0) return true;
            if (sample.Exists(s => files.Exists(layout.StoredPath(s.Sha, s.Ext)) || files.Exists(layout.TrashPath(s.Sha, s.Ext))
                                   || files.Exists(layout.StagedPath(s.Sha, s.Ext))))
                return true;

            var folders = files.EnumerateEntries(layout.FilesRoot).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return sample.Select(s => LibraryLayout.Shard(s.Sha)).Distinct().Where(folders.Contains)
                .Any(shard => files.Enumerate(Path.Combine(layout.FilesRoot, shard))
                    .All(st => !LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out _)
                               || FilesRepository.GetBySha(c, null, sha) is not null));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;   // unreadable is not available
        }
    }

    private static List<(Hash256 Sha, string Ext)> Sample(SqliteConnection c)
    {
        var list = new List<(Hash256, string)>();
        using var cmd = c.Cmd("""
            WITH candidates AS (
              SELECT sha256, ext, row_number() OVER (ORDER BY id) - 1 AS n, count(*) OVER () AS total FROM files
               WHERE storage='store'
                 AND id NOT IN (SELECT file_id FROM findings WHERE file_id IS NOT NULL AND kind IN ($missing, $mismatch)))
            SELECT sha256, ext FROM candidates WHERE n % max(1, total / $size) = 0 LIMIT $size
            """).P("$missing", LibraryCheck.Missing).P("$mismatch", LibraryCheck.HashMismatch).P("$size", SampleSize);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1)));
        return list;
    }
}
