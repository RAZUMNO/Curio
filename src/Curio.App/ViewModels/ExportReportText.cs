using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Jobs;
using Curio.Data.Export;
using Curio.Data.Library;

namespace Curio.App.ViewModels;

/// <summary>What the Jobs panel and the toast say about an export.</summary>
public static class ExportReportText
{
    /// <summary>Why a job that has not ended writes nothing, or null when it runs.</summary>
    public static string? State(JobRecord job, string? pauseReason)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (ExportJob.IsSetAside(job))
            return job.LastError == ExportJob.DiskFullReason ? Strings.ExportPausedDiskFull : Strings.ExportPausedTargetMissing;
        return pauseReason switch
        {
            _ when job.State == JobState.Running => null,
            null => Strings.ExportWaiting,
            JobScheduler.StoreErrorReason => Strings.ExportPausedStoreError,
            LibrarySession.FilesRootUnavailableReason => Strings.ExportPausedFilesMissing,
            _ => Strings.ExportPaused,
        };
    }

    /// <summary>What the toast says when an export is set aside, for <paramref name="reason"/>.</summary>
    public static string SetAsideToast(string reason, string targetName) => string.Format(CultureInfo.CurrentCulture,
        reason == ExportJob.DiskFullReason ? Strings.ExportToastPausedDiskFull : Strings.ExportToastPausedTargetMissing, targetName);

    /// <summary>The report's lines: only what is not zero.</summary>
    public static IReadOnlyList<string> Headline(JobState state, ExportReport report, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (Failure(error) is { } why) return [why];
        var lines = Lines(report);
        if (state == JobState.Cancelled) return [Strings.ExportCancelled, .. lines];
        if (state == JobState.Failed) return [Strings.ExportFailed, .. lines];
        return lines.Count > 0 ? lines : [Strings.ExportNothingDone];
    }

    public static string Toast(JobState state, ExportReport report, string? error = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (Failure(error) is { } why) return why;
        if (state == JobState.Failed) return Strings.ExportFailed;
        if (state == JobState.Cancelled)
        {
            var finished = report.Exported + report.AlreadyThere + report.Renamed;
            return finished switch
            {
                0 => Strings.ExportToastCancelledNone,
                1 => Strings.ExportToastCancelledOne,
                _ => string.Format(CultureInfo.CurrentCulture, Strings.ExportToastCancelledMany, finished),
            };
        }

        var lines = Lines(report);
        return lines.Count == 0
            ? Strings.ExportToastNothing
            : string.Format(CultureInfo.CurrentCulture, Strings.ExportToast, string.Join(", ", lines));
    }

    /// <summary>Why a file is a problem, from <see cref="ExportProblem.Outcome"/> and <see cref="ExportProblem.Detail"/>.</summary>
    public static string Reason(string outcome, string? detail) => outcome switch
    {
        ExportJob.Missing => Strings.ExportReasonMissing,
        ExportJob.Damaged => Strings.ExportReasonDamaged,
        ExportJob.InTrash => Strings.ExportReasonInTrash,
        ExportJob.Gone => Strings.ExportReasonGone,
        "text_failed" => Strings.ExportReasonTextFailed,
        _ => detail switch
        {
            ExportJob.OutsideTarget => Strings.ExportReasonOutside,
            ExportJob.NotAFolder => Strings.ExportReasonNotAFolder,
            ExportJob.NameTaken => Strings.ExportReasonNameTaken,
            ExportJob.BadName => Strings.ExportReasonBadName,
            ExportPlanner.PathTooLong => Strings.ExportReasonPathTooLong,
            ExportJob.AccessDenied => Strings.ExportReasonAccessDenied,
            ExportJob.IoFailed => Strings.ExportReasonIo,
            ExportJob.TooLarge => Strings.ExportReasonTooLarge,
            _ => Strings.ExportReasonOther,
        },
    };

    // A failure with a reason of its own: nothing was written.
    private static string? Failure(string? error) => error switch
    {
        ExportJob.FolderGoneReason => Strings.ExportFolderGone,
        ExportJob.PatternInvalidReason => Strings.ExportPatternGone,
        _ => null,
    };

    private static List<string> Lines(ExportReport r)
    {
        var lines = new List<string>();
        Add(r.Exported, Strings.ExportLineExported);
        Add(r.AlreadyThere, Strings.ExportLineAlreadyThere);
        Add(r.Renamed, Strings.ExportLineRenamed);
        Add(r.Missing, Strings.ExportLineMissing);
        Add(r.Damaged, Strings.ExportLineDamaged);
        Add(r.InTrash, Strings.ExportLineInTrash);
        Add(r.Failed, Strings.ExportLineFailed);
        Add(r.TextWritten, Strings.ExportLineTextWrittenMany, Strings.ExportLineTextWrittenOne);
        Add(r.TextLeftAlone, Strings.ExportLineTextLeftMany, Strings.ExportLineTextLeftOne);
        return lines;

        void Add(int count, string many, string? one = null)
        {
            if (count > 0) lines.Add(count == 1 && one is not null ? one : string.Format(CultureInfo.CurrentCulture, many, count));
        }
    }
}
