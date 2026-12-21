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
    /// The sentence a <see cref="SyncFolderNotice"/> gets. The provider's own name is only ever inside it: the words that name
    /// a kind of place on their own ("Network", "Cloud Files") are never shown as a name.
    /// </summary>
    public static string SyncSentence(SyncFolderHit hit, SyncTarget target) => target switch
    {
        SyncTarget.Database => string.Format(CultureInfo.CurrentCulture, Strings.BannerSyncDatabaseWarning, hit.Provider),
        _ => string.Format(CultureInfo.CurrentCulture, Strings.BannerSyncFilesRootInfo, hit.Provider),
    };

    /// <summary>The toast after a backup was restored and the library reopened, naming the backup.</summary>
    public static string RestoredToast(string backupName) => string.Format(CultureInfo.CurrentCulture, Strings.ToastRestored, backupName);

    /// <summary>The sentence a failed backup gets, with the host's detail in it.</summary>
    public static string BackupFailedSentence(string detail) =>
        string.Format(CultureInfo.CurrentCulture, Strings.BannerBackupFailed, detail);
}