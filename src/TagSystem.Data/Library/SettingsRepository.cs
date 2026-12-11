using System.Globalization;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Library;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>
/// Settings as key/value rows; unknown keys, unparsable and out-of-range values are ignored (defaults apply), and a
/// location that is not a fully qualified path, or a backup folder in a place the library empties, counts as unset.
/// Locations are kept as normalised full paths (<see cref="LibraryPaths.Normalize"/>).
/// </summary>
/// <param name="libraryRoot">The library folder, which the default locations and the backup-folder rule depend on.</param>
public sealed class SettingsRepository(SqliteDatabase db, string libraryRoot)
{
    /// <summary>
    /// Replaces invalid values with the defaults. Ranges: near-match distance 0..64, low-detail floor 0..16 (finite), pixel limit
    /// and animation work cap above 0, trash days at least 1; locations must be fully qualified (<see cref="ValidBackupFolder"/>
    /// for the backup folder's further rule).
    /// </summary>
    internal static LibrarySettings Normalize(LibrarySettings s, string libraryRoot)
    {
        var d = new LibrarySettings();
        var filesRoot = LibraryPaths.Normalize(s.FilesRoot);
        return s with
        {
            FilesRoot = filesRoot,
            BackupFolder = ValidBackupFolder(s.BackupFolder, libraryRoot, filesRoot),
            NearMatchDistance = s.NearMatchDistance is >= 0 and <= 64 ? s.NearMatchDistance : d.NearMatchDistance,
            LowDetailFloor = s.LowDetailFloor is >= 0 and <= 16 ? s.LowDetailFloor : d.LowDetailFloor,
            PixelLimit = s.PixelLimit > 0 ? s.PixelLimit : d.PixelLimit,
            AnimationWorkCap = s.AnimationWorkCap > 0 ? s.AnimationWorkCap : d.AnimationWorkCap,
            TrashDays = s.TrashDays >= 1 ? s.TrashDays : d.TrashDays,
        };
    }

    /// <summary>
    /// The backup folder as a normalised full path, or null (the default) when it is not fully qualified, or is or lies inside
    /// <c>.backup-tmp</c> (every file there is deleted before each backup) or the files root (with its <c>.staging</c> and
    /// <c>.trash</c>), which holds the library's own files; <c>MoveFilesRoot</c> refuses a target that would hold it.
    /// </summary>
    /// <param name="filesRoot">The configured files root (normalised), or null for the default one.</param>
    internal static string? ValidBackupFolder(string? folder, string libraryRoot, string? filesRoot)
    {
        if (LibraryPaths.Normalize(folder) is not { } backup) return null;
        var defaults = LibrarySession.DefaultLayout(libraryRoot);
        var reserved = new[] { defaults.BackupTempDir, filesRoot ?? defaults.FilesRoot };
        return reserved.Any(r => LibraryPaths.IsSameOrInside(backup, r)) ? null : backup;
    }

    /// <summary>The configured backup folder (<see cref="ValidBackupFolder"/>), readable before migrating once the <c>settings</c> table exists; else null.</summary>
    internal static string? ReadBackupFolder(SqliteConnection c, string libraryRoot)
    {
        if ((long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='settings'").ExecuteScalar()! == 0) return null;
        var folder = c.Cmd("SELECT value FROM settings WHERE key='backup_folder'").ExecuteScalar() as string;
        var filesRoot = LibraryPaths.Normalize(c.Cmd("SELECT value FROM settings WHERE key='files_root'").ExecuteScalar() as string);
        return ValidBackupFolder(folder, libraryRoot, filesRoot);
    }

    public Task<LibrarySettings> LoadAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var c = db.OpenReader())
        using (var r = c.Cmd("SELECT key, value FROM settings").ExecuteReader())
        {
            while (r.Read()) map[r.GetString(0)] = r.GetString(1);
        }

        var inv = CultureInfo.InvariantCulture;
        var d = new LibrarySettings();
        string? S(string k) => map.TryGetValue(k, out var v) ? v : null;
        int I(string k, int def) => int.TryParse(S(k), NumberStyles.Integer, inv, out var v) ? v : def;
        long L(string k, long def) => long.TryParse(S(k), NumberStyles.Integer, inv, out var v) ? v : def;
        double D(string k, double def) => double.TryParse(S(k), NumberStyles.Float, inv, out var v) && double.IsFinite(v) ? v : def;
        bool B(string k, bool def) => S(k) switch { "1" => true, "0" => false, _ => def };

        return Task.FromResult(Normalize(d with
        {
            FilesRoot = S("files_root"),
            BackupFolder = S("backup_folder"),
            NearMatchDistance = I("near_match_distance", d.NearMatchDistance),
            LowDetailFloor = D("low_detail_floor", d.LowDetailFloor),
            PixelLimit = L("pixel_limit", d.PixelLimit),
            AnimationWorkCap = L("animation_work_cap", d.AnimationWorkCap),
            TrashDays = I("trash_days", d.TrashDays),
            RememberDeleted = B("remember_deleted", d.RememberDeleted),
            DeleteOriginalsDefault = B("delete_originals_default", d.DeleteOriginalsDefault),
        }, libraryRoot));
    }

    public Task SaveAsync(LibrarySettings s) => db.Writer.RunAsync((c, tx) =>
    {
        void Put(string k, string? v)
        {
            if (v is null) c.Cmd("DELETE FROM settings WHERE key=$k", tx).P("$k", k).ExecuteNonQuery();
            else c.Cmd("INSERT INTO settings(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
                  .P("$k", k).P("$v", v).ExecuteNonQuery();
        }

        var inv = CultureInfo.InvariantCulture;
        Put("files_root", s.FilesRoot);
        Put("backup_folder", s.BackupFolder);
        Put("near_match_distance", s.NearMatchDistance.ToString(inv));
        Put("low_detail_floor", s.LowDetailFloor.ToString("R", inv));
        Put("pixel_limit", s.PixelLimit.ToString(inv));
        Put("animation_work_cap", s.AnimationWorkCap.ToString(inv));
        Put("trash_days", s.TrashDays.ToString(inv));
        Put("remember_deleted", s.RememberDeleted ? "1" : "0");
        Put("delete_originals_default", s.DeleteOriginalsDefault ? "1" : "0");
        return 0;
    });
}
