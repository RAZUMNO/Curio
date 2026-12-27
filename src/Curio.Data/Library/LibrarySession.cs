using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Library;
using Curio.Core.Time;
using Curio.Data.Maintenance;
using Curio.Data.Migrations;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Data.Thumbs;

namespace Curio.Data.Library;

/// <summary>
/// An open library (spec §3). Start-up is exactly: lock, open DB, migrate (backup first when a non-empty DB has pending
/// migrations, and before another version of Curio first has it), load settings, open <c>thumbs.db</c>
/// (<see cref="Thumbs"/>). The daily backup is not taken here; M1b schedules it via <see cref="BackupService.IsDailyDue"/>.
/// </summary>
public sealed class LibrarySession : IAsyncDisposable
{
    internal const string LibraryMigrations = "Curio.Data.Migrations.Library.";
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

    /// <summary>The pause reason of jobs that need the files while <see cref="FilesRootAvailable"/> is false.</summary>
    public const string FilesRootUnavailableReason = "files_root_unavailable";

    private volatile bool _filesRootAvailable = true;
    private readonly SemaphoreSlim _attaching = new(1, 1);

    /// <summary>What was there when the user said to use the folder anyway; null until then.</summary>
    private volatile Vouched? _vouched;

    /// <param name="Files">The stored files that were in the folder.</param>
    /// <param name="LastId">The newest file then: every later one was put into this folder, and is evidence too.</param>
    /// <param name="Marked">The folder took this library's mark then, so it must still carry it.</param>
    private sealed record Vouched(IReadOnlyList<(Hash256 Sha, string Ext)> Files, long LastId, bool Marked = false);

    /// <summary>
    /// Raised, on the thread that found out, when the files folder stopped being this library's while it was open
    /// (<see cref="ProveFilesRoot"/>); <see cref="FilesRootAvailable"/> is false then.
    /// </summary>
    public event Action? FilesRootLost;

    /// <summary>
    /// Raised, on the thread that committed it, after files entered or left the Trash (restored or purged), with the tags
    /// given to those files.
    /// </summary>
    public event Action<IReadOnlyCollection<long>>? FileStatesChanged;

    /// <summary><see cref="RaiseFileStatesChanged(IReadOnlyCollection{long})"/> with the tags of these files, whose rows are still there.</summary>
    internal void RaiseFileStatesChangedOf(IReadOnlyCollection<long> files)
    {
        if (FileStatesChanged is null) return;
        IReadOnlyCollection<long> tags = [];
        try
        {
            using var c = Db.OpenReader();
            tags = TagRows.Of(c, null, files);
        }
        catch (SqliteException e)
        {
            // Committed all the same, so it is told, without tags: their counts are right again after the next start.
            Trace.TraceWarning($"The tags of files that entered or left the Trash could not be read: {e.Message}");
        }

        RaiseFileStatesChanged(tags);
    }

    internal void RaiseFileStatesChanged(IReadOnlyCollection<long> tags)
    {
        try
        {
            FileStatesChanged?.Invoke(tags);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // The files are moved already: a listener's fault must not fail that.
            Trace.TraceError($"A listener of file state changes failed: {e}");
        }
    }

    /// <summary>
    /// The user said to use the files folder although much of the library is not in it (<c>useAnyway</c> of
    /// <see cref="AttachFilesRootAsync(Func{Task}, bool)"/>): while true, nothing is deleted from staging and no trashed
    /// file whose file is absent is forgotten.
    /// </summary>
    public bool FilesRootVouched => _vouched is not null;

    /// <summary>
    /// Nothing is to be deleted from <c>.staging</c> and nothing swept from <c>.trash</c> that no row or held item names: the
    /// user vouched for the folder; or it carries another library's mark; or it carries none, holds stored names and shows
    /// no file of this library; or it is not the library's own default one (<c>files</c> inside the library folder) and
    /// holds stored files there that the library has no record of (another library's, or a copy of this one's sharing the
    /// folder). Looked at anew each time.
    /// </summary>
    internal bool DeletionsOff()
    {
        if (FilesRootVouched) return true;
        try
        {
            if (RestorePending) return true;
            var layout = Layout;
            var verdict = Marker(layout.FilesRoot).Verdict;
            if (verdict == MarkerVerdict.Foreign) return true;
            var marked = verdict == MarkerVerdict.Ours;
            if (!marked && !FilesRootProbe.ShowsOurFiles(Files, Db, layout) && FilesRootProbe.HoldsStoredNames(Files, layout)) return true;
            if (HasDefaultFilesRoot) return false;
            using var c = Db.OpenReader();
            return FilesRootProbe.HasUnrecorded(Files, c, layout, marked);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Trace.TraceWarning($"Nothing is deleted from '{Layout.FilesRoot}' for now: it cannot be judged: {e.Message}");
            return true;
        }
    }

    /// <summary>
    /// The database was restored from a backup and has not yet been brought together with the files
    /// (<see cref="SettingsRepository.RestoredAtKey"/>): nothing is purged, swept or deleted meanwhile.
    /// </summary>
    internal bool RestorePending
    {
        get
        {
            using var c = Db.OpenReader();
            return SettingsRepository.Read(c, null, SettingsRepository.RestoredAtKey) is not null;
        }
    }

    /// <summary>What the folder's identity file says (<see cref="LibraryMarker"/>).</summary>
    internal MarkerState Marker(string root)
    {
        using var c = Db.OpenReader();
        return LibraryMarker.Read(Files, root, LibraryMarker.ReadId(c));
    }

    /// <summary>
    /// The files folder carries another library's mark: it is never taken as this one's. Reads a file: call it off the UI
    /// thread.
    /// </summary>
    public bool FilesRootIsForeign => Marker(Layout.FilesRoot).Verdict == MarkerVerdict.Foreign;

    /// <summary>
    /// Files the library has no row for may be taken into it from the shard folders: the folder is the library's default one
    /// or carries its mark, or it shows a file of its own and holds no stored name the library does not know.
    /// </summary>
    internal bool MayAdopt() =>
        HasDefaultFilesRoot || Marker(Layout.FilesRoot).Verdict == MarkerVerdict.Ours
        || (FilesRootProbe.ShowsOurFiles(Files, Db, Layout) && !HoldsUnknownNames(Layout));

    private bool HoldsUnknownNames(LibraryLayout layout)
    {
        using var c = Db.OpenReader();
        return FilesRootProbe.HoldsUnknownNames(Files, c, layout);
    }

    /// <summary>
    /// True while the files folder is a custom one without this library's mark that holds stored files the library does not
    /// know, perhaps another library's: nothing there is taken in, marked or moved until the user says that the folder is
    /// this library's (<see cref="ConfirmFilesRootAsync"/>). Looks at every name in the folder: call it off the UI thread.
    /// </summary>
    public bool FilesRootNeedsConfirmation()
    {
        if (!FilesRootAvailable && !Attaching) return false;
        var layout = Layout;
        try
        {
            return !HasDefaultFilesRoot && Marker(layout.FilesRoot).Verdict is MarkerVerdict.None or MarkerVerdict.Unreadable
                   && HoldsUnknownNames(layout);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be judged: {e.Message}");
            return true;
        }
    }

    /// <summary>
    /// The user's word that the files folder is this library's own, unknown stored files and all: it takes the library's
    /// mark, and the next check takes those files in. False when the folder is not the library's (another library's mark) or
    /// takes no mark.
    /// </summary>
    /// <exception cref="LibraryBusyException">A files-root move or relocation holds the files; nothing changed.</exception>
    public async Task<bool> ConfirmFilesRootAsync()
    {
        using var gate = Maintenance.TryEnterShared() ?? throw new LibraryBusyException();
        if (!ProveFilesRoot()) return false;
        var layout = Layout;
        await ClaimFilesRootAsync(layout, userSaysSo: true).ConfigureAwait(false);
        return Marker(layout.FilesRoot).Verdict == MarkerVerdict.Ours;
    }

    /// <summary>
    /// A database without an id (an older backup restored, or a library from before the mark) takes over the id of the
    /// folder's mark when the folder shows a file of this library (<see cref="FilesRootProbe.ShowsOurFiles"/>); without that
    /// it stays without one, and the folder stays another library's to it.
    /// </summary>
    internal Task TakeOverIdAsync(LibraryLayout layout) => TakeOverIdAsync(Files, Db, layout);

    private static async Task TakeOverIdAsync(IFileStore files, SqliteDatabase db, LibraryLayout layout)
    {
        try
        {
            using (var c = db.OpenReader())
            {
                if (LibraryMarker.ReadId(c) is not null) return;
            }

            if (LibraryMarker.ReadOwner(files, layout.FilesRoot) is { } owner && FilesRootProbe.ShowsOurFiles(files, db, layout))
                await StoreIdAsync(db, owner).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Trace.TraceWarning($"No id is taken from '{layout.FilesRoot}': {e.Message}");
        }
    }

    /// <summary>The library's id, made and stored now if it has none: only for a caller about to put it on a folder.</summary>
    internal async Task<string> EnsureLibraryIdAsync()
    {
        using (var c = Db.OpenReader())
        {
            if (LibraryMarker.ReadId(c) is { } id) return id;
        }

        return await StoreIdAsync(Db, LibraryMarker.NewId()).ConfigureAwait(false);
    }

    /// <summary>Stores <paramref name="id"/> unless there is one; returns the id the library has then.</summary>
    private static Task<string> StoreIdAsync(SqliteDatabase db, string id) => db.Writer.RunAsync((conn, tx) =>
    {
        if (SettingsRepository.Read(conn, tx, LibraryMarker.IdKey) is { } already) return already;
        SettingsRepository.Put(conn, tx, LibraryMarker.IdKey, id);
        return id;
    });

    /// <summary>
    /// Writes this library's mark into the folder taken up at <paramref name="layout"/> when that is safe: a folder with no
    /// mark that shows a file of the library, or (the library being empty) holds no stored name at all; an unreadable mark
    /// only with a file to show; either on the user's word. A custom folder that holds a stored name the library does not
    /// know takes the mark on the user's word only. Another library's mark is never replaced. Failing changes nothing.
    /// </summary>
    internal async Task ClaimFilesRootAsync(LibraryLayout layout, bool userSaysSo = false)
    {
        try
        {
            using var c = Db.OpenReader();
            var verdict = LibraryMarker.Read(Files, layout.FilesRoot, LibraryMarker.ReadId(c)).Verdict;
            if (verdict is MarkerVerdict.Ours or MarkerVerdict.Foreign) return;
            var ownFolder = LibraryPaths.SamePath(layout.FilesRoot, LibraryPaths.DefaultLayout(layout.LibraryRoot).FilesRoot);
            if (userSaysSo || (FilesRootProbe.ShowsOurFiles(Files, Db, layout) && (ownFolder || !HoldsUnknownNames(layout)))
                || (verdict == MarkerVerdict.None && FilesRootProbe.LibraryIsEmpty(c) && !FilesRootProbe.HoldsStoredNames(Files, layout)))
            {
                LibraryMarker.TryWrite(Files, layout.FilesRoot, await EnsureLibraryIdAsync().ConfigureAwait(false));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' is not marked: {e.Message}");
        }
    }

    /// <summary>The files root is <c>files</c> inside the library folder, where nobody else's library sits.</summary>
    internal bool HasDefaultFilesRoot => LibraryPaths.SamePath(Layout.FilesRoot, LibraryPaths.DefaultLayout(Layout.LibraryRoot).FilesRoot);

    /// <summary>Why no backup could be made before this version had the library for the first time; else null.</summary>
    public string? VersionBackupError { get; private init; }

    public LibraryLayout Layout { get; private set; }

    /// <summary>
    /// False when the library opened without its files folder (an unplugged drive, a missing, unreadable, empty or foreign
    /// folder: <see cref="FilesRootProbe"/>). Then nothing that needs the files acts: imports pause, and trash, restore,
    /// purge, the library check, Import review and a files-root move refuse, so that no file is taken for missing.
    /// <see cref="AttachFilesRootAsync"/> sets it again. A drive that goes away while the library is open clears it at the next step that would act on a missing
    /// file (<see cref="ProveFilesRoot"/>).
    /// </summary>
    public bool FilesRootAvailable => _filesRootAvailable;

    /// <summary>True while <see cref="AttachFilesRootAsync"/> runs its start-up work: staging repair may run then.</summary>
    internal bool Attaching { get; private set; }

    public SqliteDatabase Db { get; }

    /// <summary><c>thumbs.db</c> (spec §4): disposable, never backed up, closed before <see cref="Db"/>.</summary>
    public ThumbnailStore Thumbs { get; }

    /// <summary>What reads stored files in the background (the thumbnail service, while there is one).</summary>
    internal IFileReaders? Readers { get; set; }

    /// <summary>
    /// Stops the renders reading these files and keeps new ones out until the returned lease is disposed, so the files can
    /// be moved or deleted (Windows refuses both while ffmpeg or libvips holds a file open). It waits a bounded time for them
    /// to let go; after that the file step decides. Call it holding no lock and outside the writer.
    /// </summary>
    internal Task<IDisposable?> StopReadersAsync(params IReadOnlyCollection<long> fileIds) =>
        Readers is { } readers ? readers.StopAsync(fileIds) : Task.FromResult<IDisposable?>(null);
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
    /// <param name="appVersion">The program's version, noted in the library; null notes nothing.</param>
    public static Task<LibrarySession> CreateAsync(string root, IClock clock, IFileStore files, string? appVersion = null)
        => OpenCoreAsync(root, clock, files, create: true, null, null, appVersion);

    /// <summary>Opens an existing library; the task faults with <see cref="FileNotFoundException"/> if <c>library.db</c> is missing.</summary>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files)
        => OpenCoreAsync(root, clock, files, create: false, null, null, null);

    /// <summary>
    /// Opens an existing library like <see cref="OpenAsync(string, IClock, IFileStore)"/>, calling <paramref name="onMigrating"/>
    /// on the opening thread just before the pre-migration backup, only when migrations are pending on a non-empty
    /// database, or when another version of the program had it last: the App switches its opening screen to "updating" then
    /// (spec §3 ST-M1-8). This method runs the backup and the migrations synchronously on the caller: call it off the UI
    /// thread.
    /// </summary>
    /// <param name="appVersion">
    /// The program's version. When another one (or none) had the library last, a backup is made before anything is written
    /// (<c>library-before-…</c>): the backup of a migration takes that name; without one, a backup that fails leaves the
    /// library open and says why in <see cref="VersionBackupError"/>. Null does none of this.
    /// </param>
    public static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, Action onMigrating, string? appVersion = null)
    {
        ArgumentNullException.ThrowIfNull(onMigrating);
        return OpenCoreAsync(root, clock, files, create: false, null, onMigrating, appVersion);
    }

    /// <summary>Open with a replaceable migration step (tests use it to simulate a pending migration).</summary>
    /// <param name="busyWaitSeconds">How long a database that another program holds is waited for; null for SQLite's usual.</param>
    internal static Task<LibrarySession> OpenAsync(string root, IClock clock, IFileStore files, MigrateStep? migrate, Action? onMigrating = null,
        string? appVersion = null, int? busyWaitSeconds = null)
        => OpenCoreAsync(root, clock, files, create: false, migrate, onMigrating, appVersion, busyWaitSeconds);

    internal delegate int MigrateStep(SqliteConnection connection, Action beforeFirstMigration);

    private static LibraryLayout Resolve(string root, LibrarySettings s)
    {
        var d = LibraryPaths.DefaultLayout(root);
        return d.WithFilesRoot(s.FilesRoot ?? d.FilesRoot).WithBackupFolder(s.BackupFolder ?? d.BackupFolder);
    }

    private static async Task<LibrarySession> OpenCoreAsync(string root, IClock clock, IFileStore files, bool create, MigrateStep? migrate,
        Action? onMigrating, string? appVersion, int? busyWaitSeconds = null)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));   // locations derive from it and are compared as normalised paths
        var defaults = LibraryPaths.DefaultLayout(root);
        // Without library.db there is no library, unless a restore was cut short before its copy took the name.
        if (!create && !files.Exists(defaults.LibraryDb) && !files.Exists(LibraryRestore.TempFile(defaults)))
            throw new FileNotFoundException("No library here.", defaults.LibraryDb);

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
            LibraryRestore.FinishInterrupted(files, defaults);

            // Checked under the lock so two processes cannot both create the same library.
            var exists = files.Exists(defaults.LibraryDb);
            if (create && exists) throw new InvalidOperationException($"A library already exists at {root}.");
            if (!create && !exists) throw new FileNotFoundException("No library here.", defaults.LibraryDb);
            ownsNewLibrary = create;
            if (!create) RefuseTooOld(files, defaults.LibraryDb, busyWaitSeconds);

            db = new SqliteDatabase(defaults.LibraryDb, busyWaitSeconds);
            BackupService backups;
            LibraryLayout backupLayout;
            string? lastVersion = null;
            var backUpForVersion = false;
            string? remembered = null;
            string? madeBefore = null;
            using (var c = db.OpenReader())
            {
                if (!create) RefuseEmptied(c, files, defaults);
                // The configured backup folder is readable before migrating once the settings table exists (schema >= 1).
                backupLayout = defaults.WithBackupFolder(SettingsRepository.ReadBackupFolder(c, root) ?? defaults.BackupFolder);
                backups = new BackupService(backupLayout, db, clock, files);
                // Without the settings table there is nothing of an older version to keep.
                if (!create && SettingsRepository.HasTable(c))
                {
                    lastVersion = SettingsRepository.Read(c, null, SettingsRepository.LastVersionKey);
                    remembered = SettingsRepository.Read(c, null, SettingsRepository.VersionBackupKey);
                    backUpForVersion = appVersion is not null && lastVersion != appVersion;
                    // An earlier try of this update made it: what is here now may be half updated.
                    if (backUpForVersion)
                    {
                        madeBefore = Remembered(files, remembered, appVersion!, [backupLayout.BackupFolder, defaults.BackupFolder]);
                    }
                }

                var step = migrate ?? ((conn, hook) => Migrator.Migrate(conn, LibraryMigrations, hook));
                step(c, () =>
                {
                    onMigrating?.Invoke();   // only when migrations are pending on a non-empty DB (Migrator's hook)
                    if (madeBefore is not null) return;
                    if (remembered is not null) Note(c, null);   // another version's: a backup must not carry it
                    var made = BackUpWithFallback("before migration", backUpForVersion ? appVersion : null, backups, defaults,
                        backupLayout, db, clock, files);
                    if (!backUpForVersion) return;
                    madeBefore = made;
                    Note(c, $"{appVersion}|{made}");
                });
            }

            await ForgetRestoreMarkAsync(db);
            string? backupError = null;
            // Before anything else writes: the backup is what the older version left.
            if (backUpForVersion && madeBefore is null)
            {
                onMigrating?.Invoke();
                using var c = db.OpenReader();
                if (remembered is not null) Note(c, null);
                try
                {
                    madeBefore = BackUpWithFallback("before update", appVersion, backups, defaults, backupLayout, db, clock, files);
                    Note(c, $"{appVersion}|{madeBefore}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
                {
                    Trace.TraceWarning($"No backup could be made before this version opened the library: {e.Message}");
                    backupError = e.Message;
                }
            }

            // Also after a failed backup: at the next start this version has had the library, and the name would be untrue.
            var noted = await NoteOpenedAsync(db, create || lastVersion != appVersion ? appVersion : null);
            // Only once the version is noted: otherwise the next open takes this for the same update again.
            if (noted && backUpForVersion) backups.RotateBefore(madeBefore);

            var settings = await new SettingsRepository(db, root).LoadAsync();
            var layout = Resolve(root, settings);
            // A new library makes its folders (unless another library's mark is there); an existing one only when the folder
            // there is its own.
            bool available;
            if (!create) await TakeOverIdAsync(files, db, layout);
            using (var c = db.OpenReader())
            {
                available = create ? LibraryMarker.Read(files, layout.FilesRoot, LibraryMarker.ReadId(c)).Verdict != MarkerVerdict.Foreign
                    : FilesRootProbe.IsUsable(files, db, layout);
            }

            if (available) EnsureRootFolders(files, layout);
            thumbs = await OpenThumbsAsync(defaults.ThumbsDb, clock, files);
            var session = new LibrarySession(lck, layout, db, thumbs, settings, clock, files)
            {
                _filesRootAvailable = available,
                VersionBackupError = backupError,
            };
            if (available) await session.ClaimFilesRootAsync(layout);
            return session;
        }
        catch
        {
            await CleanUpAfterFailureAsync(files, defaults, db, thumbs, lck, ownsNewLibrary, rootCreated, root);
            throw;
        }
    }

    // Looked at before anything opens it for writing, so that an early library is refused as it was found: a writing
    // connection switches the journal mode, and copies a -wal into the database when it closes.
    private static void RefuseTooOld(IFileStore files, string libraryDb, int? busyWaitSeconds)
    {
        var absent = new[] { libraryDb + "-wal", libraryDb + "-shm" }.Where(p => !files.Exists(p)).ToList();
        try
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = libraryDb, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
            if (busyWaitSeconds is { } wait) cs.DefaultTimeout = wait;
            using var c = new SqliteConnection(cs.ToString());
            c.Open();
            Migrator.RefuseTooOld(c, Migrator.Oldest(LibraryMigrations));
        }
        catch (DatabaseTooOldException)
        {
            // Reading a database in WAL mode makes these, and a reading connection leaves them.
            foreach (var path in absent)
            {
                try
                {
                    if (files.Exists(path)) files.Delete(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"'{path}' could not be deleted: {e.Message}");
                }
            }

            throw;
        }
        // Not when it is busy (SQLITE_BUSY): the wait is over then, and the open that follows would wait as long again.
        catch (SqliteException e) when (e.SqliteErrorCode != 5)
        {
            // Not readable this way: the open that follows says what is wrong with it.
            Trace.TraceWarning($"'{libraryDb}' could not be looked at before opening: {e.Message}");
        }
    }

    // The backup an earlier try of the update to this version made, while it is still there; else null. The library or its
    // backup folder may have been moved since, so its name is looked for in the folders of today too.
    private static string? Remembered(IFileStore files, string? note, string appVersion, string[] folders) =>
        note?.Split('|', 2) is [var version, var path] && version == appVersion
            ? folders.Select(folder => Path.Combine(folder, Path.GetFileName(path))).Prepend(path).FirstOrDefault(files.Exists)
            : null;

    // Writes or removes the note of the backup made before an update. It is committed at once, before the update changes
    // anything. A write that fails is no reason to stop: the next try then backs up again.
    private static void Note(SqliteConnection c, string? note)
    {
        try
        {
            using var tx = c.BeginTransaction();
            if (note is null) SettingsRepository.Remove(c, tx, SettingsRepository.VersionBackupKey);
            else SettingsRepository.Put(c, tx, SettingsRepository.VersionBackupKey, note);
            tx.Commit();
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"The backup made before this version could not be noted: {e.Message}");
        }
    }

    // The open is complete: the version is noted and the note of its backup goes, together, so that after any later change
    // of version a new backup is made. A disk too full for it must not keep the library closed. False when not written.
    private static async Task<bool> NoteOpenedAsync(SqliteDatabase db, string? newVersion)
    {
        if (newVersion is null)
        {
            using var c = db.OpenReader();
            if (SettingsRepository.Read(c, null, SettingsRepository.VersionBackupKey) is null) return true;
        }

        try
        {
            await db.Writer.RunAsync((c, tx) =>
            {
                if (newVersion is not null) SettingsRepository.Put(c, tx, SettingsRepository.LastVersionKey, newVersion);
                SettingsRepository.Remove(c, tx, SettingsRepository.VersionBackupKey);
                return 0;
            });
            return true;
        }
        catch (SqliteException e)
        {
            Trace.TraceWarning($"The version that had the library could not be noted: {e.Message}");
            return false;
        }
    }

    // library.db is in place, so the restore that put it there is over: backups taken from now on must not carry its mark.
    private static async Task ForgetRestoreMarkAsync(SqliteDatabase db)
    {
        using (var c = db.OpenReader())
        {
            if (SettingsRepository.Read(c, null, LibraryRestore.AsideKey) is null) return;
        }

        await db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Remove(c, tx, LibraryRestore.AsideKey);
            return 0;
        });
    }

    // An empty or schema-less library.db beside what a library leaves behind is a lost database, not a new one: told as
    // damaged (SQLite's "not a database"), so that a backup is offered. A Create that crashed before its schema has none of
    // these, and opens.
    private static void RefuseEmptied(SqliteConnection c, IFileStore files, LibraryLayout defaults)
    {
        using var version = c.Cmd("PRAGMA user_version");
        if ((long)version.ExecuteScalar()! != 0) return;
        if (files.Exists(defaults.ThumbsDb)
            || BackupService.NewestFirst(files, defaults.BackupFolder).Any()
            || LibraryMarker.Read(files, defaults.FilesRoot, null).Verdict != MarkerVerdict.None
            || FilesRootProbe.HoldsStoredNames(files, defaults))
        {
            throw new SqliteException("The library database is empty.", 26);
        }
    }

    private static void EnsureRootFolders(IFileStore files, LibraryLayout layout)
    {
        files.EnsureDirectory(layout.StagingDir);
        files.EnsureDirectory(layout.TrashDir);
        files.EnsureDirectory(layout.DecodingDir);
    }

    // A configured backup folder on a drive that is not there must not make the migration, and so the open, fail, or leave
    // a new version without its backup.
    private static string BackUpWithFallback(string reason, string? beforeVersion, BackupService configured, LibraryLayout defaults,
        LibraryLayout configuredLayout, SqliteDatabase db, IClock clock, IFileStore files)
    {
        try
        {
            return configured.Create(reason, beforeVersion);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException
                                  && !LibraryPaths.SamePath(configuredLayout.BackupFolder, defaults.BackupFolder))
        {
            Trace.TraceWarning($"The backup folder '{configuredLayout.BackupFolder}' cannot be used; the backup before the update goes to '{defaults.BackupFolder}': {e.Message}");
            return new BackupService(defaults, db, clock, files).Create(reason, beforeVersion);
        }
    }

    /// <summary>
    /// Looks at the files folder again while <see cref="FilesRootAvailable"/> is false. When it is this library's
    /// (<see cref="FilesRootProbe"/>), makes its folders, runs <paramref name="beforeAvailable"/> (start-up work that must
    /// come before anything reads a file) and marks it available. Returns whether it is available now. A library that holds
    /// no file has its missing folder made again when the folder above it is there.
    /// </summary>
    /// <param name="useAnyway">The user's word that the recorded folder is the library's although files are missing from
    /// it: the folder only has to be reachable (<see cref="LibraryPaths.CanReachFilesRoot"/>), see
    /// <see cref="FilesRootVouched"/>.</param>
    public async Task<bool> AttachFilesRootAsync(Func<Task> beforeAvailable, bool useAnyway = false)
    {
        ArgumentNullException.ThrowIfNull(beforeAvailable);
        await _attaching.WaitAsync().ConfigureAwait(false);
        try
        {
            if (FilesRootAvailable) return true;
            var layout = Layout;
            var vouched = _vouched;
            try
            {
                await TakeOverIdAsync(layout).ConfigureAwait(false);
                if (useAnyway)
                {
                    // Another library's mark outweighs the user's word.
                    if (!LibraryPaths.CanReachFilesRoot(Files, layout.FilesRoot) || Marker(layout.FilesRoot).Verdict == MarkerVerdict.Foreign) return false;
                    using var c = Db.OpenReader();
                    using var newest = c.Cmd("SELECT coalesce(max(id), 0) FROM files");
                    vouched = new Vouched(
                        [.. FilesRootProbe.Sample(c, includeReported: true)
                            .Where(s => FilesRootProbe.IsThere(Files, layout, s.Sha, s.Ext)).Select(s => (s.Sha, s.Ext))],
                        (long)newest.ExecuteScalar()!);
                }
                else
                {
                    MakeEmptyLibrarysFolder(layout);
                    if (!FilesRootProbe.IsUsable(Files, Db, layout)) return false;
                }

                EnsureRootFolders(Files, layout);
                await ClaimFilesRootAsync(layout, userSaysSo: useAnyway).ConfigureAwait(false);
                if (useAnyway && vouched is not null) vouched = vouched with { Marked = Marker(layout.FilesRoot).Verdict == MarkerVerdict.Ours };
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be used: {e.Message}");
                return false;
            }

            var before = _vouched;
            _vouched = vouched;
            Attaching = true;
            var attached = false;
            try
            {
                await beforeAvailable().ConfigureAwait(false);
                attached = true;
            }
            finally
            {
                Attaching = false;
                if (!attached) _vouched = before;
            }

            _filesRootAvailable = true;
            return true;
        }
        finally
        {
            _attaching.Release();
        }
    }

    // With no file and no held copy there is nothing a wrong folder could cost. An existing folder is never taken over.
    private void MakeEmptyLibrarysFolder(LibraryLayout layout)
    {
        var root = layout.FilesRoot;
        if (Directory.Exists(root) || File.Exists(root) || Path.GetDirectoryName(root) is not { } parent || !Directory.Exists(parent)) return;
        using (var c = Db.OpenReader())
        {
            if (!FilesRootProbe.LibraryIsEmpty(c)) return;
        }

        EnsureRootFolders(Files, layout);
    }

    /// <summary>
    /// How many of the files the library keeps (stored, trashed or held for review, those already reported left out) are not
    /// in the files folder, and of how many; null when the folder cannot be reached. It looks at every file: call it off the
    /// UI thread.
    /// </summary>
    public (int Missing, int Total)? CountMissingFiles(CancellationToken ct = default)
    {
        var layout = Layout;
        try
        {
            if (!LibraryPaths.CanReachFilesRoot(Files, layout.FilesRoot)) return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be read: {e.Message}");
            return null;
        }

        int missing = 0, total = 0;
        using var c = Db.OpenReader();
        using (var cmd = c.Cmd("""
                   SELECT sha256, ext FROM files
                    WHERE storage='store'
                      AND id NOT IN (SELECT file_id FROM findings WHERE file_id IS NOT NULL AND kind = $missing)
                   """).P("$missing", LibraryCheck.Missing))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                ct.ThrowIfCancellationRequested();
                total++;
                if (!FilesRootProbe.IsThere(Files, layout, Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1))) missing++;
            }
        }

        foreach (var name in ImportReviewRepository.StagedNames(c))
        {
            ct.ThrowIfCancellationRequested();
            total++;
            if (!Files.Exists(Path.Combine(layout.StagingDir, name))) missing++;
        }

        return (missing, total);
    }

    /// <summary>
    /// The one proof every step needs before it acts on a file not being there (forgets its row, reports it missing, repairs
    /// staging, records a trash or restore without it): the files folder is this library's now. Ask right before, and again
    /// after looking for the files and before committing what was concluded. When the folder is not (a drive pulled while
    /// the library is open), it is marked unavailable and <see cref="FilesRootLost"/> is raised.
    /// </summary>
    public bool ProveFilesRoot()
    {
        if (!FilesRootAvailable && !Attaching) return false;
        var layout = Layout;
        // A folder that took the mark on the user's word and lacks it now is another one: what was vouched for is only asked
        // of a folder that would not take it.
        if (FilesRootProbe.IsUsable(Files, Db, layout) || (_vouched is { Marked: false } vouched && StillAsVouched(vouched, layout))) return true;
        if (!Attaching)
        {
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' is not this library's any more.");
            _filesRootAvailable = false;
            FilesRootLost?.Invoke();
        }

        return false;
    }

    // What was there when the user vouched for the folder, and what was imported since, still is: a quarter of what the
    // library still has of it. With nothing of either there is nothing to judge by (and nothing is deleted: DeletionsOff).
    private bool StillAsVouched(Vouched vouched, LibraryLayout layout)
    {
        try
        {
            // Another library's mark outweighs the user's word.
            if (!LibraryPaths.CanReachFilesRoot(Files, layout.FilesRoot) || Marker(layout.FilesRoot).Verdict == MarkerVerdict.Foreign) return false;
            using var c = Db.OpenReader();
            var kept = vouched.Files.Where(v => FilesRepository.GetBySha(c, null, v.Sha) is not null).ToList();
            using (var cmd = c.Cmd("SELECT sha256, ext FROM files WHERE id > $id AND storage='store' ORDER BY id DESC LIMIT 16")
                       .P("$id", vouched.LastId))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) kept.Add((Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1)));
            }

            return kept.Count(v => FilesRootProbe.IsThere(Files, layout, v.Sha, v.Ext)) >= (kept.Count + 3) / 4;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or SqliteException)
        {
            Trace.TraceWarning($"The files folder '{layout.FilesRoot}' cannot be judged: {e.Message}");
            return false;
        }
    }

    /// <summary>Refuses an action that needs the files while they are not there.</summary>
    /// <exception cref="FilesRootUnavailableException">Nothing was changed.</exception>
    internal void RequireFilesRoot()
    {
        if (!FilesRootAvailable) throw new FilesRootUnavailableException();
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
    /// Only <c>MoveFilesRoot</c> and <c>RelocateFilesRoot</c> call this, after their switch committed and while they hold the
    /// maintenance gate exclusively (spec §3): <paramref name="newRoot"/> (normalised) becomes the files root of
    /// <see cref="Settings"/> and <see cref="Layout"/>.
    /// </summary>
    /// <param name="keepVouched">A move copies what the old folder had: what the user vouched for is still not all there.
    /// A relocation has seen every file.</param>
    internal void SwitchFilesRoot(string newRoot, bool keepVouched = false)
    {
        if (!keepVouched) _vouched = null;   // said of the old folder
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
            _attaching.Dispose();
        }
    }
}
