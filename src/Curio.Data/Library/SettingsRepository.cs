using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Core.Library;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// Settings as key/value rows; unknown keys, unparsable and out-of-range values are ignored (defaults apply), and a
/// location that is not a fully qualified path, or a backup folder in a place the library empties, counts as unset.
/// Locations are kept as normalised full paths (<see cref="LibraryPaths.Normalize"/>). The files root is written only by a
/// files-root move (<c>MoveFilesRoot</c>, spec §3), never by <see cref="SaveAsync"/>.
/// </summary>
/// <param name="libraryRoot">The library folder (normalised), which the default locations and the backup-folder rule depend on.</param>
public sealed class SettingsRepository(SqliteDatabase db, string libraryRoot)
{
    /// <summary>
    /// <see cref="ArgumentException"/> message key from <see cref="SaveAsync"/>: the backup folder (the default one when none
    /// is set) is or lies inside the target of an unfinished files-root move, or the old root it is still cleaning up.
    /// </summary>
    public const string BackupFolderInMove = "settings.backup_folder.in_move";

    /// <summary>Message key from <see cref="ValidateBackupFolder"/>: the backup folder is not a fully qualified path.</summary>
    public const string BackupFolderInvalid = "settings.backup_folder.invalid";

    /// <summary>
    /// Message key from <see cref="ValidateBackupFolder"/>: the backup folder is or lies inside <c>.backup-tmp</c> (every file
    /// there is deleted before each backup) or the files root (with its <c>.staging</c> and <c>.trash</c>).
    /// </summary>
    public const string BackupFolderReserved = "settings.backup_folder.reserved";

    /// <summary>Raw row: the version of Curio that had the library last (<see cref="LibrarySession"/>).</summary>
    public const string LastVersionKey = "last_version";

    /// <summary>
    /// Raw row: <c>version|path</c> of the backup made before a version that has not finished opening the library yet
    /// (<see cref="LibrarySession"/>).
    /// </summary>
    internal const string VersionBackupKey = "version_backup";

    internal const string FilesRootKey = "files_root";

    internal const string BackupFolderKey = "backup_folder";

    /// <summary>Raw row: the target of a files-root move whose copy is unfinished (not switched yet).</summary>
    internal const string MovePendingKey = "files_root_move_pending";

    /// <summary>Raw row: the old root of a files-root move that switched but has old copies left to delete.</summary>
    internal const string MoveCleanupKey = "files_root_move_cleanup";

    /// <summary>Raw row: the user gave the unfinished move up; set until <c>MoveFilesRoot.AbandonPendingAsync</c> finished.</summary>
    internal const string MoveAbandonKey = "files_root_move_abandon";

    /// <summary>Raw row: the unfinished move's id, which its target's mark carries (<see cref="LibraryMarker"/>).</summary>
    internal const string MoveIdKey = "files_root_move_id";

    /// <summary>Raw row: the id the old root's mark must still carry for the cleanup to delete there; unset when it took none.</summary>
    internal const string MoveCleanupIdKey = "files_root_move_cleanup_id";

    /// <summary>
    /// Raw row, due whatever its value: files stored <c>unsupported</c> are to be analysed again even though the analyzer's
    /// capability has not changed (plan Task 6b), because their analysis found no capacity free in time
    /// (<see cref="Curio.Core.Import.ImageAnalysis.Busy"/>) or a re-analysis pass could not look at them. Every commit
    /// that stores such a file writes <c>1</c> in the same transaction (<c>ImportPipeline.CommitNew</c>, from
    /// <see cref="Curio.Data.Repositories.NewFile.ReanalysisDue"/>): an import, the library check's adoption of a stored file, and Import
    /// anyway (which sets it for every held SVG stored <c>unsupported</c>, as Import review keeps no Busy bit). A pass rewrites it as <c>pass</c> when it starts
    /// (<see cref="Maintenance.Reanalysis"/>), writes <c>1</c> at its end when a file needs another look, and otherwise removes
    /// the row only while it still holds <c>pass</c>: a <c>1</c> written meanwhile survives, and a pass that does not finish
    /// leaves the row due.
    /// </summary>
    public const string ReanalysisDueKey = "reanalysis_due";

    /// <summary>
    /// Set by <see cref="LibraryRestore"/> in the database it puts in place (the restore's time): the database is older than
    /// the files. While it is there nothing is deleted or purged, until
    /// <see cref="Maintenance.LibraryCheck.RepairStagingAsync"/> has brought the two together.
    /// </summary>
    internal const string RestoredAtKey = "restored_at";

    /// <summary>The library was restored from a backup at some time: stays for good.</summary>
    internal const string RestoredEverKey = "restored_ever";

    /// <summary>Where the files-root move that the restored backup had unfinished was going; that move is not continued.</summary>
    internal const string RestoredMoveKey = "restored_move";

    /// <summary>Smallest thumbnail cache cap kept (<see cref="LibrarySettings.ThumbCacheCapBytes"/>).</summary>
    public const long MinThumbCacheCapBytes = 256L << 20;

    /// <summary>Largest thumbnail cache cap kept (<see cref="LibrarySettings.ThumbCacheCapBytes"/>).</summary>
    public const long MaxThumbCacheCapBytes = 64L << 30;

    /// <summary>
    /// Replaces invalid values with the defaults. Ranges: near-match distance 0..64, low-detail floor 0..16 (finite), pixel limit
    /// and animation work cap above 0, trash days at least 1, thumbnail cache cap 256 MB..64 GB; locations must be fully qualified (<see cref="ValidBackupFolder"/>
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
            ThumbCacheCapBytes = s.ThumbCacheCapBytes is >= MinThumbCacheCapBytes and <= MaxThumbCacheCapBytes ? s.ThumbCacheCapBytes : d.ThumbCacheCapBytes,
        };
    }

    /// <summary>
    /// Why <paramref name="folder"/> would not be used as the backup folder, as a message key for the settings UI (M1b), or
    /// null when it would: <see cref="BackupFolderInvalid"/> or <see cref="BackupFolderReserved"/>. Null or blank means the
    /// default folder (<c>backups</c> in the library folder), which gets the same rule as any other: it is refused as
    /// reserved when the files root is, or holds, that folder. A files-root move never makes it so (it refuses such a target
    /// even while a custom backup folder is set), and the save still uses the default then; the check lets the UI warn. A save does not refuse these: such a folder counts as unset and the default
    /// applies, so the UI should ask first. (A save also refuses a folder inside an unfinished files-root move:
    /// <see cref="BackupFolderInMove"/>.) Paths follow Windows rules: case is ignored.
    /// </summary>
    /// <param name="libraryRoot">The library folder (<c>LibrarySession.Layout.LibraryRoot</c>).</param>
    /// <param name="filesRoot">The current files root (<c>LibrarySession.Layout.FilesRoot</c>).</param>
    public static string? ValidateBackupFolder(string libraryRoot, string filesRoot, string? folder)
    {
        ArgumentNullException.ThrowIfNull(libraryRoot);
        ArgumentNullException.ThrowIfNull(filesRoot);
        var library = LibraryPaths.Normalize(libraryRoot) ?? libraryRoot;
        var files = LibraryPaths.Normalize(filesRoot) ?? filesRoot;
        string backup;
        if (string.IsNullOrWhiteSpace(folder)) backup = LibraryPaths.DefaultLayout(library).BackupFolder;
        else if (LibraryPaths.Normalize(folder) is { } normalised) backup = normalised;
        else return BackupFolderInvalid;
        return LibraryPaths.IsSameOrInside(backup, LibraryPaths.DefaultLayout(library).BackupTempDir) || LibraryPaths.IsSameOrInside(backup, files)
            ? BackupFolderReserved
            : null;
    }

    /// <summary>
    /// The backup folder as a normalised full path, or null (the default) when <see cref="ValidateBackupFolder"/> names a
    /// reason not to use it. <c>MoveFilesRoot</c> refuses a target that would hold it.
    /// </summary>
    /// <param name="filesRoot">The configured files root (normalised), or null for the default one.</param>
    internal static string? ValidBackupFolder(string? folder, string libraryRoot, string? filesRoot) =>
        ValidateBackupFolder(libraryRoot, filesRoot ?? LibraryPaths.DefaultLayout(libraryRoot).FilesRoot, folder) is null
            ? LibraryPaths.Normalize(folder)
            : null;

    /// <summary>The configured backup folder (<see cref="ValidBackupFolder"/>), readable before migrating once the <c>settings</c> table exists; else null.</summary>
    internal static string? ReadBackupFolder(SqliteConnection c, string libraryRoot)
    {
        if (!HasTable(c)) return null;
        return ValidBackupFolder(Read(c, null, BackupFolderKey), libraryRoot, LibraryPaths.Normalize(Read(c, null, FilesRootKey)));
    }

    /// <summary>Whether the <c>settings</c> table is there: before migrating, it may not be.</summary>
    internal static bool HasTable(SqliteConnection c)
    {
        using var cmd = c.Cmd("SELECT count(*) FROM sqlite_master WHERE type='table' AND name='settings'");
        return (long)cmd.ExecuteScalar()! != 0;
    }

    /// <summary>The files root the DB has committed (normalised; the default one when none is set).</summary>
    internal static string CommittedFilesRoot(SqliteConnection c, SqliteTransaction? tx, string libraryRoot) =>
        LibraryPaths.Normalize(Read(c, tx, FilesRootKey)) ?? LibraryPaths.DefaultLayout(libraryRoot).FilesRoot;

    /// <summary>One raw settings row, or null.</summary>
    internal static string? Read(SqliteConnection c, SqliteTransaction? tx, string key)
    {
        using var cmd = c.Cmd("SELECT value FROM settings WHERE key=$k", tx).P("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>Sets one raw settings row.</summary>
    internal static void Put(SqliteConnection c, SqliteTransaction tx, string key, string value)
    {
        using var cmd = c.Cmd("INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
            .P("$k", key).P("$v", value);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Removes one raw settings row (unset: its default applies).</summary>
    internal static void Remove(SqliteConnection c, SqliteTransaction tx, string key)
    {
        using var cmd = c.Cmd("DELETE FROM settings WHERE key=$k", tx).P("$k", key);
        cmd.ExecuteNonQuery();
    }

    public Task<LibrarySettings> LoadAsync()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var c = db.OpenReader())
        using (var cmd = c.Cmd("SELECT key, value FROM settings"))
        using (var r = cmd.ExecuteReader())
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
            FilesRoot = S(FilesRootKey),
            BackupFolder = S(BackupFolderKey),
            NearMatchDistance = I("near_match_distance", d.NearMatchDistance),
            LowDetailFloor = D("low_detail_floor", d.LowDetailFloor),
            PixelLimit = L("pixel_limit", d.PixelLimit),
            AnimationWorkCap = L("animation_work_cap", d.AnimationWorkCap),
            TrashDays = I("trash_days", d.TrashDays),
            RememberDeleted = B("remember_deleted", d.RememberDeleted),
            DeleteOriginalsDefault = B("delete_originals_default", d.DeleteOriginalsDefault),
            ThumbCacheCapBytes = L("thumb_cache_cap", d.ThumbCacheCapBytes),
        }, libraryRoot));
    }

    /// <summary>
    /// Saves every setting except the files root, in one transaction, and returns them as saved. Invalid values are replaced
    /// by the defaults (<see cref="Normalize"/>). <see cref="LibrarySettings.FilesRoot"/> of <paramref name="s"/> is ignored:
    /// the stored files root is kept (and returned), because only a files-root move changes it (spec §3), so a snapshot
    /// taken before a move cannot point the library back at the old root.
    /// </summary>
    /// <exception cref="ArgumentException"><see cref="BackupFolderInMove"/> (followed by the parameter name): the backup folder
    /// would lie in an unfinished move's target, so the move could not go on, or in the old root it is cleaning up; nothing
    /// was saved.</exception>
    public Task<LibrarySettings> SaveAsync(LibrarySettings s)
    {
        ArgumentNullException.ThrowIfNull(s);
        return db.Writer.RunAsync((c, tx) =>
        {
            var saved = Normalize(s with { FilesRoot = Read(c, tx, FilesRootKey) }, libraryRoot);
            var backups = saved.BackupFolder ?? LibraryPaths.DefaultLayout(libraryRoot).BackupFolder;
            foreach (var key in new[] { MovePendingKey, MoveCleanupKey })
            {
                if (LibraryPaths.Normalize(Read(c, tx, key)) is { } moving && LibraryPaths.IsSameOrInside(backups, moving))
                    throw new ArgumentException(BackupFolderInMove, nameof(s));
            }

            void Set(string k, string? v)
            {
                if (v is null) Remove(c, tx, k);
                else Put(c, tx, k, v);
            }

            var inv = CultureInfo.InvariantCulture;
            Set(BackupFolderKey, saved.BackupFolder);
            Set("near_match_distance", saved.NearMatchDistance.ToString(inv));
            Set("low_detail_floor", saved.LowDetailFloor.ToString("R", inv));
            Set("pixel_limit", saved.PixelLimit.ToString(inv));
            Set("animation_work_cap", saved.AnimationWorkCap.ToString(inv));
            Set("trash_days", saved.TrashDays.ToString(inv));
            Set("remember_deleted", saved.RememberDeleted ? "1" : "0");
            Set("delete_originals_default", saved.DeleteOriginalsDefault ? "1" : "0");
            Set("thumb_cache_cap", saved.ThumbCacheCapBytes.ToString(inv));
            return saved;
        });
    }
}
