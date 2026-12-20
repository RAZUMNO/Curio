using System.Text.Json;
using TagSystem.Core.Jobs;

namespace TagSystem.Core.Import;

/// <summary>One import of a batch that the report names: <see cref="Kind"/> and <see cref="Original"/> are enum names.</summary>
public sealed record ImportReportLine(string SourcePath, string Kind, string? Reason, string Original);

/// <summary>
/// The summary of one import batch (spec §4, plan Task 7a): how many ended each way, what happened to the originals, the
/// imports that need the user's eye, and the trashed library files that <c>in_trash</c> holds wait for. Pure: the App turns
/// it into text.
/// </summary>
/// <param name="Total">Every result in the batch.</param>
/// <param name="ByKind">How many ended each way; kinds that did not occur are absent. An unknown kind counts as Failed.</param>
/// <param name="Originals">
/// How many originals ended each way, <see cref="OriginalAction.None"/> left out. <see cref="OriginalAction.DeletedPermanently"/>
/// is its own entry, never a kept one.
/// </param>
/// <param name="Problems">
/// In input order: every Failed, Skipped and HeldForReview import, and every import whose original was not recycled (a
/// <c>Kept…</c> action or <see cref="OriginalAction.DeletedPermanently"/>).
/// </param>
/// <param name="InTrashFileIds">The trashed library files that <c>in_trash</c> holds wait for, each once, in input order.</param>
public sealed record ImportReport(
    int Total,
    IReadOnlyDictionary<ImportOutcomeKind, int> ByKind,
    IReadOnlyDictionary<OriginalAction, int> Originals,
    IReadOnlyList<ImportReportLine> Problems,
    IReadOnlyList<long> InTrashFileIds)
{
    public static ImportReport Build(IEnumerable<(string SourcePath, ImportJobResult Result)> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var total = 0;
        var byKind = new Dictionary<ImportOutcomeKind, int>();
        var originals = new Dictionary<OriginalAction, int>();
        var problems = new List<ImportReportLine>();
        var inTrash = new List<long>();
        var inTrashSeen = new HashSet<long>();   // beside the list, which keeps the input order
        foreach (var (path, result) in results)
        {
            total++;
            var kind = ExactEnumName.TryParse<ImportOutcomeKind>(result.Kind, out var k) ? k : ImportOutcomeKind.Failed;
            var original = ExactEnumName.TryParse<OriginalAction>(result.Original, out var a) ? a : OriginalAction.None;
            byKind[kind] = byKind.GetValueOrDefault(kind) + 1;
            if (original != OriginalAction.None) originals[original] = originals.GetValueOrDefault(original) + 1;

            var needsEye = kind is ImportOutcomeKind.Failed or ImportOutcomeKind.Skipped or ImportOutcomeKind.HeldForReview;
            var notRecycled = original is not (OriginalAction.None or OriginalAction.Recycled);
            if (needsEye || notRecycled) problems.Add(new ImportReportLine(path, kind.ToString(), result.Reason, original.ToString()));

            var waitsForTrash = ImportReasons.Code(result.Reason) == ImportReasons.InTrash
                                || (kind == ImportOutcomeKind.HeldForReview && original == OriginalAction.KeptLibraryCopyInTrash);
            if (waitsForTrash && result.FileId is long id && inTrashSeen.Add(id)) inTrash.Add(id);
        }

        return new ImportReport(total, byKind, originals, problems, inTrash);
    }

    /// <summary>
    /// The report of a batch's jobs (<see cref="ImportJobResult.FromJob"/>); jobs that have not finished are left out. A
    /// payload that cannot be read names the import with an empty path.
    /// </summary>
    public static ImportReport FromJobs(IEnumerable<JobRecord> jobs)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        return Build(jobs
            .Select(j => (Job: j, Result: ImportJobResult.FromJob(j)))
            .Where(x => x.Result is not null)
            .Select(x => (SourcePath(x.Job), x.Result!)));
    }

    private static string SourcePath(JobRecord job)
    {
        try
        {
            return JsonSerializer.Deserialize(job.Payload, JobJson.Default.ImportJobPayload)?.SourcePath ?? "";
        }
        catch (JsonException)
        {
            return "";
        }
    }
}
