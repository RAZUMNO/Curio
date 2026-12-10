using TagSystem.Core.Files;
using TagSystem.Core.Library;
using TagSystem.Core.Time;
using TagSystem.Data.Migrations;
using TagSystem.Data.Sql;

namespace TagSystem.Data.Library;

/// <summary>
/// An open library (spec §3). Start-up is exactly: lock, open DB, migrate (backup first when a non-empty DB has pending
/// migrations), load settings. The daily backup is not taken here; M1b schedules it via <see cref="BackupService.IsDailyDue"/>.
/// </summary>
public sealed class LibrarySession : IAsyncDisposable
{
    private const string LibraryMigrations = "TagSystem.Data.Migrations.Library.";
    private readonly LibraryLock _lock;
    private readonly SettingsRepository _settingsRepo;

    private LibrarySession(LibraryLock l, LibraryLayout layout, SqliteDatabase db, LibrarySettings settings, IClock clock, IFileStore files)
    {
        _lock = l;
        Layout = layout;
        Db = db;
        Settings = settings;
        Clock = clock;
        Files = files;
        _settingsRepo = new SettingsRepository(db);
        Backups = new BackupService(layout, db, clock, files);
    }

    public LibraryLayout Layout { get; private set; }
    public SqliteDatabase Db { get; }
    public LibrarySettings Settings { get; private set; }
    public BackupService Backups { get; private set; }
    public IClock Clock { get; }
    public IFileStore Files { get; }

    /// <summary>Creates a new library; throws <see cref="InvalidOperationException"/> if <c>library.db</c> exists.</summary>
    public static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files)
    {
        Directory.CreateDirectory(root);
        return OpenCoreAsync(root, clock, files, create: true);
    }

    /// <summary>Opens an existing library; throws <see cref="FileNotFoundException"/> if <c>library.db</c> is missing.</summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)
    {
        var db = Path.Combine(root, "library.db");
        if (!File.Exists(db)) throw new FileNotFoundException("No library here.", db);
        return OpenCoreAsync(root, clock, files, create: false);
    }

    private static async Task<LibrarySession> OpenCoreAsync(string root, IClock clock, IFileStore files, bool create)
    {
        var defaults = new LibraryLayout(root, Path.Combine(root, "files"), Path.Combine(root, "backups"));
        var lck = LibraryLock.Acquire(defaults.LockFile);
        SqliteDatabase? db = null;
        try
        {
            // Checked under the lock so two processes cannot both create the same library.
            var exists = File.Exists(defaults.LibraryDb);
            if (create && exists) throw new InvalidOperationException($"A library already exists at {root}.");
            if (!create && !exists) throw new FileNotFoundException("No library here.", defaults.LibraryDb);

            db = new SqliteDatabase(defaults.LibraryDb);
            using (var c = db.OpenReader())
            {
                var backups = new BackupService(defaults, db, clock, files);
                Migrator.Migrate(c, LibraryMigrations, () => backups.Create("before migration"));
            }

            var settings = await new SettingsRepository(db).LoadAsync();
            var layout = new LibraryLayout(root, settings.FilesRoot ?? defaults.FilesRoot, settings.BackupFolder ?? defaults.BackupFolder);
            files.EnsureDirectory(layout.StagingDir);
            files.EnsureDirectory(layout.TrashDir);
            files.EnsureDirectory(layout.DecodingDir);
            return new LibrarySession(lck, layout, db, settings, clock, files);
        }
        catch
        {
            if (db is not null) await db.DisposeAsync();
            lck.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Saves settings and re-derives <see cref="Layout"/> and <see cref="Backups"/>. Changing <c>FilesRoot</c> here does not
    /// move any files; moving an existing files root goes through MoveFilesRoot (Task 17).
    /// </summary>
    public async Task SaveSettingsAsync(LibrarySettings s)
    {
        await _settingsRepo.SaveAsync(s);
        Settings = s;
        Layout = new LibraryLayout(Layout.LibraryRoot,
            s.FilesRoot ?? Path.Combine(Layout.LibraryRoot, "files"),
            s.BackupFolder ?? Path.Combine(Layout.LibraryRoot, "backups"));
        Backups = new BackupService(Layout, Db, Clock, Files);
    }

    public async ValueTask DisposeAsync()
    {
        try { await Db.DisposeAsync(); }
        finally { _lock.Dispose(); }
    }
}
