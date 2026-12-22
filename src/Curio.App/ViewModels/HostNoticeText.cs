using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Export;
using Curio.Data.Import;
using Curio.Data.Thumbs;

namespace Curio.App.ViewModels;

/// <summary>What the shell does when a banner's action is pressed.</summary>
public sealed record HostNoticeActions(Func<Task> RestoreBackup, Func<Task> RetryMove, Func<Task> AbandonMove, Func<string, Task> ResumeJobs,
    Func<Task> RecheckFilesRoot, Func<Task> LocateFilesRoot, Func<Task> UseFilesRootAnyway);

/// <summary>
/// A <see cref="HostNotice"/> as the banner the user sees: the sentence, the tone, whether it can be dismissed and its
/// actions. A notice without a sentence makes no banner: a resume, and the pauses that have their own handling
/// (<c>files_root_unavailable</c>: <see cref="FilesRootUnavailableNotice"/> says it) or no user-facing job type.
/// </summary>
public static class HostNoticeText
{
    public static string? Text(HostNotice notice) => notice switch
    {
        SyncFolderNotice sync => SyncText(sync.Hit, sync.Target),
        IntegrityNotice integrity => string.Format(CultureInfo.CurrentCulture, Strings.BannerIntegrity, integrity.Detail),
        TagRulesNotice => Strings.BannerTagRulesLoop,
        MovePendingNotice move => string.Format(CultureInfo.CurrentCulture, Strings.BannerMovePending, MoveErrorText.For(move.Error)),
        BackupFailedNotice backup => string.Format(CultureInfo.CurrentCulture, Strings.BannerBackupFailed, backup.Detail),
        FfmpegNotice => Strings.BannerFfmpeg,
        RestoredNotice restored => Restored(restored),
        MoveAbandonedNotice abandoned => Abandoned(abandoned.Target, abandoned.Unreachable, abandoned.Kept),
        FilesRootUnavailableNotice files => string.Format(CultureInfo.CurrentCulture,
            files.AnotherLibrary ? Strings.BannerFilesRootForeign : Strings.BannerFilesRoot, files.FilesRoot),
        PauseNotice { JobType: ImportPipeline.JobType, Reason: "disk_full" } => Strings.BannerPauseDiskFull,
        PauseNotice { JobType: ImportPipeline.JobType, Reason: JobScheduler.StoreErrorReason } => Strings.BannerPauseStoreError,
        PauseNotice { JobType: ThumbnailService.RebuildJobType, Reason: JobScheduler.StoreErrorReason } => Strings.BannerPauseRebuildStoreError,
        PauseNotice { JobType: PreviewLoopJob.JobType, Reason: JobScheduler.StoreErrorReason } => Strings.BannerPauseLoopStoreError,
        PauseNotice { JobType: ExportJob.JobType, Reason: ExportJob.DiskFullReason } => Strings.ExportBannerDiskFull,
        PauseNotice { JobType: ExportJob.JobType, Reason: ExportJob.TargetMissingReason } => Strings.ExportBannerTargetMissing,
        PauseNotice { JobType: ExportJob.JobType, Reason: JobScheduler.StoreErrorReason } => Strings.ExportBannerStoreError,
        _ => null,
    };

    private static string Restored(RestoredNotice r)
    {
        var parts = new List<string> { r.Complete ? Strings.BannerRestored : Strings.BannerRestoreUnfinished };
        if (r.Held > 0) parts.Add(r.Held == 1 ? Strings.BannerRestoredHeldOne : Format(Strings.BannerRestoredHeld, r.Held.ToString("N0", CultureInfo.CurrentCulture)));
        if (r.LiveAgain > 0) parts.Add(r.LiveAgain == 1 ? Strings.BannerRestoredLiveOne : Format(Strings.BannerRestoredLive, r.LiveAgain.ToString("N0", CultureInfo.CurrentCulture)));
        if (r.SetAside > 0) parts.Add(Strings.BannerRestoredSetAside);
        if (r.MoveTarget is { } target) parts.Add(Format(Strings.BannerRestoredMove, target));
        return string.Join(' ', parts);
    }

    /// <summary>What abandoning the move to <paramref name="target"/> came to, for the banner and the toast.</summary>
    public static string Abandoned(string target, bool unreachable, int? kept) => (unreachable, kept) switch
    {
        (true, _) => string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonUnreachable, target),
        (false, null) => string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonUnchecked, target),
        (false, 0) => string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonDone, target),
        (false, 1) => string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonKeptOne, target),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonKept, kept, target),
    };

    public static BannerTone Tone(HostNotice notice) => notice switch
    {
        SyncFolderNotice { Target: SyncTarget.Database } => BannerTone.Warning,
        SyncFolderNotice => BannerTone.Info,
        IntegrityNotice => BannerTone.Error,
        TagRulesNotice or MovePendingNotice or BackupFailedNotice or FfmpegNotice or FilesRootUnavailableNotice or PauseNotice => BannerTone.Warning,
        MoveAbandonedNotice { Unreachable: true } => BannerTone.Warning,
        RestoredNotice { Complete: false } => BannerTone.Warning,
        _ => BannerTone.Info,
    };

    public static bool Dismissable(HostNotice notice) => notice is BackupFailedNotice or FfmpegNotice or MoveAbandonedNotice or RestoredNotice;

    public static IReadOnlyList<BannerAction> Actions(HostNotice notice, HostNoticeActions actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        return notice switch
        {
            IntegrityNotice => [new BannerAction(Strings.BannerRestoreBackup, actions.RestoreBackup)],
            MovePendingNotice =>
            [
                new BannerAction(Strings.BannerMoveRetry, actions.RetryMove),
                new BannerAction(Strings.BannerMoveAbandon, actions.AbandonMove),
            ],
            FilesRootUnavailableNotice { AnotherLibrary: true } =>
            [
                new BannerAction(Strings.BannerFilesRootRetry, actions.RecheckFilesRoot),
                new BannerAction(Strings.BannerFilesRootLocate, actions.LocateFilesRoot),
            ],
            FilesRootUnavailableNotice =>
            [
                new BannerAction(Strings.BannerFilesRootRetry, actions.RecheckFilesRoot),
                new BannerAction(Strings.BannerFilesRootLocate, actions.LocateFilesRoot),
                new BannerAction(Strings.BannerFilesRootAnyway, actions.UseFilesRootAnyway),
            ],
            RestoredNotice { MoveTarget: not null } => [new BannerAction(Strings.BannerFilesRootLocate, actions.LocateFilesRoot)],
            PauseNotice { JobType: ExportJob.JobType } pause =>
                [new BannerAction(Strings.ExportBannerRetry, () => actions.ResumeJobs(pause.JobType))],
            PauseNotice pause => [new BannerAction(Strings.BannerResume, () => actions.ResumeJobs(pause.JobType))],
            _ => [],
        };
    }

    /// <summary>What makes two notices the same one (type and payload): equal notices are shown once.</summary>
    public static string Key(HostNotice notice) => notice.ToString() ?? notice.GetType().Name;

    private static string SyncText(SyncFolderHit hit, SyncTarget target)
    {
        var database = target == SyncTarget.Database;
        return hit.Kind switch
        {
            SyncHitKind.CloudFilesSyncRoot => Named(hit.Provider) is { } cloud
                ? Format(database ? Strings.BannerSyncDatabaseCloudFiles : Strings.BannerSyncFilesRootCloudFiles, cloud)
                : database ? Strings.BannerSyncDatabaseCloudFilesUnnamed : Strings.BannerSyncFilesRootCloudFilesUnnamed,
            SyncHitKind.KnownClient => Named(hit.Provider) is { } client
                ? Format(database ? Strings.BannerSyncDatabaseClient : Strings.BannerSyncFilesRootClient, client)
                : database ? Strings.BannerSyncDatabaseClientUnnamed : Strings.BannerSyncFilesRootClientUnnamed,
            SyncHitKind.NetworkDrive => database ? Strings.BannerSyncDatabaseNetwork : Strings.BannerSyncFilesRootNetwork,
            SyncHitKind.FolderName => Format(database ? Strings.BannerSyncDatabaseFolderName : Strings.BannerSyncFilesRootFolderName, hit.Provider),
            _ => database ? Strings.BannerSyncDatabaseNetwork : Strings.BannerSyncFilesRootNetwork,
        };
    }

    private static string Format(string format, string value) => string.Format(CultureInfo.CurrentCulture, format, value);

    // "Network" and "Cloud Files" are the detector's fallback names, not names a user would recognise: a sentence without a
    // name is better than one that calls the sync app "Network".
    internal static string? Named(string? provider) =>
        string.IsNullOrWhiteSpace(provider)
        || provider.Equals("Network", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("Cloud Files", StringComparison.OrdinalIgnoreCase)
            ? null
            : provider;
}
