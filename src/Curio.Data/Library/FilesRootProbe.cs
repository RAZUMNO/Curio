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
/// (<see cref="LibraryPaths.CanReachFilesRoot"/>) and say so itself (<see cref="LibraryMarker"/>; another library's mark
/// refuses it for good) or, without a mark, show it: when the library has files, that it is theirs. A drive that
/// comes back empty, or with only the folder structure, or another folder or library at the same path, must not pass:
/// every file would look missing. Read-only.
/// </summary>
internal static class FilesRootProbe
{
    private const int SampleSize = 16;

    /// <summary>With no more sampled rows than this, the files may really all have been deleted outside the app.</summary>
    private const int FewRows = 3;

    /// <summary>With no more sampled rows than this, a match or two may be chance: in a folder the user points at, nothing unknown may be stored beside them.</summary>
    private const int SmallSample = 4;

    /// <summary>
    /// Whether the folder at the layout's files root is this library's: judged when it is taken up (at open, by "Try
    /// again" and by a relocation) and again before each step that acts on a missing file. A sample of rows spread by id (those
    /// the library check already reported missing or changed left out, unless it reported them all) is looked for, in the
    /// store, <c>.trash</c> and <c>.staging</c>. A quarter of the sample found, and at least two of two or more, is proof
    /// enough. Short of that, the folder passes only when nothing says it is another one: a held copy that is there; very few
    /// files (or only reported ones), whose shard folders are there and hold no stored file the library does not know (what
    /// deleting files outside the app leaves, which is the library check's to report); or a library with nothing but trashed
    /// files, whose shard folders are there. A library without stored files needs at least one of its held copies not reported missing.
    /// <para>
    /// What else the recorded folder holds does not matter here: files the library does not know only switch off the steps
    /// that would delete them (<see cref="LibrarySession.DeletionsOff"/>). A folder the user points at
    /// (<paramref name="recorded"/> false) is held to more: with a sample of up to <see cref="SmallSample"/>, no shard may hold
    /// a stored file the library does not know; only trashed files do not pass unfound; and a library without stored files
    /// takes it only when its held copies are all there and no store, <c>.staging</c> or <c>.trash</c> holds a stored name it
    /// does not hold itself.
    /// </para>
    /// </summary>
    public static bool IsUsable(IFileStore files, SqliteDatabase db, LibraryLayout layout, bool recorded = true)
    {
        var strict = !recorded;
        try
        {
            if (!LibraryPaths.CanReachFilesRoot(files, layout.FilesRoot)) return false;
            using var c = db.OpenReader();
            // The folder's own word comes first; the files are asked only when it gives none.
            switch (LibraryMarker.Read(files, layout.FilesRoot, LibraryMarker.ReadId(c)).Verdict)
            {
                case MarkerVerdict.Ours: return true;
                case MarkerVerdict.Foreign: return false;
            }

            var sample = Sample(c, includeReported: false);
            var allReported = sample.Count == 0;
            if (allReported) sample = Sample(c, includeReported: true);
            if (sample.Count == 0) return HeldCopiesThere(files, c, layout, all: strict) && !(strict && HasStrangers(files, c, layout));

            var found = sample.Count(s => IsThere(files, layout, s.Sha, s.Ext));
            if (found >= Math.Max((sample.Count + 3) / 4, Math.Min(sample.Count, 2)))
                return !strict || sample.Count > SmallSample || !HasUnknownStored(files, c, layout);
            // Trashed files that are all gone cannot show the folder is ours; the shard folders they were imported into still
            // say it is not an empty one. The purge forgets their rows only once a file proves the folder (ShowsOurFiles).
            if (!strict && OnlyTrashed(c))
                return HasShards(files, layout, sample.Select(s => LibraryLayout.Shard(s.Sha))) && HeldCopiesThere(files, c, layout, all: false);
            if (!allReported && sample.Count > FewRows) return false;
            // A held copy that is there shows whose folder this is too: it may be the lost file's only other copy.
            if (!strict && ImportReviewRepository.StagedNames(c).Any(name => files.Exists(Path.Combine(layout.StagingDir, name)))) return true;

            var shards = sample.Where(s => !s.Trashed).Select(s => LibraryLayout.Shard(s.Sha)).Distinct().ToList();
            if (shards.Count == 0) return false;
            return HasShards(files, layout, shards) && shards.All(shard => !HasUnknownStored(files, c, Path.Combine(layout.FilesRoot, shard)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            // Unreadable is not available. A damaged database opens degraded too, so that its integrity check can say why.
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be judged: {e.Message}");
            return false;
        }
    }

    private static bool HasShards(IFileStore files, LibraryLayout layout, IEnumerable<string> shards)
    {
        var folders = files.EnumerateEntries(layout.FilesRoot).Select(Path.GetFileName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return shards.All(folders.Contains);
    }

    private static bool OnlyTrashed(SqliteConnection c)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM files WHERE storage='store' AND status<>$trashed)").P("$trashed", LibraryCheck.Trashed);
        return (long)cmd.ExecuteScalar()! == 0;
    }

    /// <summary>
    /// The positive half of the proof: a sampled file or a held copy is really there. <see cref="IsUsable"/> can also pass a
    /// folder that merely shows no reason against it; that is not enough to forget a trashed file that is not there.
    /// </summary>
    internal static bool ShowsOurFiles(IFileStore files, SqliteDatabase db, LibraryLayout layout)
    {
        using var c = db.OpenReader();
        return Sample(c, includeReported: true).Any(s => IsThere(files, layout, s.Sha, s.Ext))
               || ImportReviewRepository.StagedNames(c).Any(name => files.Exists(Path.Combine(layout.StagingDir, name)));
    }

    /// <summary>
    /// <c>.staging</c> or <c>.trash</c> holds a stored name the library has no record of (no row, held item or known hash): a
    /// file that may be somebody else's. A staged copy while an import job waits is the job's, not a stranger.
    /// </summary>
    /// <param name="marked">The folder carries this library's mark. Without it, a known hash is no record of a staged copy:
    /// another library may well hold bytes this one remembers.</param>
    internal static bool HasUnrecorded(IFileStore files, SqliteConnection c, LibraryLayout layout, bool marked)
    {
        var held = ImportReviewRepository.StagedNames(c);
        var jobsWaiting = ImportJobsWaiting(c);
        foreach (var folder in new[] { layout.StagingDir, layout.TrashDir })
        {
            if (jobsWaiting && folder == layout.StagingDir) continue;
            foreach (var st in files.Enumerate(folder))
            {
                var name = Path.GetFileName(st.Path);
                if (!LibraryLayout.TryParseStoreName(name, out var sha, out _) || held.Contains(name)) continue;
                var recorded = marked || folder != layout.StagingDir ? IsRecorded(c, sha) : FilesRepository.GetBySha(c, null, sha) is not null;
                if (!recorded) return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A shard, <c>.staging</c> or <c>.trash</c> holds a stored name the library does not know: no row and no held item (in
    /// <c>.trash</c>, where a purge can leave a file, a remembered hash counts too).
    /// </summary>
    internal static bool HoldsUnknownNames(IFileStore files, SqliteConnection c, LibraryLayout layout)
    {
        var held = ImportReviewRepository.StagedNames(c);
        var heldShas = new HashSet<Hash256>();
        foreach (var name in held)
        {
            if (LibraryLayout.TryParseStoreName(name, out var sha, out _)) heldShas.Add(sha);
        }

        return Shards(files, layout).Append(layout.StagingDir).Append(layout.TrashDir).Any(folder =>
            files.Enumerate(folder).Any(st =>
                LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out var sha, out _) && !heldShas.Contains(sha)
                && (folder == layout.TrashDir ? !IsRecorded(c, sha) : FilesRepository.GetBySha(c, null, sha) is null)));
    }

    /// <summary>Some file in a shard, <c>.staging</c> or <c>.trash</c> is named like a stored one.</summary>
    internal static bool HoldsStoredNames(IFileStore files, LibraryLayout layout) =>
        Shards(files, layout).Append(layout.StagingDir).Append(layout.TrashDir).SelectMany(files.Enumerate)
            .Any(st => LibraryLayout.TryParseStoreName(Path.GetFileName(st.Path), out _, out _));

    /// <summary>The library has no stored file and no held item.</summary>
    internal static bool LibraryIsEmpty(SqliteConnection c)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM files WHERE storage='store') OR EXISTS (SELECT 1 FROM import_review)");
        return (long)cmd.ExecuteScalar()! == 0;
    }

    /// <summary>The library has a row for these bytes, or remembers them.</summary>
    internal static bool IsRecorded(SqliteConnection c, Hash256 sha) =>
        FilesRepository.GetBySha(c, null, sha) is not null || KnownHashesRepository.Get(c, null, HashAlgo.Sha256, sha.ToArray()) is not null;

    private static bool ImportJobsWaiting(SqliteConnection c)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM jobs WHERE type=$t AND state IN ('queued', 'running'))").P("$t", ImportPipeline.JobType);
        return (long)cmd.ExecuteScalar()! == 1;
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

    /// <summary>
    /// A held copy is there when it is in <c>.staging</c>, or its bytes wait in <c>.trash</c> for the check to make them the
    /// held copy again.
    /// </summary>
    /// <param name="all">Every held copy not reported missing must be there; else one of them is enough.</param>
    private static bool HeldCopiesThere(IFileStore files, SqliteConnection c, LibraryLayout layout, bool all)
    {
        var reported = FindingsRepository.List(c).Where(f => f.Kind == LibraryCheck.Missing && f.FileId is null).Select(f => f.Detail).ToHashSet();
        var held = new List<string>();
        using (var cmd = c.Cmd("SELECT id, staged_name FROM import_review"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!reported.Contains($"{LibraryCheck.HeldCopyOf}{r.GetInt64(0)}")) held.Add(r.GetString(1));
            }
        }

        bool There(string name) => files.Exists(Path.Combine(layout.StagingDir, name)) || files.Exists(Path.Combine(layout.TrashDir, name));
        return all ? held.TrueForAll(There) : held.Count == 0 || held.Exists(There);
    }

    // For a folder the user points at, of a library without stored files: any stored name other than a held copy's is a stranger's.
    private static bool HasStrangers(IFileStore files, SqliteConnection c, LibraryLayout layout)
    {
        var held = ImportReviewRepository.StagedNames(c);
        return Shards(files, layout).Append(layout.StagingDir).Append(layout.TrashDir).SelectMany(files.Enumerate)
            .Select(st => Path.GetFileName(st.Path))
            .Any(name => LibraryLayout.TryParseStoreName(name, out _, out _) && !held.Contains(name));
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
