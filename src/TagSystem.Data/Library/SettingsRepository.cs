using System.Globalization;
using Microsoft.Data.Sqlite;
using TagSystem.Core.Library;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>
/// Settings as key/value rows; unknown keys, unparsable and out-of-range values are ignored (defaults apply), and a
/// location that is not a fully qualified path counts as unset.
/// </summary>
public sealed class SettingsRepository(SqliteDatabase db)
{
    /// <summary>A usable absolute path, or null (default location) when empty or relative.</summary>
    internal static string? ValidPath(string? p) => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p) ? p : null;

    /// <summary>
    /// Replaces invalid values with the defaults. Ranges: near-match distance 0..64, low-detail floor 0..16 (finite), pixel limit
    /// and animation work cap above 0, trash days at least 1; locations must be fully qualified.
    /// </summary>
    internal static LibrarySettings Normalize(LibrarySettings s)
    {
        var d = new LibrarySettings();
        return s with
        {
            FilesRoot = ValidPath(s.FilesRoot),
            BackupFolder = ValidPath(s.BackupFolder),
            NearMatchDistance = s.NearMatchDistance is >= 0 and <= 64 ? s.NearMatchDistance : d.NearMatchDistance,
            LowDetailFloor = s.LowDetailFloor is >= 0 and <= 16 ? s.LowDetailFloor : d.LowDetailFloor,
            PixelLimit = s.PixelLimit > 0 ? s.PixelLimit : d.PixelLimit,
            AnimationWorkCap = s.AnimationWorkCap > 0 ? s.AnimationWorkCap : d.AnimationWorkCap,
            TrashDays = s.TrashDays >= 1 ? s.TrashDays : d.TrashDays,
        };
    }

    /// <summary>The configured backup folder, readable before migrating once the <c>settings</c> table exists; else null.</summary>
    internal static string? ReadBackupFolder(SqliteConnection c)
    {
        if ((long)c.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='settings'").ExecuteScalar()! == 0) return null;
        return ValidPath(c.Cmd("SELECT value FROM settings WHERE key='backup_folder'").ExecuteScalar() as string);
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
        }));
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
