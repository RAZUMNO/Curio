using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Data.Import;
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

    /// <summary>With no more sampled rows than this, a match or two may be chance: nothing unknown may be stored beside them.</summary>
    private const int SmallSample = 4;

    /// <summary>
    /// Whether the folder at the layout's files root is this library's, judged when it is taken up: at open, by
    /// "Try again" and by a relocation. A sample of rows spread by id (those the library check already reported missing or
    /// changed left out, unless it reported them all) is looked for, in the store, <c>.trash</c> and <c>.staging</c>. A
    /// quarter of the sample found, and at least two of two or more, is proof enough. Short of that, the folder passes only
    /// for a library of very few files (or one whose files are all reported already), when every sampled file that should be
    /// in the store has its shard folder there and none of those holds a stored file the library does not know: that is what
    /// deleting the files outside the app leaves, which is the library check's to report.
    /// <para>
    /// A folder that is not the library's own default one (<c>files</c> inside the library folder), or one the user points at,
    /// is held to more, since start-up repair and the check would delete or take over another library's files there: with a
    /// sample of up to <see cref="SmallSample"/>, no shard may hold a stored file the library does not know; and a library
    /// without stored files takes it only when its held copies are all there and no store, <c>.staging</c> or <c>.trash</c>
    /// holds a stored name it does not hold itself.
    /// </para>
    /// </summary>
    /// <param name="recorded">
    /// The folder is the one the library records as its own, not one the user points at now: then what this library's own
    /// interrupted work leaves behind is not strange (a staged copy while an import job waits, a purged file left in
    /// <c>.trash</c>).
    /// </param>
    public static bool IsUsable(IFileStore files, SqliteDatabase db, LibraryLayout layout, bool recorded = true) =>
        Judge(files, db, layout, strict: !(recorded && LibraryPaths.SamePath(layout.FilesRoot, LibraryPaths.DefaultLayout(layout.LibraryRoot).FilesRoot)),
            recorded);

    /// <summary>
    /// Whether a folder that was taken up (<see cref="IsUsable"/>) still shows the library's files: the same sample, without
    /// the demands on what else it holds, which the library check is there to sort out while the library is open.
    /// </summary>
    public static bool StillHolds(IFileStore files, SqliteDatabase db, LibraryLayout layout) => Judge(files, db, layout, strict: false, recorded: true);

    private static bool Judge(IFileStore files, SqliteDatabase db, LibraryLayout layout, bool strict, bool recorded)
    {
        try
        {
            if (!LibraryPaths.CanReachFilesRoot(files, layout.FilesRoot)) return false;
            using var c = db.OpenReader();
            var sample = Sample(c, includeReported: false);
            var allReported = sample.Count == 0;
            if (allReported) sample = Sample(c, includeReported: true);
            if (sample.Count == 0) return HeldCopiesThere(files, c, layout, all: strict) && !(strict && HasStrangers(files, c, layout, recorded));

            var found = sample.Count(s => IsThere(files, layout, s.Sha, s.Ext));
            if (found >= Math.Max((sample.Count + 3) / 4, Math.Min(sample.Count, 2)))
                return !strict || sample.Count > SmallSample || !HasUnknownStored(files, c, layout);
            if (!allReported && sample.Count > FewRows) return false;
            // A held copy that is there shows whose folder this is too: it may be the lost file's only other copy.
            if (!strict && ImportReviewRepository.StagedNames(c).Any(name => files.Exists(Path.Combine(layout.StagingDir, name)))) return true;

            var shards = sample.Where(s => !s.Trashed).Select(s => LibraryLayout.Shard(s.Sha)).Distinct().ToList();
            if (shards.Count == 0) return false;
            var folders = files.EnumerateEntries(layout.FilesRoot).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return shards.All(shard => folders.Contains(shard) && !HasUnknownStored(files, c, Path.Combine(layout.FilesRoot, shard)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Unreadable is not available. A damaged database opens degraded too, so that its integrity check can say why.
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be judged: {e.Message}");
            return false;
        }
    }

    internal static bool IsThere(IFileStore files, LibraryLayout layout, Hash256 sha, string ext) =>
        files.Exists(layout.StoredPath(sha, ext)) || files.Exists(layout.TrashPath(sha, ext)) || files.Exists(layout.StagedPath(sha, ext));

    /// <summary>The shard folders (two hex digits) under the files root.</summary>
    private static IEnumerable<string> Shards(IFileStore files, LibraryLayout layout) =>
        files.EnumerateEntries(layout.FilesRoot)
            .Where(e => Path.GetFileName(e) is { Length: 2 } name && char.IsAsciiHexDigit(name[0]) && char.IsAsciiHexDigit(name[1]));

    private static bool HasUnknownStored(IFileStore files, SqliteConnection c, string folder) =>
        files.Enumerate(folder).Any(st => LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out _)
                                          && FilesRepository.GetBySha(c, null, sha) is null);

    /// <summary>Some shard holds a stored file the library does not know.</summary>
    internal static bool HasUnknownStored(IFileStore files, SqliteConnection c, LibraryLayout layout) =>
        Shards(files, layout).Any(shard => HasUnknownStored(files, c, shard));

    /// <param name="all">Every held copy not reported missing must be there; else one is enough, and very few may all be gone.</param>
    private static bool HeldCopiesThere(IFileStore files, SqliteConnection c, LibraryLayout layout, bool all)
    {
        var reported = FindingsRepository.List(c).Where(f => f.Kind == LibraryCheck.Missing && f.FileId is null).Select(f => f.Detail).ToHashSet();
        var held = new List<(long Id, string Name)>();
        using (var cmd = c.Cmd("SELECT id, staged_name FROM import_review"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) held.Add((r.GetInt64(0), r.GetString(1)));
        }

        bool Fine((long Id, string Name) h) => reported.Contains($"{LibraryCheck.HeldCopyOf}{h.Id}") || files.Exists(Path.Combine(layout.StagingDir, h.Name));
        return all ? held.TrueForAll(Fine) : held.Count <= FewRows || held.Exists(Fine);
    }

    // Only for a library without stored files: any stored name in the folder, other than a held copy's, is someone's file.
    private static bool HasStrangers(IFileStore files, SqliteConnection c, LibraryLayout layout, bool recorded)
    {
        var held = ImportReviewRepository.StagedNames(c);
        bool jobsWaiting;
        using (var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM jobs WHERE type=$t AND state IN ('queued', 'running'))").P("$t", ImportPipeline.JobType))
            jobsWaiting = (long)cmd.ExecuteScalar()! == 1;
        foreach (var folder in Shards(files, layout).Append(layout.StagingDir).Append(layout.TrashDir))
        {
            foreach (var st in files.Enumerate(folder))
            {
                var name = Path.GetFileName(st.Path);
                if (!LibraryLayout.TryParseStoreName(name, out var sha, out _) || held.Contains(name)) continue;
                if (recorded && jobsWaiting && folder == layout.StagingDir) continue;
                if (recorded && folder == layout.TrashDir
                    && KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray()) is { Status: KnownHashStatus.Deleted }) continue;
                return true;
            }
        }

        return false;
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
    /// instead of numbering all of them. A library with fewer than twice the sample is read whole and sampled by position.
    /// </summary>
    internal static List<(Hash256 Sha, string Ext, bool Trashed)> Sample(SqliteConnection c, bool includeReported)
    {
        var taken = new SortedDictionary<long, (Hash256, string, bool)>();
        var first = Read(c, includeReported, long.MinValue, 2 * SampleSize);
        if (first.Count < 2 * SampleSize)
        {
            var take = Math.Min(first.Count, SampleSize);
            return [.. Enumerable.Range(0, take).Select(i => first[i * first.Count / take].Row)];
        }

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
