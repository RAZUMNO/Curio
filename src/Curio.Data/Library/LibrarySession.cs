using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Core.Time;
using Curio.Data.Migrations;
using Curio.Data.Sql;
using Curio.Data.Thumbs;

namespace Curio.Data.Library;

/// <summary>
/// An open library (spec §3). Start-up is exactly: lock, open DB, migrate (backup first when a non-empty DB has pending
/// migrations), load settings, open <c>thumbs.db</c> (<see cref="Thumbs"/>). The daily backup is not taken here; M1b schedules it via <see cref="BackupService.IsDailyDue"/>.
/// </summary>
public sealed class LibrarySession : IAsyncDisposable
{
    private const string LibraryMigrations = "Curio.Data.Migrations.Library.";
    private readonly LibraryLock _lock;
    private readonly SettingsRepository _settingsRepo;

    /// <summary>One settings save at a time, so <see cref="Settings"/>, <see cref="Layout"/> and <see cref="Backups"/> take the saves in commit order.</summary>
    private readonly SemaphoreSlim _saves = new(1, 1);

    private LibrarySession(LibraryLock l, LibraryLayout layout, SqliteDatabase db, ThumbnailStore thumbs, LibrarySettings settings, IClock clock,
        IFileStore files)
    {
        _lock = l;
        Layout = layout;
        Db = db;
        Thumbs = thumbs;
        Settings = settings;
        Clock = clock;
        Files = files;
        _settingsRepo = new SettingsRepository(db, layout.LibraryRoot);
        Backups = new BackupService(layout, db, clock, files);
    }

    public LibraryLayout Layout { get; private set; }
    public SqliteDatabase Db { get; }

    /// <summary><c>thumbs.db</c> (spec §4): disposable, never backed up, closed before <see cref="Db"/>.</summary>
    public ThumbnailStore Thumbs { get; }
    public LibrarySettings Settings { get; private set; }
    public BackupService Backups { get; private set; }
    public IClock Clock { get; }
    public IFileStore Files { get; }

    /// <summary>
    /// Held shared by trash, restore, purge, the library check, the Import review actions and settings saves; exclusively by a
    /// files-root move (ST-M1-11), whose switch replaces <see cref="Layout"/> and <see cref="Settings"/>.
    /// </summary>
    public MaintenanceGate Maintenance { get; } = new();

    /// <summary>Test-only crash hook between write steps (spec §9.2); a no-op in the app.</summary>
    internal ICrashPoints Crash { get; set; } = NoCrashPoints.Instance;

    /// <summary>
    /// Locked while a trashed or restored file is put where its row says, or a purged file is removed. Each such step
    /// re-reads the row under it, so overlapping trash, restore and purge steps on one file leave it where the last commit
    /// says. Start-up repair, the library check and Import review's Restore now make the same moves through
    /// <see cref="TrashPlacement.PlaceFile(LibrarySession, long)"/> and <see cref="TrashPlacement.PlaceStaged"/>, which take it;
    /// the check's <c>.trash</c> sweep deletes a purged leftover (or makes it a held item's lost copy again), and
    /// <c>ImportPipeline.AdoptStoredAsync</c> commits a stored file's row or hold (or restores a held copy), under it, so
    /// neither races the purge's file step.
    /// </summary>
    internal object TrashMoves { get; } = new();

    /// <summary>Creates a new library; the task faults with <see cref="InvalidOperationException"/> if <c>library.db</c> exists.</summary>
    public static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files)
        => OpenCoreAsync(root, clock, files, create: true, null, null);

    /// <summary>Opens an existing library; the task faults with <see cref="FileNotFoundException"/> if <c>library.db</c> is missing.</summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)
        => OpenCoreAsync(root, clock, files, create: false, null, null);

    /// <summary>
    /// Opens an existing library like <see cref="OpenAsync(string, IClock, IFileStore)"/>, calling <paramref name="onMigrating"/>
    /// on the opening thread just before the pre-migration backup, only when migrations are pending on a non-empty
    /// database: the App switches its opening screen to "updating" then (spec §3 ST-M1-8). This method runs the backup and
    /// the migrations synchronously on the caller: call it off the UI thread.
    /// </summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, Action onMigrating)
    {
        ArgumentNullException.ThrowIfNull(onMigrating);
        return OpenCoreAsync(root, clock, files, create: false, null, onMigrating);
    }

    /// <summary>Open with a replaceable migration step (tests use it to simulate a pending migration).</summary>
    internal static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, MigrateStep migrate, Action? onMigrating = null)
        => OpenCoreAsync(root, clock, files, create: false, migrate, onMigrating);

    internal delegate int MigrateStep(SqliteConnection connection, Action beforeFirstMigration);

    private static LibraryLayout Resolve(string root, LibrarySettings s)
    {
        var d = LibraryPaths.DefaultLayout(root);
        return d.WithFilesRoot(s.FilesRoot ?? d.FilesRoot).WithBackupFolder(s.BackupFolder ?? d.BackupFolder);
    }

    private static async Task<LibrarySession> OpenCoreAsync(string root, IClock clock, IFileStore files, bool create, MigrateStep? migrate,
        Action? onMigrating)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));   // locations derive from it and are compared as normalised paths
        var defaults = LibraryPaths.DefaultLayout(root);
        if (!create && !files.Exists(defaults.LibraryDb)) throw new FileNotFoundException("No library here.", defaults.LibraryDb);

        // IFileStore has no directory-exists query; this only decides whether a failed create may remove the folder again.
        var rootCreated = create && !Directory.Exists(root);
        LibraryLock? lck = null;
        SqliteDatabase? db = null;
        ThumbnailStore? thumbs = null;
        var ownsNewLibrary = false;
        try
        {
            if (create) files.EnsureDirectory(root);
            lck = LibraryLock.Acquire(defaults.LockFile);

            // Checked under the lock so two processes cannot both create the same library.
            var exists = files.Exists(defaults.LibraryDb);
            if (create && exists) throw new InvalidOperationException($"A library already exists at {root}.");
            if (!create && !exists) throw new FileNotFoundException("No library here.", defaults.LibraryDb);
            ownsNewLibrary = create;

            db = new SqliteDatabase(defaults.LibraryDb);
            using (var c = db.OpenReader())
            {
                // The configured backup folder is readable before migrating once the settings table exists (schema >= 1).
                var backupLayout = defaults.WithBackupFolder(SettingsRepository.ReadBackupFolder(c, root) ?? defaults.BackupFolder);
                var backups = new BackupService(backupLayout, db, clock, files);
                var step = migrate ?? ((conn, hook) => Migrator.Migrate(conn, LibraryMigrations, hook));
                step(c, () =>
                {
                    onMigrating?.Invoke();   // only when migrations are pending on a non-empty DB (Migrator's hook)
                    backups.Create("before migration");
                });
            }

            var settings = await new SettingsRepository(db, root).LoadAsync();
            var layout = Resolve(root, settings);
            files.EnsureDirectory(layout.StagingDir);
            files.EnsureDirectory(layout.TrashDir);
            files.EnsureDirectory(layout.DecodingDir);
            thumbs = await OpenThumbsAsync(defaults.ThumbsDb, clock, files);
            return new LibrarySession(lck, layout, db, thumbs, settings, clock, files);
        }
        catch
        {
            await CleanUpAfterFailureAsync(files, defaults, db, thumbs, lck, ownsNewLibrary, rootCreated, root);
            throw;
        }
    }

    private const int SqliteError = 1;     // SQLITE_ERROR: e.g. a migration that does not fit the schema it finds
    private const int SqliteCorrupt = 11;  // SQLITE_CORRUPT
    private const int SqliteNotADb = 26;   // SQLITE_NOTADB
    private static readonly TimeSpan ThumbsRetryDelay = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Opens and migrates <c>thumbs.db</c>. It only holds what can be made again, so a damaged file (SQLITE_CORRUPT or
    /// SQLITE_NOTADB), one made by a newer app, or one whose migration fails (SQLITE_ERROR) is deleted with its WAL and
    /// shared-memory files and created anew, once. Any other error (busy, I/O, disk full, cannot open, ...) says nothing
    /// about the file, which may hold hours of thumbnails: the open is tried once more, then the error is thrown, so the
    /// library open fails and reports it, and the file stays.
    /// </summary>
    /// <param name="open">Opens the store (tests inject failures); default <see cref="ThumbnailStore.OpenAsync(string, IClock, IFileStore)"/>.</param>
    internal static async Task<ThumbnailStore> OpenThumbsAsync(string path, IClock clock, IFileStore files, Func<Task<ThumbnailStore>>? open = null)
    {
        open ??= () => ThumbnailStore.OpenAsync(path, clock, files);
        var recreated = false;
        var retried = false;
        while (true)
        {
            try
            {
                return await open();
            }
            catch (Exception e) when (!recreated && IsDamaged(e))
            {
                Trace.TraceWarning($"'{path}' is damaged and is made again (thumbnails are made again when needed): {e.Message}");
                foreach (var p in new[] { path, path + "-wal", path + "-shm" })
                {
                    if (files.Exists(p)) files.Delete(p);
                }

                recreated = true;
            }
            catch (SqliteException e) when (!retried && !IsDamaged(e))
            {
                Trace.TraceWarning($"'{path}' could not be opened, trying once more: {e.Message}");
                retried = true;
                await Task.Delay(ThumbsRetryDelay);
            }
        }
    }

    private static bool IsDamaged(Exception e) =>
        e is DatabaseTooNewException || e is SqliteException { SqliteErrorCode: SqliteError or SqliteCorrupt or SqliteNotADb };

    // Best effort and never throws: the caller is already propagating the real error.
    private static async Task CleanUpAfterFailureAsync(IFileStore files, LibraryLayout defaults, SqliteDatabase? db, ThumbnailStore? thumbs,
        LibraryLock? lck, bool ownsNewLibrary, bool rootCreated, string root)
    {
        try { if (thumbs is not null) await thumbs.DisposeAsync(); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* original error wins */ }
        try { if (db is not null) await db.DisposeAsync(); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* original error wins */ }
        try { lck?.Dispose(); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* original error wins */ }
        if (ownsNewLibrary)
        {
            foreach (var path in new[]
                     {
                         defaults.LibraryDb, defaults.LibraryDb + "-wal", defaults.LibraryDb + "-shm", defaults.LibraryDb + "-journal",
                         defaults.ThumbsDb, defaults.ThumbsDb + "-wal", defaults.ThumbsDb + "-shm", defaults.ThumbsDb + "-journal", defaults.LockFile,
                     })
            {
                try { if (files.Exists(path)) files.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* leave it */ }
            }
        }

        if (rootCreated)
        {
            try { if (!Directory.EnumerateFileSystemEntries(root).Any()) Directory.Delete(root); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* leave it */ }
        }
    }

    /// <summary>
    /// Saves settings (invalid values are replaced by defaults, see <see cref="SettingsRepository.SaveAsync"/>) and re-derives
    /// <see cref="Layout"/> and <see cref="Backups"/>. <see cref="LibrarySettings.FilesRoot"/> of <paramref name="s"/> is
    /// ignored and the current files root kept: only <c>MoveFilesRoot</c> changes it (spec §3), so a snapshot read before a
    /// move cannot point the library back at the old root. Overlapping saves run one after another (each with the values
    /// it was given), so memory always holds the save that committed last.
    /// </summary>
    /// <exception cref="LibraryBusyException">A files-root move holds or waits for the library's files; nothing was saved.</exception>
    /// <exception cref="ArgumentException"><see cref="SettingsRepository.BackupFolderInMove"/>: the backup folder would lie in
    /// an unfinished files-root move; nothing was saved.</exception>
    public async Task SaveSettingsAsync(LibrarySettings s)
    {
        // Taken before the gate, which a save only tries and never waits for: a save waiting here holds no lease, and
        // nothing that holds the gate waits for a save, so the two cannot wait for each other.
        await _saves.WaitAsync();
        try
        {
            using var gate = Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
            var saved = await _settingsRepo.SaveAsync(s);
            Settings = saved;
            Layout = Resolve(Layout.LibraryRoot, saved);
            Backups = new BackupService(Layout, Db, Clock, Files);
        }
        finally
        {
            _saves.Release();
        }
    }

    /// <summary>
    /// Only <c>MoveFilesRoot</c> calls this, after its switch committed and while it holds the maintenance gate exclusively
    /// (spec §3): <paramref name="newRoot"/> (normalised) becomes the files root of <see cref="Settings"/> and <see cref="Layout"/>.
    /// </summary>
    internal void SwitchFilesRoot(string newRoot)
    {
        Settings = Settings with { FilesRoot = newRoot };
        Layout = Layout.WithFilesRoot(newRoot);
        Backups = new BackupService(Layout, Db, Clock, Files);
    }

    /// <summary>
    /// Closes <c>thumbs.db</c> (writing the collected thumbnail access times) and then <c>library.db</c>, each waiting for the
    /// readers it handed out (<see cref="SqliteDatabase.DisposeAsync"/>), and releases the library lock. Stop the work on the
    /// library first, and dispose the near-match index before this.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            try { await Thumbs.DisposeAsync(); }
            finally { await Db.DisposeAsync(); }
        }
        finally
        {
            _lock.Dispose();
            _saves.Dispose();
        }
    }
}
