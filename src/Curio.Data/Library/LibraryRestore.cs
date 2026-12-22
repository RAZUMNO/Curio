using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Time;
using Curio.Data.Sql;

namespace Curio.Data.Library;

/// <summary>
/// Restores the newest backup over a damaged library database (spec §9.1: offered when <c>PRAGMA quick_check</c> fails).
/// Run it with the library closed: it takes the library lock itself. The newest backup in the backup folder (the one the
/// damaged database names when it can still be read, else the default <c>backups</c>) is copied beside <c>library.db</c> and
/// flushed; then <c>library.db</c> and its <c>-wal</c> and <c>-shm</c> are renamed to <c>library-damaged-&lt;UTC stamp&gt;.db</c>
/// (and <c>.db-wal</c>, <c>.db-shm</c>) beside it, never deleted; then the copy is renamed to <c>library.db</c>. Nothing else
/// changes: start-up repair and the library check bring the files and the restored rows together when it opens, and
/// <c>thumbs.db</c> regenerates what no longer matches.
/// <para>
/// The backup is older than the files, so before it is put in place it is told so (<see cref="SettingsRepository.RestoredAtKey"/>:
/// the next open deletes nothing until it has looked at every file the database may not know of), its Trash countdown starts
/// again, its waiting jobs are cancelled, and its unfinished files-root move or clean-up is dropped, never to be resumed.
/// </para>
/// </summary>
public static class LibraryRestore
{
    /// <summary><see cref="FileNotFoundException"/> message: the backup folder holds no backup; nothing was changed.</summary>
    public const string NoBackup = "restore.no_backup";

    private const string TempSuffix = ".restore-tmp";

    /// <summary>Restores (see the class remarks) and returns the restored backup's file name.</summary>
    /// <param name="olderThan">A backup's file name (one restored before that still does not open): only older ones are
    /// looked at.</param>
    /// <exception cref="LibraryInUseException">The library is open; nothing was changed.</exception>
    /// <exception cref="FileNotFoundException"><see cref="NoBackup"/>: there is no backup in the folder it looked in, which is the
    /// exception's <see cref="FileNotFoundException.FileName"/> (the damaged database's configured backup folder, or the default
    /// <c>backups</c> when that cannot be read; a configured folder on a missing drive is not replaced by the default); nothing
    /// was changed.</exception>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: copying or renaming failed. A failure before the
    /// renames leaves <c>library.db</c> as it was; a failure of any rename puts back what had moved. The temporary
    /// copy is removed or replaced by the next attempt.</exception>
    public static Task<string> RestoreNewestAsync(string libraryRoot, IFileStore files, IClock clock, string? olderThan = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(libraryRoot);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(clock);
        return Task.Run(() => Restore(libraryRoot, files, clock, olderThan));
    }

    private static string Restore(string libraryRoot, IFileStore files, IClock clock, string? olderThan)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));
        var layout = LibraryPaths.DefaultLayout(root);
        using var lck = LibraryLock.Acquire(layout.LockFile);
        var folder = ConfiguredBackupFolder(root, layout);
        var backup = BackupService.NewestFirst(files, folder, olderThan).FirstOrDefault() ?? throw new FileNotFoundException(NoBackup, folder);

        var temp = layout.LibraryDb + TempSuffix;
        if (files.Exists(temp)) files.Delete(temp);
        using (var src = files.OpenRead(backup))
        using (var dst = files.CreateNew(temp))
        {
            src.CopyTo(dst);
            files.Flush(dst);
        }

        MarkRestored(temp, clock.NowMs);

        var damaged = FreeDamagedName(files, root, clock);
        try
        {
            // A rename that fails after another succeeded (an antivirus or indexer holds the -wal) leaves the database split
            // from its journal: PutBack moves back whatever did move, so none of the three stays under the damaged name.
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                if (files.Exists(layout.LibraryDb + suffix)) files.MoveAtomic(layout.LibraryDb + suffix, damaged + suffix);
            }

            files.MoveAtomic(temp, layout.LibraryDb);
        }
        catch
        {
            PutBack(files, layout.LibraryDb, damaged);   // never leave the library without its database
            throw;
        }

        return Path.GetFileName(backup);
    }

    // Committed (and so flushed by SQLite) in the temporary copy: the database never appears in place without it.
    private static void MarkRestored(string database, long now)
    {
        var cs = new SqliteConnectionStringBuilder { DataSource = database, Mode = SqliteOpenMode.ReadWrite, Pooling = false };
        using var c = new SqliteConnection(cs.ToString());
        c.Open();
        using var tx = c.BeginTransaction();
        var stamp = now.ToString(CultureInfo.InvariantCulture);
        SettingsRepository.Put(c, tx, SettingsRepository.RestoredAtKey, stamp);
        SettingsRepository.Put(c, tx, SettingsRepository.RestoredEverKey, stamp);
        using (var cmd = c.Cmd("UPDATE files SET trashed_at = $now WHERE status = 'trashed'", tx).P("$now", now)) cmd.ExecuteNonQuery();
        using (var cmd = c.Cmd("UPDATE jobs SET state = 'cancelled', updated_at = $now WHERE state IN ('queued', 'running')", tx).P("$now", now))
            cmd.ExecuteNonQuery();
        var moving = SettingsRepository.Read(c, tx, SettingsRepository.MovePendingKey)
                     ?? SettingsRepository.Read(c, tx, SettingsRepository.MoveCleanupKey);
        if (moving is not null) SettingsRepository.Put(c, tx, SettingsRepository.RestoredMoveKey, moving);
        foreach (var key in new[]
                 {
                     SettingsRepository.MovePendingKey, SettingsRepository.MoveCleanupKey, SettingsRepository.MoveAbandonKey,
                     SettingsRepository.MoveIdKey, SettingsRepository.MoveCleanupIdKey,
                 })
        {
            SettingsRepository.Remove(c, tx, key);
        }

        tx.Commit();
    }

    // Best effort: the damaged database and its journal files go back where they were; the temporary copy stays for the next attempt.
    private static void PutBack(IFileStore files, string libraryDb, string damaged)
    {
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            try
            {
                if (files.Exists(damaged + suffix) && !files.Exists(libraryDb + suffix)) files.MoveAtomic(damaged + suffix, libraryDb + suffix);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceError($"Restore: could not put '{damaged + suffix}' back: {e.Message}");
            }
        }
    }

    // The damaged database may not open: then the default folder is where its backups are.
    private static string ConfiguredBackupFolder(string root, LibraryLayout defaults)
    {
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = defaults.LibraryDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            using var c = new SqliteConnection(cs.ToString());
            c.Open();
            return SettingsRepository.ReadBackupFolder(c, root) ?? defaults.BackupFolder;
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"Restore: the damaged database's settings cannot be read ({e.Message}); using the default backup folder.");
            return defaults.BackupFolder;
        }
    }

    private static string FreeDamagedName(IFileStore files, string root, IClock clock)
    {
        var stamp = DateTimeOffset.FromUnixTimeMilliseconds(clock.NowMs).UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        for (var n = 0; ; n++)
        {
            var name = Path.Combine(root, n == 0 ? $"library-damaged-{stamp}.db" : $"library-damaged-{stamp}-{n}.db");
            if (!files.Exists(name) && !files.Exists(name + "-wal") && !files.Exists(name + "-shm")) return name;
        }
    }
}
