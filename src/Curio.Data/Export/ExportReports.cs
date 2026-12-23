using Curio.Data.Sql;

namespace Curio.Data.Export;

/// <summary>A file that did not come out as it should. <paramref name="Outcome"/> is <c>missing</c>, <c>damaged</c>,
/// <c>in_trash</c>, <c>gone</c>, <c>failed</c> (with a reason key in <paramref name="Detail"/>) or <c>text_failed</c>.</summary>
/// <param name="Path">The planned name, below the target.</param>
public sealed record ExportProblem(long FileId, string Path, string Outcome, string? Detail);

/// <param name="Missing">Files whose stored copy is not there, and files purged since the export was planned.</param>
/// <param name="Problems">The first 100.</param>
public sealed record ExportReport(
    int Files, int Exported, int AlreadyThere, int Renamed, int Missing, int Damaged, int InTrash, int Failed, int TextWritten,
    int TextLeftAlone, IReadOnlyList<ExportProblem> Problems);

public static class ExportReports
{
    private const int MaxProblems = 100;

    /// <summary>How many files the job's export has, and how many of them have an outcome.</summary>
    public static Task<(int Done, int Total)> ProgressAsync(SqliteDatabase db, long jobId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.Cmd("SELECT count(done), count(*) FROM export_items WHERE job_id = $job").P("$job", jobId);
            using var r = cmd.ExecuteReader();
            r.Read();
            return (r.GetInt32(0), r.GetInt32(1));
        }, ct);
    }

    /// <summary>How many files are problems: all of them, of which a report holds the first.</summary>
    public static Task<int> ProblemCountAsync(SqliteDatabase db, long jobId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var cmd = c.Cmd($"SELECT count(*) FROM export_items WHERE job_id = $job AND {IsProblem}").P("$job", jobId);
            return (int)(long)cmd.ExecuteScalar()!;
        }, ct);
    }

    private const string IsProblem = "(done IN ('missing', 'damaged', 'in_trash', 'gone', 'failed') OR text_file = 'failed')";

    public static Task<ExportReport> ReadAsync(SqliteDatabase db, long jobId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        return Task.Run(() =>
        {
            using var c = db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            var done = new Dictionary<string, int>(StringComparer.Ordinal);
            var text = new Dictionary<string, int>(StringComparer.Ordinal);
            var files = 0;
            using (var cmd = c.Cmd(
                       "SELECT done, text_file, count(*) FROM export_items WHERE job_id = $job GROUP BY done, text_file", tx).P("$job", jobId))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var count = r.GetInt32(2);
                    files += count;
                    if (r.GetStringOrNull(0) is { } d) done[d] = done.GetValueOrDefault(d) + count;
                    if (r.GetStringOrNull(1) is { } t) text[t] = text.GetValueOrDefault(t) + count;
                }
            }

            ct.ThrowIfCancellationRequested();
            var problems = new List<ExportProblem>();
            using (var cmd = c.Cmd($"""
                       SELECT file_id, rel_path, done, detail FROM export_items
                        WHERE job_id = $job AND {IsProblem}
                        ORDER BY seq LIMIT $limit
                       """, tx).P("$job", jobId).P("$limit", MaxProblems))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    var outcome = r.GetString(2);
                    var written = outcome is ExportJob.Exported or ExportJob.Renamed or ExportJob.AlreadyThere;
                    problems.Add(new ExportProblem(
                        r.GetInt64(0), r.GetString(1), written ? "text_failed" : outcome, written ? null : r.GetStringOrNull(3)));
                }
            }

            int Count(string key) => done.GetValueOrDefault(key);
            return new ExportReport(
                files, Count(ExportJob.Exported), Count(ExportJob.AlreadyThere), Count(ExportJob.Renamed),
                Count(ExportJob.Missing) + Count(ExportJob.Gone), Count(ExportJob.Damaged), Count(ExportJob.InTrash),
                Count(ExportJob.Failed), text.GetValueOrDefault(ExportJob.TextWritten), text.GetValueOrDefault(ExportJob.TextLeftAlone),
                problems);
        }, ct);
    }
}
