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
/// comes back empty, or with only the folder structure, or another folder or library at the same path, must not pass:
/// every file would look missing, and the library check would take over the strangers. Read-only.
/// </summary>
internal static class FilesRootProbe
{
    private const int SampleSize = 16;

    /// <summary>With no more sampled rows than this, the files may really all have been deleted outside the app.</summary>
    private const int FewRows = 3;

    /// <summary>
    /// A sample of rows spread by id (those the library check already reported missing or changed left out, unless it
    /// reported them all) is looked for, in the store, <c>.trash</c> and <c>.staging</c>. A quarter of the sample found is
    /// proof enough; one file alone is not, since another library may hold the same picture. Short of that, the folder
    /// passes only for a library of very few files (or one whose files are all reported already), when every sampled file
    /// that should be in the store has its shard folder there and none of those holds a stored file the library does not
    /// know: that is what deleting the files outside the app leaves, which is the library check's to report.
    /// </summary>
    public static bool IsUsable(IFileStore files, SqliteDatabase db, LibraryLayout layout)
    {
        try
        {
            if (!LibraryPaths.CanReachFilesRoot(files, layout.FilesRoot)) return false;
            using var c = db.OpenReader();
            var sample = Sample(c, includeReported: false);
            var allReported = sample.Count == 0;
            if (allReported) sample = Sample(c, includeReported: true);
            if (sample.Count == 0) return true;   // no files: nothing can be taken for missing

            var found = sample.Count(s => files.Exists(layout.StoredPath(s.Sha, s.Ext)) || files.Exists(layout.TrashPath(s.Sha, s.Ext))
                                          || files.Exists(layout.StagedPath(s.Sha, s.Ext)));
            if (found >= (sample.Count + 3) / 4) return true;
            if (!allReported && sample.Count > FewRows) return false;

            var shards = sample.Where(s => !s.Trashed).Select(s => LibraryLayout.Shard(s.Sha)).Distinct().ToList();
            if (shards.Count == 0) return false;
            var folders = files.EnumerateEntries(layout.FilesRoot).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return shards.All(shard => folders.Contains(shard) && files.Enumerate(Path.Combine(layout.FilesRoot, shard))
                .All(st => !LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out _)
                           || FilesRepository.GetBySha(c, null, sha) is not null));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;   // unreadable is not available
        }
    }

    private static List<(Hash256 Sha, string Ext, bool Trashed)> Sample(SqliteConnection c, bool includeReported)
    {
        var list = new List<(Hash256, string, bool)>();
        using var cmd = c.Cmd("""
            WITH candidates AS (
              SELECT sha256, ext, status, row_number() OVER (ORDER BY id) - 1 AS n, count(*) OVER () AS total FROM files
               WHERE storage='store'
                 AND ($all OR id NOT IN (SELECT file_id FROM findings WHERE file_id IS NOT NULL AND kind IN ($missing, $mismatch))))
            SELECT sha256, ext, status FROM candidates WHERE n % max(1, total / $size) = 0 LIMIT $size
            """).P("$all", includeReported ? 1 : 0).P("$missing", LibraryCheck.Missing).P("$mismatch", LibraryCheck.HashMismatch)
            .P("$size", SampleSize);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1), r.GetString(2) == LibraryCheck.Trashed));
        return list;
    }
}
