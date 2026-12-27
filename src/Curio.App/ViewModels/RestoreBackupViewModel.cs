using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Data.Library;

namespace Curio.App.ViewModels;

/// <summary>
/// One line of the "Restore a backup" list: when (local time), how big, and whether an earlier restore replaced it or it was
/// made before another version.
/// </summary>
public sealed class BackupRow
{
    public BackupRow(BackupFile file, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(zone);
        File = file;
        var when = TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(file.TimeMs), zone).ToString("g", CultureInfo.CurrentCulture);
        Title = file.Kind switch
        {
            BackupKind.Replaced => string.Format(CultureInfo.CurrentCulture, Strings.RestoreReplacedOn, when),
            BackupKind.BeforeUpdate => string.Format(CultureInfo.CurrentCulture, Strings.RestoreBeforeVersion, file.Version, when),
            _ => when,
        };
        Size = InspectorViewModel.Size(file.Bytes);
    }

    public BackupFile File { get; }

    public string Title { get; }

    public string Size { get; }

    /// <summary>What a screen reader says for the line.</summary>
    public string Name => string.Format(CultureInfo.CurrentCulture, Strings.RestoreRowName, Title, Size);
}

/// <summary>The "Restore a backup" window: what can be restored (newest first), and which one is chosen.</summary>
public sealed partial class RestoreBackupViewModel : ObservableObject
{
    /// <param name="preferBeforeUpdate">Choose the newest backup made before an update, when there is one.</param>
    /// <param name="away">A backup folder that cannot be read: the window says so.</param>
    /// <param name="chooseOne">
    /// The window says why the newest was not restored by itself, and does not start at a database that a restore put
    /// aside.
    /// </param>
    public RestoreBackupViewModel(IReadOnlyList<BackupFile> backups, TimeZoneInfo? zone = null, bool preferBeforeUpdate = false,
        string? away = null, bool chooseOne = false)
    {
        ArgumentNullException.ThrowIfNull(backups);
        Rows = [.. backups.Select(b => new BackupRow(b, zone ?? TimeZoneInfo.Local))];
        Selected = (preferBeforeUpdate ? Rows.FirstOrDefault(r => r.File.Kind == BackupKind.BeforeUpdate) : null)
            ?? (chooseOne ? Rows.FirstOrDefault(r => r.File.Kind != BackupKind.Replaced) : null)
            ?? Rows.FirstOrDefault();
        AwayText = away is not null ? string.Format(CultureInfo.CurrentCulture, Strings.RestoreFolderAway, away)
            : chooseOne ? Strings.RestoreChooseOne
            : null;
    }

    /// <summary>Said above the list: why the user chooses here.</summary>
    public string? AwayText { get; }

    public bool IsAway => AwayText is not null;

    public IReadOnlyList<BackupRow> Rows { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRestore))]
    public partial BackupRow? Selected { get; set; }

    public bool CanRestore => Selected is not null;

    public bool IsEmpty => Rows.Count == 0;
}
