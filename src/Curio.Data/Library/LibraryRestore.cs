using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Time;
using Curio.Data.Migrations;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// A restore stopped with <c>library.db</c> set aside and the checked copy of <see cref="Backup"/> not yet in its place,
/// and moving things back failed too. The next open of the library finishes it (<see cref="LibraryRestore"/>).
/// </summary>
public sealed class RestoreUnfinishedException(string backup, Exception inner) : IOException(inner.Message, inner)
{
    /// <summary>The file name of the database being restored.</summary>
    public string Backup { get; } = backup;
}

/// <summary>
/// Puts a backup, or a database an earlier restore put aside, in place of the library database (spec §9, §9.1). Run it with
/// the library closed: it takes the library lock itself. The source is copied beside <c>library.db</c> (with its <c>-wal</c>,
/// if it has one), flushed and checked (<c>quick_check</c>, ours, not from a newer Curio or an early test version), made
/// complete by itself and only then given the name that says so (<c>library.db.restore-tmp</c>); then
/// <c>library.db</c> and its <c>-wal</c> and <c>-shm</c> are renamed to <c>library-replaced-&lt;UTC stamp&gt;.db</c> (the user
/// chose the source) or <c>library-damaged-&lt;UTC stamp&gt;.db</c> (the newest backup over a damaged database) beside it,
/// never deleted; then the copy is renamed to <c>library.db</c>. A crash between those renames is finished at the next open
/// (<see cref="FinishInterrupted"/>). Start-up repair and the library check bring the files and the restored rows together
/// when it opens, and <c>thumbs.db</c> regenerates what no longer matches.
/// <para>
/// The source is older than the files, so before it is put in place it is told so (<see cref="SettingsRepository.RestoredAtKey"/>:
/// the next open deletes nothing until it has looked at every file the database may not know of), its Trash countdown starts
/// again, its waiting jobs are cancelled, and its unfinished files-root move or clean-up is dropped, never to be resumed.
/// It takes over the files folder and backup folder of the database it replaces, when that one can be read.
/// </para>
/// </summary>
public static class LibraryRestore
{
    /// <summary><see cref="FileNotFoundException"/> message: the backup folder holds no backup; nothing was changed.</summary>
    public const string NoBackup = "restore.no_backup";

    /// <summary><see cref="InvalidDataException"/> message: there are backups, and none of them is a whole database;
    /// nothing was changed.</summary>
    public const string NoUsableBackup = "restore.no_usable_backup";

    /// <summary><see cref="InvalidDataException"/> message: the chosen database was written by a newer Curio; nothing was
    /// changed.</summary>
    public const string TooNew = "restore.too_new";

    /// <summary><see cref="InvalidDataException"/> message: the chosen database is from an early test version of Curio; nothing
    /// was changed.</summary>
    public const string TooOld = "restore.too_old";

    /// <summary><see cref="FileNotFoundException"/> message: a backup folder cannot be read, and newer backups may be in it
    /// than in the other one; nothing was changed.</summary>
    public const string FolderAway = "restore.folder_away";

    /// <summary><see cref="FileNotFoundException"/> message: which backup is this library's newest cannot be told (its
    /// settings or its id cannot be read, or a shared folder holds backups that carry none); the user chooses
    /// (<see cref="List"/>). Nothing was changed.</summary>
    public const string Choose = "restore.choose";

    // The copy while it is made, and once it is checked, marked and complete.
    private const string CopySuffix = ".restore-copy", TempSuffix = ".restore-tmp";
    private const string DamagedPrefix = "library-damaged", ReplacedPrefix = "library-replaced";

    // In the prepared copy: the name the database it replaces gets, so that an interrupted restore can be finished. The
    // open of the library removes it.
    internal const string AsideKey = "restored_aside";

    // SQLITE_ERROR (a table is missing: an empty file is a valid, empty database), SQLITE_CORRUPT, SQLITE_NOTADB.
    private const int SqliteError = 1, SqliteCorrupt = 11, SqliteNotADatabase = 26;

    /// <summary>Restores (see the class remarks) and returns the restored backup's file name.</summary>
    /// <param name="olderThan">A backup's file name (one restored before that still does not open): only older ones are
    /// looked at.</param>
    /// <exception cref="LibraryInUseException">The library is open; nothing was changed.</exception>
    /// <exception cref="FileNotFoundException"><see cref="NoBackup"/>: there is no backup in the folder it looked in, which is the
    /// exception's <see cref="FileNotFoundException.FileName"/> (the damaged database's configured backup folder, or the default
    /// <c>backups</c> when that cannot be read; a configured folder on a missing drive is not replaced by the default); nothing
    /// was changed. Or <see cref="FolderAway"/>: the configured folder or the default one cannot be read while the other holds
    /// backups; the user chooses then (<see cref="List"/>). The <see cref="FileNotFoundException.FileName"/> is that folder.
    /// Or <see cref="Choose"/>, likewise.</exception>
    /// <exception cref="InvalidDataException"><see cref="NoUsableBackup"/>.</exception>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: copying or renaming failed. A failure before the
    /// renames leaves <c>library.db</c> as it was and deletes the copy (best effort); a failure of any rename puts back what had
    /// moved. The copy that then stays beside the library is deleted by its next open.</exception>
    /// <exception cref="RestoreUnfinishedException">A rename failed and so did putting back: the next open finishes.</exception>
    /// <exception cref="SqliteException">The database to be replaced cannot be read for another reason than damage (busy,
    /// I/O); nothing was changed.</exception>
    public static Task<string> RestoreNewestAsync(string libraryRoot, IFileStore files, IClock clock, string? olderThan = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() => Restore(libraryRoot, files, clock, olderThan));
    }

    /// <summary>
    /// What can be restored over a library that is not open (<see cref="BackupService.List"/>, with the backup folder its
    /// database names). Reads folders: call it off the UI thread.
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>, as <see cref="BackupService.List"/>.</exception>
    /// <exception cref="SqliteException">The database cannot be read for another reason than damage.</exception>
    public static IReadOnlyList<BackupFile> List(string libraryRoot, IFileStore files)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentNullException.ThrowIfNull(files);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        return BackupService.List(files, layout.WithBackupFolder(ConfiguredBackupFolder(files, root, layout) ?? layout.BackupFolder));
    }

    /// <summary>
    /// The backup folder of the library that cannot be read now (a configured one that is not there, say on an unplugged
    /// drive); null when all can. Reads folders: call it off the UI thread.
    /// </summary>
    public static string? BackupFolderAway(string libraryRoot, IFileStore files)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentNullException.ThrowIfNull(files);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        return Away(files, ConfiguredBackupFolder(files, root, layout) ?? layout.BackupFolder, layout.BackupFolder);
    }

    // The default folder that is not there was never needed; a configured one that is not there may hold the newest.
    private static string? Away(IFileStore files, string configured, string usual)
    {
        var own = LibraryPaths.SamePath(configured, usual);
        if (!own && !Directory.Exists(configured)) return configured;
        foreach (var folder in own ? [usual] : new[] { configured, usual })
        {
            try
            {
                _ = files.Enumerate(folder).Any();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Restore: '{folder}' cannot be read: {e.Message}");
                return folder;
            }
        }

        return null;
    }

    /// <summary>
    /// Restores <paramref name="backupPath"/>, one of <see cref="BackupService.List"/> (see the class remarks), and returns
    /// its file name. The database it replaces stays as <c>library-replaced-…</c>.
    /// </summary>
    /// <exception cref="LibraryInUseException">The library is open; nothing was changed.</exception>
    /// <exception cref="FileNotFoundException"><see cref="NoBackup"/>: the path is not one of the listed files (or is no
    /// longer there); nothing was changed.</exception>
    /// <exception cref="InvalidDataException"><see cref="NoUsableBackup"/> (damaged, or not a Curio library database),
    /// <see cref="TooNew"/> or <see cref="TooOld"/>; nothing was changed.</exception>
    /// <exception cref="IOException">As for <see cref="RestoreNewestAsync"/>.</exception>
    public static Task<string> RestoreAsync(string libraryRoot, string backupPath, IFileStore files, IClock clock)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentException.ThrowIfNullOrEmpty(backupPath);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() => RestoreChosen(libraryRoot, backupPath, files, clock));
    }

    private static string Restore(string libraryRoot, IFileStore files, IClock clock, string? olderThan)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        using var lck = LibraryLock.Acquire(layout.LockFile);
        FinishInterrupted(files, layout);
        var folder = ConfiguredBackupFolder(files, root, layout);
        if (folder is null)
        {
            // Newer backups may be in a folder nobody can name now.
            var usual = layout.BackupFolder;
            throw new FileNotFoundException(BackupService.NewestFirst(files, usual).Any() ? Choose : NoBackup, usual);
        }

        // A backup falls back to the default folder, so the newest may be in either.
        List<string> folders = LibraryPaths.SamePath(folder, layout.BackupFolder) ? [folder] : [folder, layout.BackupFolder];
        if (folders.Count > 1 && Away(files, folder, layout.BackupFolder) is { } away)
        {
            var other = LibraryPaths.SamePath(away, folder) ? layout.BackupFolder : folder;
            if (BackupService.NewestFirst(files, other).Any()) throw new FileNotFoundException(FolderAway, away);
            throw new FileNotFoundException(NoBackup, folder);
        }

        var backups = BackupService.NewestFirst(files, folders, olderThan).ToList();
        // Others may put backups into a folder that is not the default one: from there only this library's own are taken.
        var unsure = false;
        if (BackupService.IsShared(layout.WithBackupFolder(folder)))
        {
            var id = BackupService.IdOfLibrary(layout.LibraryDb);
            if (id is null && backups.Count > 0) throw new FileNotFoundException(Choose, folder);
            var own = false;
            backups.RemoveAll(path =>
            {
                if (!LibraryPaths.SamePath(Path.GetDirectoryName(path)!, folder)) return false;
                var owner = BackupService.OwnerOf(path);
                if (owner is not null && owner == id) own = true;
                else if (owner is null) unsure = true;
                return owner is null || owner != id;
            });
            // One without an id may be this library's newest.
            if (unsure && !own) throw new FileNotFoundException(Choose, folder);
        }

        if (backups.Count == 0) throw new FileNotFoundException(NoBackup, folder);
        return PutInPlace(files, layout, clock, DamagedPrefix, (temp, aside, today) =>
            backups.FirstOrDefault(b => TryPrepare(files, b, temp, clock.NowMs, aside, today) is null)
            ?? throw (unsure ? new FileNotFoundException(Choose, folder) : new InvalidDataException(NoUsableBackup)));
    }

    private static string RestoreChosen(string libraryRoot, string backupPath, IFileStore files, IClock clock)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        using var lck = LibraryLock.Acquire(layout.LockFile);
        FinishInterrupted(files, layout);
        var asked = Path.GetFullPath(backupPath);
        var listed = List(root, files);
        var backup = listed.FirstOrDefault(b => string.Equals(Path.GetFullPath(b.Path), asked, StringComparison.Ordinal))?.Path
                     ?? throw new FileNotFoundException(NoBackup, backupPath);
        return PutInPlace(files, layout, clock, ReplacedPrefix, (temp, aside, today) =>
            TryPrepare(files, backup, temp, clock.NowMs, aside, today) is { } reason ? throw new InvalidDataException(reason) : backup);
    }

    // What follows the choice of the source, under the lock. prepare leaves the checked and marked copy at temp and returns
    // the source's path.
    private static string PutInPlace(IFileStore files, LibraryLayout layout, IClock clock, string prefix,
        Func<string, string, Folders?, string> prepare)
    {
        var temp = TempFile(layout);
        var aside = FreeAsideName(files, layout.LibraryRoot, prefix, clock);
        string backup;
        try
        {
            backup = prepare(temp, Path.GetFileName(aside), TodaysFolders(files, layout));   // read before any rename
        }
        catch
        {
            DeleteLeftovers(files, layout);
            throw;
        }

        try
        {
            // A rename that fails after another succeeded (an antivirus or indexer holds the -wal) leaves the database split
            // from its journal: PutBack moves back whatever did move, so none of the three stays under the other name.
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (files.Exists(layout.LibraryDb + suffix)) files.MoveAtomic(layout.LibraryDb + suffix, aside + suffix);
            }

            files.MoveAtomic(temp, layout.LibraryDb);
        }
        catch (Exception e)
        {
            PutBack(files, layout.LibraryDb, aside);   // never leave the library without its database
            if (e is IOException or UnauthorizedAccessException && !files.Exists(layout.LibraryDb) && files.Exists(aside))
            {
                throw new RestoreUnfinishedException(Path.GetFileName(backup), e);
            }

            throw;
        }

        return Path.GetFileName(backup);
    }

    internal static string TempFile(LibraryLayout layout) => layout.LibraryDb + TempSuffix;

    /// <summary>
    /// Finishes a restore that stopped after <c>library.db</c> was renamed and before the copy took its name (a crash, or
    /// renames that kept failing): what is left of the old database's <c>-wal</c> and <c>-shm</c> joins it, and the copy
    /// becomes <c>library.db</c>. Only when the database set aside is there, the proof that the first rename happened: a copy
    /// left by a restore that changed nothing is never installed. While <c>library.db</c> is there, whatever a restore left
    /// beside it is deleted (best effort). Call it under the library lock, before anything looks at <c>library.db</c>.
    /// </summary>
    internal static void FinishInterrupted(IFileStore files, LibraryLayout layout)
    {
        if (files.Exists(layout.LibraryDb))
        {
            DeleteLeftovers(files, layout);
            return;
        }

        var temp = TempFile(layout);
        if (!files.Exists(temp) || PreparedAside(temp) is not { } name) return;
        var aside = Path.Combine(layout.LibraryRoot, name);
        if (!files.Exists(aside)) return;
        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            // A journal left beside the new database would be read as its own.
            if (files.Exists(layout.LibraryDb + suffix)) files.MoveAtomic(layout.LibraryDb + suffix, aside + suffix);
        }

        files.MoveAtomic(temp, layout.LibraryDb);
        Trace.TraceWarning($"Restore: a restore that was cut short is finished; the replaced database is '{aside}'.");
    }

    private static string? PreparedAside(string temp)
    {
        try
        {
            if (!IsWhole(temp)) return null;
            using var c = Open(temp, SqliteOpenMode.ReadWrite);
            var name = SettingsRepository.Read(c, null, AsideKey);
            return name is not null && BackupService.ReplacedName().IsMatch(name) ? name : null;
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            Trace.TraceWarning($"Restore: the leftover copy '{temp}' is damaged: {e.Message}");
            return null;
        }
    }

    private static bool IsDamage(SqliteException e) => e.SqliteErrorCode is SqliteError or SqliteCorrupt or SqliteNotADatabase;

    private static SqliteConnection Open(string database, SqliteOpenMode mode)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, Mode = mode, Pooling = false }.ToString());
        try
        {
            c.Open();
            return c;
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }

    // Copies the source to the temporary file, checks it and marks it restored. Null when done; else why it is not a database
    // to restore (NoUsableBackup, TooNew or TooOld). Anything else that goes wrong (a full disk, a drive that fails) is the restore's
    // failure, not a reason to fall back to an older backup.
    private static string? TryPrepare(IFileStore files, string backup, string temp, long now, string aside, Folders? today)
    {
        // Made under another name: what stands at temp is always a finished copy, whatever the source carried.
        var copy = temp[..^TempSuffix.Length] + CopySuffix;
        DeleteTemp(files, temp);
        DeleteTemp(files, copy);
        Copy(files, backup, copy);
        if (files.Exists(backup + "-wal")) Copy(files, backup + "-wal", copy + "-wal");   // its last changes

        var reason = NoUsableBackup;
        try
        {
            if (IsWhole(copy))
            {
                var version = UserVersion(copy);
                if (version > Migrator.Newest(LibrarySession.LibraryMigrations))
                {
                    reason = TooNew;
                }
                else if (version > 0 && version < Migrator.Oldest(LibrarySession.LibraryMigrations) && IsLibrary(copy))
                {
                    reason = TooOld;
                }
                else if (version > 0)
                {
                    MarkRestored(copy, now, aside, today, aside.StartsWith(DamagedPrefix, StringComparison.Ordinal));
                    files.MoveAtomic(copy, temp);
                    return null;
                }
            }

            Trace.TraceWarning($"Restore: '{backup}' cannot be used ({reason}).");
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            Trace.TraceWarning($"Restore: '{backup}' cannot be used ({e.Message}).");
        }

        DeleteTemp(files, copy);
        return reason;
    }

    private static void Copy(IFileStore files, string from, string to)
    {
        using var src = files.OpenRead(from);
        using var dst = files.CreateNew(to);
        src.CopyTo(dst);
        files.Flush(dst);
    }

    private static void DeleteTemp(IFileStore files, string temp)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            if (files.Exists(temp + suffix)) files.Delete(temp + suffix);
        }
    }

    // Best effort: what stays is tried again by the next open or restore, and must not hide the failure that is propagating.
    private static void DeleteLeftovers(IFileStore files, LibraryLayout layout)
    {
        foreach (var path in new[] { TempFile(layout), layout.LibraryDb + CopySuffix })
        {
            try
            {
                DeleteTemp(files, path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Restore: the leftover '{path}' could not be deleted: {e.Message}");
            }
        }
    }

    private static bool IsWhole(string database)
    {
        using var c = Open(database, SqliteOpenMode.ReadWrite);
        using var cmd = c.Cmd("PRAGMA quick_check(1)");
        return cmd.ExecuteScalar() is "ok";
    }

    // Tables every Curio library has had: without them a low version is some other program's.
    private static bool IsLibrary(string database)
    {
        using var c = Open(database, SqliteOpenMode.ReadWrite);
        using var cmd = c.Cmd("SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('settings', 'files')");
        return (long)cmd.ExecuteScalar()! == 2;
    }

    private static long UserVersion(string database)
    {
        using var c = Open(database, SqliteOpenMode.ReadWrite);
        using var cmd = c.Cmd("PRAGMA user_version");
        return (long)cmd.ExecuteScalar()!;
    }

    private sealed record Folders(string? FilesRoot, string? BackupFolder);

    // Where the database about to be replaced says the files and the backups are; null when there is none or it is damaged.
    private static Folders? TodaysFolders(IFileStore files, LibraryLayout layout)
    {
        if (!files.Exists(layout.LibraryDb)) return null;
        try
        {
            using var c = Open(layout.LibraryDb, SqliteOpenMode.ReadOnly);
            return new Folders(SettingsRepository.Read(c, null, SettingsRepository.FilesRootKey),
                SettingsRepository.Read(c, null, SettingsRepository.BackupFolderKey));
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            Trace.TraceWarning($"Restore: the folders of the replaced database cannot be read ({e.Message}); the backup's are kept.");
            return null;
        }
    }

    // Committed (and so flushed by SQLite) in the temporary copy: the database never appears in place without it.
    private static void MarkRestored(string database, long now, string aside, Folders? today, bool damaged)
    {
        using var c = Open(database, SqliteOpenMode.ReadWrite);
        using var tx = c.BeginTransaction();
        var stamp = now.ToString(CultureInfo.InvariantCulture);
        SettingsRepository.Put(c, tx, SettingsRepository.RestoredAtKey, stamp);
        SettingsRepository.Put(c, tx, SettingsRepository.RestoredEverKey, stamp);
        using (var cmd = c.Cmd("UPDATE files SET trashed_at = $now WHERE status = 'trashed'", tx).P("$now", now)) cmd.ExecuteNonQuery();
        using (var cmd = c.Cmd("UPDATE jobs SET state = 'cancelled', updated_at = $now WHERE state IN ('queued', 'running')", tx).P("$now", now))
            cmd.ExecuteNonQuery();
        // Where the backup's unfinished move was going is worth telling over a damaged database (M1b): the files may be there.
        // A backup the user chose over a database that opens takes today's folders, and says nothing of an old move.
        var moving = SettingsRepository.Read(c, tx, SettingsRepository.MovePendingKey)
                     ?? SettingsRepository.Read(c, tx, SettingsRepository.MoveCleanupKey);
        var tell = moving is not null && (today is null || (damaged && !string.Equals(moving, today.FilesRoot, StringComparison.OrdinalIgnoreCase)));
        if (tell) SettingsRepository.Put(c, tx, SettingsRepository.RestoredMoveKey, moving!);
        else SettingsRepository.Remove(c, tx, SettingsRepository.RestoredMoveKey);
        if (today is not null)
        {
            foreach (var (key, value) in new[]
                     {
                         (SettingsRepository.FilesRootKey, today.FilesRoot), (SettingsRepository.BackupFolderKey, today.BackupFolder),
                     })
            {
                if (value is null) SettingsRepository.Remove(c, tx, key);
                else SettingsRepository.Put(c, tx, key, value);
            }
        }

        SettingsRepository.Put(c, tx, AsideKey, aside);
        foreach (var key in new[]
                 {
                     SettingsRepository.MovePendingKey, SettingsRepository.MoveCleanupKey, SettingsRepository.MoveAbandonKey,
                     SettingsRepository.MoveIdKey, SettingsRepository.MoveCleanupIdKey, SettingsRepository.VersionBackupKey,
                 })
        {
            SettingsRepository.Remove(c, tx, key);
        }

        tx.Commit();

        // A replaced database brought its -wal: everything goes into the one file that is renamed.
        using var checkpoint = c.Cmd("PRAGMA wal_checkpoint(TRUNCATE)");
        using var r = checkpoint.ExecuteReader();
        if (r.Read() && r.GetInt64(0) != 0) throw new IOException($"The restored copy '{database}' could not be completed.");
    }

    // Best effort: the database set aside and its journal files go back where they were. The -wal goes first and library.db
    // last: library.db must never be in place without the -wal that holds its last changes. When that one cannot be moved,
    // library.db stays aside and the next open finishes the restore.
    private static void PutBack(IFileStore files, string libraryDb, string aside)
    {
        if (!MoveBack(files, aside + "-wal", libraryDb + "-wal")) return;
        MoveBack(files, aside + "-shm", libraryDb + "-shm");   // SQLite makes it again
        MoveBack(files, aside, libraryDb);
    }

    private static bool MoveBack(IFileStore files, string from, string to)
    {
        try
        {
            if (files.Exists(from) && !files.Exists(to)) files.MoveAtomic(from, to);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Restore: could not put '{from}' back: {e.Message}");
            return false;
        }
    }

    // Null when the database's settings cannot be read (damaged, or emptied): where its backups are is not known then.
    private static string? ConfiguredBackupFolder(IFileStore files, string root, LibraryLayout defaults)
    {
        if (!files.Exists(defaults.LibraryDb)) return defaults.BackupFolder;
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = defaults.LibraryDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var c = new SqliteConnection(cs.ToString());
            c.Open();
            return SettingsRepository.HasTable(c) ? SettingsRepository.ReadBackupFolder(c, root) ?? defaults.BackupFolder : null;
        }
        catch (SqliteException e) when (IsDamage(e))
        {
            Trace.TraceWarning($"Restore: the damaged database's settings cannot be read ({e.Message}).");
            return null;
        }
    }

    private static string FreeAsideName(IFileStore files, string root, string prefix, IClock clock)
    {
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var n = 0; ; n++)
        {
            var name = Path.Combine(root, n == 0 ? $"{prefix}-{stamp}.db" : $"{prefix}-{stamp}-{n}.db");
            if (!files.Exists(name) && !files.Exists(name + "-wal") && !files.Exists(name + "-shm")) return name;
        }
    }
}
