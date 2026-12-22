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

    /// <summary>The next <c>$limit</c> stored files from id <c>$from</c> on, by the primary key.</summary>
    internal const string SampleSql = """
        SELECT id, sha256, ext, status FROM files
         WHERE id >= $from AND storage='store'
           AND ($all OR NOT EXISTS (SELECT 1 FROM findings WHERE findings.file_id = files.id AND kind IN ($missing, $mismatch)))
         ORDER BY id LIMIT $limit
        """;

    /// <summary>
    /// Up to <see cref="SampleSize"/> stored files spread over the ids. It runs at every open, so it seeks the rows it takes
    /// instead of numbering all of them. A library with fewer than twice the sample is sampled from its first rows.
    /// </summary>
    internal static List<(Hash256 Sha, string Ext, bool Trashed)> Sample(SqliteConnection c, bool includeReported)
    {
        var taken = new SortedDictionary<long, (Hash256, string, bool)>();
        var first = Read(c, includeReported, long.MinValue, 2 * SampleSize);
        if (first.Count < 2 * SampleSize) return [.. first.Take(SampleSize).Select(r => r.Row)];

        var low = first[0].Id;
        long high;
        using (var cmd = c.Cmd("SELECT max(id) FROM files")) high = (long)cmd.ExecuteScalar()!;
        var next = low;
        for (var i = 0; i < SampleSize; i++)
        {
            // The i-th sixteenth of the id range; never a row taken before.
            var from = Math.Max(next, low + (long)((Int128)(high - low + 1) * i / SampleSize));
            if (Read(c, includeReported, from, 1) is not [var found]) break;
            taken[found.Id] = found.Row;
            next = found.Id + 1;
        }

        // Few rows at the top of the range (purged files left a hole): fill up with the lowest ones not taken yet.
        foreach (var (id, row) in first)
        {
            if (taken.Count == SampleSize) break;
            taken.TryAdd(id, row);
        }

        return [.. taken.Values];
    }

    private static List<(long Id, (Hash256 Sha, string Ext, bool Trashed) Row)> Read(SqliteConnection c, bool includeReported, long from, int limit)
    {
        var list = new List<(long, (Hash256, string, bool))>();
        using var cmd = c.Cmd(SampleSql).P("$from", from).P("$all", includeReported ? 1 : 0).P("$missing", LibraryCheck.Missing)
            .P("$mismatch", LibraryCheck.HashMismatch).P("$limit", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read())
            list.Add((r.GetInt64(0), (Hash256.FromBytes((byte[])r.GetValue(1)), r.GetString(2), r.GetString(3) == LibraryCheck.Trashed)));
        return list;
    }
}
