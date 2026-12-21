using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;

namespace Curio.App.ViewModels;

/// <summary>
/// The sentence a failed open gets on the start page, one per <see cref="OpenFailure"/>. Each says what happened and what
/// the user can do; the unreadable one carries the detail the host found.
/// </summary>
public static class HostNoticeText
{
    /// <summary>The start page's error for <paramref name="failure"/>, or null when there is nothing to say.</summary>
    public static string? For(OpenFailure failure, string? detail) => failure switch
    {
        OpenFailure.Locked => Strings.OpenFailedLocked,
        OpenFailure.TooNew => Strings.OpenFailedTooNew,
        OpenFailure.NotALibrary => Strings.OpenFailedNotALibrary,
        OpenFailure.AlreadyExists => Strings.OpenFailedAlreadyExists,
        OpenFailure.Unreadable => string.IsNullOrEmpty(detail)
            ? Strings.OpenFailedUnreadable
            : string.Format(CultureInfo.CurrentCulture, Strings.OpenFailedUnreadableDetail, detail),
        _ => null,
    };

    /// <summary>
    /// The sentence a <see cref="SyncFolderNotice"/> gets, one per <see cref="SyncHitKind"/>. The provider's own name is only
    /// ever inside it, and only when there is a name to give: a network drive and an unnamed cloud sync root get a sentence
    /// that says what the place is without naming it, so "Network" and "Cloud Files" are never shown as if they were a name.
    /// </summary>
    public static string SyncSentence(SyncFolderHit hit, SyncTarget target)
    {
        var database = target == SyncTarget.Database;
        return hit.Kind switch
        {
            SyncHitKind.NetworkDrive => database ? Strings.BannerSyncNetworkDatabaseWarning : Strings.BannerSyncNetworkFilesRootInfo,
            SyncHitKind.FolderName => string.Format(CultureInfo.CurrentCulture,
                database ? Strings.BannerSyncFolderDatabaseWarning : Strings.BannerSyncFolderFilesRootInfo, hit.Provider),
            SyncHitKind.CloudFilesSyncRoot when !HasName(hit.Provider) =>
                database ? Strings.BannerSyncCloudDatabaseWarning : Strings.BannerSyncCloudFilesRootInfo,
            _ => string.Format(CultureInfo.CurrentCulture,
                database ? Strings.BannerSyncDatabaseWarning : Strings.BannerSyncFilesRootInfo, hit.Provider),
        };
    }

    /// <summary>
    /// False for the placeholder names the detector hands out when it knows the place but not its product ("Cloud Files", or
    /// nothing at all): those name a kind of place, not a provider, so they never go into a sentence as a name.
    /// </summary>
    private static bool HasName(string provider) =>
        !string.IsNullOrWhiteSpace(provider) && !provider.Equals("Cloud Files", StringComparison.OrdinalIgnoreCase);

    /// <summary>The toast after a backup was restored and the library reopened, naming the backup.</summary>
    public static string RestoredToast(string backupName) => string.Format(CultureInfo.CurrentCulture, Strings.ToastRestored, backupName);

    /// <summary>The sentence a failed backup gets, with the host's detail in it.</summary>
    public static string BackupFailedSentence(string detail) =>
        string.Format(CultureInfo.CurrentCulture, Strings.BannerBackupFailed, detail);
}