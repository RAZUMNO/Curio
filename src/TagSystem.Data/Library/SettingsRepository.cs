using System.Globalization;
using TagSystem.Core.Library;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>Settings as key/value rows; unknown keys and unparsable values are ignored (defaults apply).</summary>
public sealed class SettingsRepository(SqliteDatabase db)
{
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

        return Task.FromResult(d with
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
        });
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
