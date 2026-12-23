using System.Globalization;
using System.Text;
using Curio.Core.Export;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Folders;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Microsoft.Data.Sqlite;

namespace Curio.Data.Export;

/// <param name="Files">The files to be written; one in two exported folders counts twice, as do its <paramref name="Bytes"/>.</param>
/// <param name="Names">The first planned names, below the target, with "/" between folders.</param>
public sealed record ExportPreview(int Files, long Bytes, IReadOnlyList<string> Names);

/// <summary>
/// Decides what an export writes and under which names (spec §8.1, §8.4), once, into <c>export_items</c>. No two planned
/// names, nor their text files, are the same when case is ignored. <paramref name="zone"/> is the one <c>{date}</c> is
/// written in.
/// </summary>
public sealed class ExportPlanner(SqliteDatabase db, TagService tags, FolderService folders, TimeZoneInfo zone)
{
    /// <summary>The <c>detail</c> of a row that is planned as <c>failed</c>: no name fits below the target.</summary>
    public const string PathTooLong = "path_too_long";

    private const int ChunkFiles = 1_000;
    private const string TextExtension = "txt";

    /// <summary>
    /// The first <paramref name="names"/> names of the plan, and how much would be written. No names when the pattern has an
    /// error.
    /// </summary>
    public Task<ExportPreview> PreviewAsync(ExportRequest request, int names, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegative(names);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            var sources = Sources(c, tx, request, ct);
            var pattern = Parse(request);
            var first = pattern.Error is null && names > 0
                ? Plan(c, tx, request, pattern, sources, ct).Where(row => row.Done is null).Take(names).Select(row => row.Path).ToList()
                : [];
            return new ExportPreview(sources.Sum(s => s.Files.Count), sources.Sum(s => s.Files.Sum(f => f.Size)), first);
        }, ct);
    }

    /// <summary>
    /// Writes the rows of the job, all in one transaction; nothing when it has rows already, so that a job that starts again
    /// keeps its names. Files of a selection that are in the Trash or gone by now get a row with that outcome.
    /// </summary>
    /// <exception cref="ArgumentException">The pattern has an error.</exception>
    /// <exception cref="InvalidOperationException">The folder is gone (<see cref="ExportJob.FolderGoneReason"/>).</exception>
    public Task PlanAsync(long jobId, ExportRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Task.Run(async () =>
        {
            List<Row> rows;
            using (var c = db.OpenReader())
            using (var tx = c.BeginTransaction(deferred: true))
            {
                if (Planned(c, tx, jobId)) return;
                var pattern = Parse(request);
                if (pattern.Error is { } error)
                    throw new ArgumentException($"The pattern has an error: {error.Problem} at {error.Start}.", nameof(request));
                if (request.Files is null && request.Folder is { } folder && folders.Tree.Get(folder) is null)
                    throw new InvalidOperationException(ExportJob.FolderGoneReason);
                var sources = Sources(c, tx, request, ct);
                rows = [.. Plan(c, tx, request, pattern, sources, ct), .. LeftOut(c, tx, request, sources, ct)];
            }

            await db.Writer.RunAsync((c, tx) =>
            {
                if (Planned(c, tx, jobId)) return 0;
                using var cmd = c.Cmd("""
                    INSERT INTO export_items(job_id, seq, file_id, rel_path, done, detail)
                    VALUES ($job, $seq, $file, $path, $done, $detail)
                    """, tx).P("$job", jobId).P("$seq", 0).P("$file", 0L).P("$path", "").P("$done", null).P("$detail", null);
                for (var i = 0; i < rows.Count; i++)
                {
                    cmd.Parameters["$seq"].Value = i;
                    cmd.Parameters["$file"].Value = rows[i].File;
                    cmd.Parameters["$path"].Value = rows[i].Path;
                    cmd.Parameters["$done"].Value = (object?)rows[i].Done ?? DBNull.Value;
                    cmd.Parameters["$detail"].Value = (object?)rows[i].Detail ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }

                return rows.Count;
            }, ct).ConfigureAwait(false);
        }, ct);
    }

    private static bool Planned(SqliteConnection c, SqliteTransaction tx, long jobId)
    {
        using var cmd = c.Cmd("SELECT EXISTS (SELECT 1 FROM export_items WHERE job_id = $job)", tx).P("$job", jobId);
        return (long)cmd.ExecuteScalar()! != 0;
    }

    private NamePattern Parse(ExportRequest request) =>
        NamePattern.Parse(request.Pattern, tags.Groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal));

    // The files in the order they are written in, grouped by the folder of the target that they belong to. Files in the Trash
    // and files that are no more are left out, and so are folders without any.
    private List<Source> Sources(SqliteConnection c, SqliteTransaction tx, ExportRequest request, CancellationToken ct)
    {
        var sources = new List<Source>();
        if (request.Files is { } given)
        {
            var ids = given.Distinct().ToList();
            var sizes = new Dictionary<long, long>(ids.Count);
            foreach (var chunk in ids.Chunk(ChunkFiles))
            {
                ct.ThrowIfCancellationRequested();
                using var cmd = c.Cmd(
                        "SELECT id, size FROM files WHERE id IN (SELECT value FROM json_each($files)) AND status <> 'trashed'", tx)
                    .P("$files", TagRows.Json(chunk));
                using var r = cmd.ExecuteReader();
                while (r.Read()) sizes.Add(r.GetInt64(0), r.GetInt64(1));
            }

            Add([], [.. ids.Where(sizes.ContainsKey).Select(id => (id, sizes[id]))]);
        }
        else
        {
            var root = request.Folder ?? throw new ArgumentException("Neither files nor a folder.", nameof(request));
            var tree = folders.Tree;
            var depth = tree.PathOf(root).Count;
            foreach (var folder in request.Subfolders ? tree.WithDescendants(root) : [root])
            {
                ct.ThrowIfCancellationRequested();
                using var cmd = c.Cmd("""
                    SELECT f.id, f.size FROM folder_files m JOIN files f ON f.id = m.file_id
                     WHERE m.folder_id = $folder AND f.status <> 'trashed'
                     ORDER BY m.position, m.file_id
                    """, tx).P("$folder", folder);
                using var r = cmd.ExecuteReader();
                var files = new List<(long, long)>();
                while (r.Read()) files.Add((r.GetInt64(0), r.GetInt64(1)));
                Add([.. tree.PathOf(folder).Skip(depth)], files);
            }
        }

        return sources;

        void Add(string[] path, List<(long Id, long Size)> files)
        {
            if (files.Count > 0) sources.Add(new Source(path, files));
        }
    }

    // Lazy, so that a preview reads no more than it shows: a later file never changes the name of an earlier one.
    private IEnumerable<Row> Plan(
        SqliteConnection c, SqliteTransaction tx, ExportRequest request, NamePattern pattern, List<Source> sources,
        CancellationToken ct)
    {
        var names = new Names(request.Target, request.TextFiles);
        foreach (var source in sources) names.ReserveFolders(source.Folders);

        var width = sources.Select(s => s.Files.Count).DefaultIfEmpty(0).Max().ToString(CultureInfo.InvariantCulture).Length;
        var graph = tags.Graph;
        var known = new Dictionary<long, ExportTag>();
        foreach (var source in sources)
        {
            var number = 0;
            foreach (var chunk in source.Files.Select(f => f.Id).Chunk(ChunkFiles))
            {
                ct.ThrowIfCancellationRequested();
                var files = ReadFiles(c, tx, chunk);
                var shown = pattern.UsesTags ? TagTextFile.Read(c, tx, chunk, graph, known) : [];
                foreach (var id in chunk)
                {
                    var file = files[id];
                    number++;
                    var values = new ExportValues(
                        DisplayText.SplitName(DisplayText.SanitizeName(file.Name)).Stem,
                        shown.TryGetValue(id, out var own) ? ByGroup(own) : NoTags,
                        file.Rating,
                        number.ToString(CultureInfo.InvariantCulture).PadLeft(width, '0'),
                        Date(file.ImportedAt),
                        file.Sha256,
                        file.Md5);
                    yield return names.Take(id, source.Folders, pattern.Fill(values), file.Ext);
                }
            }
        }
    }

    private static readonly Dictionary<string, IReadOnlyList<string>> NoTags = [];

    private static Dictionary<string, IReadOnlyList<string>> ByGroup(List<ExportTag> own) =>
        own.GroupBy(t => t.Tag.Group, t => t.Tag.Name)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g], StringComparer.Ordinal);

    private string Date(long ms) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ms), zone).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // The values of the files, with the first name each arrived under.
    private static Dictionary<long, FileValues> ReadFiles(SqliteConnection c, SqliteTransaction tx, IReadOnlyList<long> ids)
    {
        using var cmd = c.Cmd("""
            SELECT f.id, f.ext, f.sha256, f.md5, f.rating, f.imported_at,
                   (SELECT name FROM file_names WHERE file_id = f.id ORDER BY id LIMIT 1)
              FROM files f WHERE f.id IN (SELECT value FROM json_each($files))
            """, tx).P("$files", TagRows.Json(ids));
        using var r = cmd.ExecuteReader();
        var files = new Dictionary<long, FileValues>(ids.Count);
        while (r.Read())
        {
            files.Add(r.GetInt64(0), new FileValues(
                r.GetString(1),
                Convert.ToHexStringLower((byte[])r.GetValue(2)),
                Convert.ToHexStringLower((byte[])r.GetValue(3)),
                r.IsDBNull(4) ? null : (FileRating)r.GetInt32(4),
                r.GetInt64(5),
                r.GetStringOrNull(6) ?? ""));
        }

        return files;
    }

    private sealed record Source(IReadOnlyList<string> Folders, List<(long Id, long Size)> Files);

    private readonly record struct FileValues(string Ext, string Sha256, string Md5, FileRating? Rating, long ImportedAt, string Name);

    /// <param name="Done">Null for a file to be written.</param>
    private readonly record struct Row(long File, string Path, string? Done = null, string? Detail = null);

    // The chosen files that the sources left out, with why: the report names them too.
    private static List<Row> LeftOut(
        SqliteConnection c, SqliteTransaction tx, ExportRequest request, List<Source> sources, CancellationToken ct)
    {
        if (request.Files is not { } given) return [];
        var written = sources.SelectMany(s => s.Files).Select(f => f.Id).ToHashSet();
        var rows = new List<Row>();
        foreach (var chunk in given.Distinct().Where(id => !written.Contains(id)).Chunk(ChunkFiles))
        {
            ct.ThrowIfCancellationRequested();
            var files = ReadFiles(c, tx, chunk);
            foreach (var id in chunk)
            {
                // A file that is gone has left no name behind.
                rows.Add(files.TryGetValue(id, out var file)
                    ? new Row(id, ExportNames.Part(DisplayText.SplitName(DisplayText.SanitizeName(file.Name)).Stem) + "." + file.Ext,
                        ExportJob.InTrash)
                    : new Row(id, "", ExportJob.Gone));
            }
        }

        return rows;
    }

    /// <summary>The names given out so far: files, their text files and folders, compared without case in composed form.</summary>
    private sealed class Names(string target, bool textFiles)
    {
        private readonly HashSet<string> _taken = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _next = new(StringComparer.OrdinalIgnoreCase);   // so that many equal names stay quick

        public void ReserveFolders(IReadOnlyList<string> folders)
        {
            var path = "";
            foreach (var folder in folders)
            {
                path += ExportNames.Part(folder);
                Reserve(path);
                path += "/";
            }
        }

        public Row Take(long file, IReadOnlyList<string> folders, IReadOnlyList<string> parts, string ext)
        {
            // A text file can be longer than its picture ("x.ai" and "x.txt"): then the name is made to fit the text file.
            var sizing = textFiles && ext.Length < TextExtension.Length ? TextExtension : ext;
            var sized = ExportNames.Join(target, folders, parts, sizing);
            if (sized is not null)
            {
                var wanted = WithExtension(sized, sizing, ext);
                if (Free(wanted)) return Taken(file, wanted);

                var key = Composed(wanted);
                for (var n = _next.GetValueOrDefault(key, 2); ExportNames.Numbered(target, sized, n) is { } numbered; n++)
                {
                    var path = WithExtension(numbered, sizing, ext);
                    if (!Free(path)) continue;
                    _next[key] = n + 1;
                    return Taken(file, path);
                }
            }

            // Nothing fits: the row says which file it was.
            var asked = folders.Concat(parts).Select(ExportNames.Part);
            return new Row(file, string.Join('/', asked) + "." + ext, ExportJob.Failed, PathTooLong);
        }

        private static string WithExtension(string path, string sizing, string ext) =>
            sizing == ext ? path : path[..^sizing.Length] + ext;

        private bool Free(string path) =>
            !_taken.Contains(Composed(path)) && (!textFiles || !_taken.Contains(Composed(TagTextFile.PathFor(path))));

        private Row Taken(long file, string path)
        {
            Reserve(path);
            if (textFiles) Reserve(TagTextFile.PathFor(path));
            for (var slash = path.LastIndexOf('/'); slash > 0; slash = path.LastIndexOf('/', slash - 1)) Reserve(path[..slash]);
            return new Row(file, path);
        }

        private void Reserve(string path) => _taken.Add(Composed(path));

        private static string Composed(string path) => path.Normalize(NormalizationForm.FormC);
    }
}
