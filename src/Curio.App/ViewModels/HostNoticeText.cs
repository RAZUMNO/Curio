using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;

namespace Curio.App.ViewModels;

/// <summary>What the shell does when a banner's action is pressed.</summary>
public sealed record HostNoticeActions(Func<Task> RestoreBackup, Func<Task> RetryMove, Func<Task> AbandonMove);

/// <summary>
/// A <see cref="HostNotice"/> as the banner the user sees: the sentence, the tone, whether it can be dismissed and its
/// actions. A notice without a sentence (the pause notices, which are Task 14's) makes no banner.
/// </summary>
public static class HostNoticeText
{
    public static string? Text(HostNotice notice) => notice switch
    {
        SyncFolderNotice sync => SyncText(sync.Hit, sync.Target),
        IntegrityNotice integrity => string.Format(CultureInfo.CurrentCulture, Strings.BannerIntegrity, integrity.Detail),
        MovePendingNotice move => string.Format(CultureInfo.CurrentCulture, Strings.BannerMovePending, move.Error),
        BackupFailedNotice backup => string.Format(CultureInfo.CurrentCulture, Strings.BannerBackupFailed, backup.Detail),
        FfmpegNotice => Strings.BannerFfmpeg,
        _ => null,
    };

    public static BannerTone Tone(HostNotice notice) => notice switch
    {
        SyncFolderNotice { Target: SyncTarget.Database } => BannerTone.Warning,
        SyncFolderNotice => BannerTone.Info,
        IntegrityNotice => BannerTone.Error,
        MovePendingNotice or BackupFailedNotice or FfmpegNotice => BannerTone.Warning,
        _ => BannerTone.Info,
    };

    public static bool Dismissable(HostNotice notice) => notice is BackupFailedNotice or FfmpegNotice;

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
    private static string? Named(string? provider) =>
        string.IsNullOrWhiteSpace(provider)
        || provider.Equals("Network", StringComparison.OrdinalIgnoreCase)
        || provider.Equals("Cloud Files", StringComparison.OrdinalIgnoreCase)
            ? null
            : provider;
}
