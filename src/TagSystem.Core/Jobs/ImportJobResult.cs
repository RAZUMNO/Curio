using System.Text.Json;
using TagSystem.Core.Import;

namespace TagSystem.Core.Jobs;

/// <summary>
/// What an <c>import</c> job records as its outcome (<c>jobs.outcome</c>): the <see cref="ImportOutcome"/> with its kind and
/// original action as their enum names, serialized with <see cref="JobJson"/>. <see cref="Reason"/> is an
/// <see cref="ImportReasons"/> code, optionally with a detail.
/// </summary>
public sealed record ImportJobResult(string Kind, string? Reason, long? FileId, string Original)
{
    private static readonly ImportJobResult NoOutcome = new(nameof(ImportOutcomeKind.Failed), ImportReasons.NoOutcome, null, nameof(OriginalAction.None));

    public static ImportJobResult From(ImportOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return new(outcome.Kind.ToString(), outcome.Reason, outcome.FileId, outcome.Original.ToString());
    }

    public string ToJson() => JsonSerializer.Serialize(this, JobJson.Default.ImportJobResult);

    /// <summary>
    /// Reads a job's outcome: this record's JSON, or an M1a outcome (a plain <see cref="ImportOutcomeKind"/> name, read with no
    /// reason). Anything else (null, blank, an unknown kind, bad JSON) reads as Failed with reason
    /// <see cref="ImportReasons.NoOutcome"/>; an unknown original action reads as <see cref="OriginalAction.None"/>.
    /// </summary>
    public static ImportJobResult Parse(string? outcome)
    {
        if (string.IsNullOrWhiteSpace(outcome)) return NoOutcome;
        var text = outcome.Trim();
        if (!text.StartsWith('{')) return IsName<ImportOutcomeKind>(text) ? new(text, null, null, nameof(OriginalAction.None)) : NoOutcome;

        ImportJobResult? read;
        try
        {
            read = JsonSerializer.Deserialize(text, JobJson.Default.ImportJobResult);
        }
        catch (JsonException)
        {
            return NoOutcome;
        }

        if (read is null || !IsName<ImportOutcomeKind>(read.Kind)) return NoOutcome;
        return IsName<OriginalAction>(read.Original) ? read : read with { Original = nameof(OriginalAction.None) };
    }

    /// <summary>
    /// The result of a finished job: Done reads its outcome (<see cref="Parse"/>), Failed is Failed with reason
    /// <see cref="ImportReasons.Error"/> and the job's error, Cancelled is Skipped with reason
    /// <see cref="ImportReasons.Cancelled"/>; null for a job that has not finished.
    /// </summary>
    public static ImportJobResult? FromJob(JobRecord job)
    {
        ArgumentNullException.ThrowIfNull(job);
        return job.State switch
        {
            JobState.Done => Parse(job.Outcome),
            JobState.Failed => new(nameof(ImportOutcomeKind.Failed), ImportReasons.WithDetail(ImportReasons.Error, job.LastError), null, nameof(OriginalAction.None)),
            JobState.Cancelled => new(nameof(ImportOutcomeKind.Skipped), ImportReasons.Cancelled, null, nameof(OriginalAction.None)),
            _ => null,
        };
    }

    // An enum member's exact name: no numbers, no other casing.
    private static bool IsName<T>(string? text) where T : struct, Enum =>
        text is not null && Array.IndexOf(Enum.GetNames<T>(), text) >= 0;
}
