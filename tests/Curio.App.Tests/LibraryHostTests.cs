using Curio.Media.Platform;
using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Data.Folders;
using Curio.Data.Tags;
using Curio.Core.Files;
using Curio.Core.Folders;
using Curio.Core.Jobs;
using Curio.Data.Export;
using Curio.Core.Thumbs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Tests;
using Curio.Media.Files;
using Curio.Media.Tests;
using Curio.Media.Video;
using Curio.TestSupport;
using SortKey = Curio.Core.Search.SortKey;

namespace Curio.App.Tests;

public class LibraryHostTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<LibraryOpenException> FailsAsync(Task<LibraryHost> open)
    {
        var e = await Assert.ThrowsAsync<LibraryOpenException>(() => open);
        return e;
    }

    private static void AssertLockIsFree(string root) => LibraryLock.Acquire(Path.Combine(root, "library.lock")).Dispose();

    private static string ImportPayload(string source) =>
        JsonSerializer.Serialize(new ImportJobPayload(source, Path.GetFileName(source), false), JobJson.Default.ImportJobPayload);

    // ---- opening, creating and refusing

    // Final review J-M6: lost after the open looked and before the host listens, the folder must not pass for there.
    [Fact]
    public void The_app_looks_for_known_sync_clients()
    {
        var detector = Assert.IsType<SyncFolderDetector>(PlatformFactory.CreateDefault().SyncDetector);
        Assert.IsType<WindowsKnownClientRoots>(detector.KnownClients);
    }

    [Fact]
    public async Task A_files_folder_lost_while_the_library_opens_is_told_and_holds_the_file_jobs()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        Curio.Data.Library.LibrarySession? opening = null;
        var options = f.Options() with
        {
            WrapAnalyzer = (session, analyzer) =>
            {
                opening = session;
                return analyzer;
            },
            Step = step =>
            {
                if (step != "sync.checked") return;
                Directory.Move(f.FilesRoot, f.FilesRoot + "-away");
                Assert.False(opening!.ProveFilesRoot());
            },
        };

        await using var host = await f.OpenAsync(options: options);

        var seen = new List<HostNotice>(host.StartupNotices);
        host.Notice += seen.Add;
        Assert.Single(seen.OfType<FilesRootUnavailableNotice>());
        Assert.True(host.Scheduler.IsPaused(Curio.Data.Import.ImportPipeline.JobType));
        Assert.True(host.Scheduler.IsPaused(ExportJob.JobType));
    }

    [Fact]
    public async Task Imports_into_folders_reach_the_folder_tree()
    {
        using var f = new HostFixture();
        string Payload(string name, string folder)
        {
            var path = Path.Combine(f.Tmp.Path, name);
            File.WriteAllText(path, name);
            return JsonSerializer.Serialize(new ImportJobPayload(path, name, false, new FolderTarget(null, [folder])),
                JobJson.Default.ImportJobPayload);
        }

        static async Task HasAsync(LibraryHost host, string folder)
        {
            var until = DateTime.UtcNow + Timeout;
            while (host.Folders.Tree.Find([folder]) is null && DateTime.UtcNow < until) await Task.Delay(20, Ct);
            Assert.NotNull(host.Folders.Tree.Find([folder]));
        }

        // Queued before the open: it may run before the host has its folder service.
        await using (var first = await f.OpenAsync(create: true))
        {
            first.Scheduler.Pause(ImportPipeline.JobType, "test");
            await first.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [Payload("early.txt", "Early")]);
        }

        await using var host = await f.OpenAsync();
        await HasAsync(host, "Early");

        var told = new TaskCompletionSource<FoldersChanged>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Folders.Changed += change =>
        {
            if (change.Files.Count > 0 && host.Folders.Tree.Find(["Late"]) is not null) told.TrySetResult(change);
        };
        await host.Scheduler.EnqueueManyAsync(ImportPipeline.JobType, [Payload("late.txt", "Late")]);
        await told.Task.WaitAsync(Timeout, Ct);

        // An action of Import review tells the folders too.
        using var img = ReviewFixture.Photo(400, 300, 11);
        var original = Path.Combine(f.Tmp.Path, "orig.png");
        var half = Path.Combine(f.Tmp.Path, "half.jpg");
        img.WriteToFile(original);
        using (var small = img.Resize(0.5)) small.Jpegsave(half, q: 75);
        await host.Pipeline.ImportAsync(new Core.Import.ImportRequest(original, "orig.png", false), Ct);
        await host.Pipeline.ImportAsync(new Core.Import.ImportRequest(half, "half.jpg", false, new FolderTarget(null, ["Held"])), Ct);
        long id;
        using (var c = host.Session.Db.OpenReader()) id = Assert.Single(Curio.Data.Repositories.ImportReviewRepository.List(c)).Id;

        await host.Review.ImportAnywayAsync(id);

        await HasAsync(host, "Held");
    }

    [Fact]
    public async Task Creates_and_opens()
    {
        using var f = new HostFixture();

        await using (var host = await f.OpenAsync(create: true))
        {
            Assert.True(File.Exists(Path.Combine(f.Root, "library.db")));
            Assert.Equal(f.Root, host.Session.Layout.LibraryRoot);
            Assert.NotNull(host.Scheduler);
            Assert.NotNull(host.Jobs);
            Assert.NotNull(host.Pipeline);
            Assert.NotNull(host.Review);
            Assert.NotNull(host.Trash);
            Assert.NotNull(host.Check);
            Assert.NotNull(host.Move);
            Assert.NotNull(host.Thumbs);
            Assert.NotNull(host.Search);
            Assert.NotNull(host.Media);
            Assert.NotNull(host.RecycleBin);
            Assert.NotNull(host.SyncDetector);
            Assert.NotNull(host.Maintenance);
            Assert.Equal([new FfmpegNotice(FfmpegStatus.Missing)], host.StartupNotices);   // the fixture has no ffmpeg; nothing else to tell
        }

        await using var again = await f.OpenAsync();   // closed properly: the lock is free and the library opens
        Assert.Equal(f.Root, again.Session.Layout.LibraryRoot);
    }

    [Fact]
    public async Task Create_over_existing_is_AlreadyExists()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();

        var e = await FailsAsync(f.OpenAsync(create: true));

        Assert.Equal(OpenFailure.AlreadyExists, e.Failure);
        await using var host = await f.OpenAsync();   // the library that was there is untouched
    }

    [Fact]
    public async Task Open_missing_is_NotALibrary()
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.NotALibrary, e.Failure);
        Assert.Equal(OpenFailure.NotALibrary, (await FailsAsync(LibraryHost.OpenAsync(new HostOpenRequest(Path.Combine(f.Tmp.Path, "nothing"), false),
            f.Platform(), new RecordingProgress(), Ct, f.Options()))).Failure);
    }

    [Fact]
    public async Task Second_open_is_Locked()
    {
        using var f = new HostFixture();
        await using (var first = await f.OpenAsync(create: true))
        {
            var e = await FailsAsync(f.OpenAsync());

            Assert.Equal(OpenFailure.Locked, e.Failure);
            Assert.Equal(f.Root, first.Session.Layout.LibraryRoot);   // the first stays open and usable
        }

        await using var third = await f.OpenAsync();
    }

    [Fact]
    public async Task Too_new_is_TooNew()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("PRAGMA user_version = 999");

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.TooNew, e.Failure);
        AssertLockIsFree(f.Root);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public async Task An_early_library_is_refused_and_left_alone(int version)
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);
        var db = Path.Combine(f.Root, "library.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "library", "version-7.db"), db);
        f.Sql($"PRAGMA user_version = {version}");
        var before = File.ReadAllBytes(db);

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.TooOld, e.Failure);
        Assert.False(e.DatabaseDamaged);
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.Equal(["library.db", "library.lock"], Directory.EnumerateFileSystemEntries(f.Root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
        AssertLockIsFree(f.Root);
    }

    // A backup put in place by hand is not in WAL mode: opening it for writing would switch it.
    [Fact]
    public async Task An_early_library_without_a_write_ahead_log_is_left_alone()
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);
        var db = Path.Combine(f.Root, "library.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "library", "version-7.db"), db);
        f.Sql("PRAGMA journal_mode=DELETE; PRAGMA user_version = 6");
        var before = File.ReadAllBytes(db);

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.TooOld, e.Failure);
        Assert.Equal(before, File.ReadAllBytes(db));
        Assert.Equal(["library.db", "library.lock"], Directory.EnumerateFileSystemEntries(f.Root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
    }

    // What a crash leaves: the last changes, the version among them, are in the -wal only.
    [Fact]
    public async Task An_early_library_with_changes_in_its_journal_is_left_alone()
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);
        var db = Path.Combine(f.Root, "library.db");
        var scratch = Path.Combine(f.Tmp.Path, "scratch.db");
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "library", "version-7.db"), scratch);
        using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = scratch, Pooling = false }.ToString()))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0; PRAGMA user_version = 6";
            cmd.ExecuteNonQuery();
            File.Copy(scratch, db);   // while the connection is open
            File.Copy(scratch + "-wal", db + "-wal");
        }

        var (database, wal) = (File.ReadAllBytes(db), File.ReadAllBytes(db + "-wal"));

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.TooOld, e.Failure);
        Assert.Equal(database, File.ReadAllBytes(db));
        Assert.Equal(wal, File.ReadAllBytes(db + "-wal"));
        Assert.Equal(["library.db", "library.db-wal", "library.lock"],
            Directory.EnumerateFileSystemEntries(f.Root).Select(p => Path.GetFileName(p)!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Garbage_db_is_Unreadable_and_releases_the_lock()
    {
        using var f = new HostFixture();
        Directory.CreateDirectory(f.Root);
        await File.WriteAllBytesAsync(Path.Combine(f.Root, "library.db"), Enumerable.Repeat((byte)0x5A, 8192).ToArray(), Ct);

        var e = await FailsAsync(f.OpenAsync());

        Assert.Equal(OpenFailure.Unreadable, e.Failure);
        Assert.False(string.IsNullOrWhiteSpace(e.Detail));
        AssertLockIsFree(f.Root);
        Assert.Equal(8192, new FileInfo(Path.Combine(f.Root, "library.db")).Length);   // the file stays as it was
    }

    [Fact]
    public async Task A_failure_after_the_library_opened_unwinds_it_and_releases_the_lock()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var steps = new StepLog();
        steps.At("pipeline.built", () => throw new IOException("disk went away"));

        var e = await FailsAsync(f.OpenAsync(options: f.Options(steps)));

        Assert.Equal(OpenFailure.Unreadable, e.Failure);
        Assert.Contains("disk went away", e.Detail, StringComparison.Ordinal);
        AssertLockIsFree(f.Root);

        var other = new StepLog();
        other.At("staging.repaired", () => throw new InvalidOperationException("a bug"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.OpenAsync(options: f.Options(other)));   // not an open failure: passes through
        AssertLockIsFree(f.Root);
        await using var host = await f.OpenAsync();
    }

    [Fact]
    public async Task Open_runs_off_the_calling_thread()
    {
        using var f = new HostFixture();
        var progress = new RecordingProgress();
        var callerThread = 0;
        LibraryHost? host = null;
        var caller = new Thread(() =>
        {
            callerThread = Environment.CurrentManagedThreadId;
            host = f.OpenAsync(create: true, progress: progress).GetAwaiter().GetResult();   // this thread is no UI thread: it may wait
        });

        caller.Start();
        Assert.True(caller.Join(Timeout));

        Assert.NotNull(host);
        await using var _ = host;
        Assert.NotEmpty(progress.Threads);
        Assert.DoesNotContain(callerThread, progress.Threads);
    }

    [Fact]
    public async Task Reports_stages_in_order()
    {
        using var f = new HostFixture();
        var created = new RecordingProgress();
        await using (var host = await f.OpenAsync(create: true, progress: created)) { }
        Assert.Equal([OpenStage.Locking, OpenStage.Repairing, OpenStage.Ready], created.Stages);   // nothing to migrate: no Migrating

        var plain = new RecordingProgress();
        await using (var host = await f.OpenAsync(progress: plain)) { }
        Assert.Equal([OpenStage.Locking, OpenStage.Repairing, OpenStage.Ready], plain.Stages);

        // A database with tables and no version still gets the schema, with a backup first: what a later format change will do.
        var other = new HostFixture();
        using var _ = other;
        Directory.CreateDirectory(other.Root);
        other.Sql("CREATE TABLE legacy(x INTEGER)");
        var migrating = new RecordingProgress();
        await using (var host = await other.OpenAsync(progress: migrating))
        {
            Assert.Equal(7, host.Session.Db.UserVersion);
        }

        Assert.Equal([OpenStage.Locking, OpenStage.Migrating, OpenStage.Repairing, OpenStage.Ready], migrating.Stages);
        Assert.Single(Directory.GetFiles(Path.Combine(other.Root, "backups"), "library-*.db"));   // the pre-migration backup
    }

    [Fact]
    public async Task A_cancelled_open_is_cancelled_and_unwinds()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        using var cts = new CancellationTokenSource();
        var steps = new StepLog();
        steps.At("quarantine.cleared", () => cts.Cancel());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            LibraryHost.OpenAsync(new HostOpenRequest(f.Root, false), f.Platform(), new RecordingProgress(), cts.Token, f.Options(steps)));

        AssertLockIsFree(f.Root);
    }

    // ---- start-up order

    [Fact]
    public async Task Start_up_steps_run_in_the_documented_order()
    {
        using var f = new HostFixture();
        var steps = new StepLog();

        await using var host = await f.OpenAsync(create: true, f.Options(steps));

        Assert.Equal(
            [
                "quarantine.read", "quarantine.persisted", "quarantine.cleared", "move.resumed", "pipeline.built", "staging.repaired",
                "handlers.registered", "jobs.resumed", "sync.checked", "tags.opened",
            ],
            steps.Steps);
    }

    [Fact]
    public async Task Quarantine_markers_are_persisted_then_cleared()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var name = new string('a', 64) + ".png";
        Directory.CreateDirectory(f.DecodingDir);
        var marker = Path.Combine(f.DecodingDir, "7-aaaa.marker");
        await File.WriteAllTextAsync(marker, Path.Combine(f.FilesRoot, ".staging", name), Ct);

        var steps = new StepLog();
        var seen = new ConcurrentQueue<string>();
        steps.At("quarantine.persisted", () => seen.Enqueue($"persisted: marker {(File.Exists(marker) ? "there" : "gone")}, row {string.Join(',', f.Rows("SELECT name FROM quarantined"))}"));
        steps.At("quarantine.cleared", () => seen.Enqueue($"cleared: marker {(File.Exists(marker) ? "there" : "gone")}"));
        await using (var host = await f.OpenAsync(options: f.Options(steps))) { }

        Assert.Equal([$"persisted: marker there, row {name}", "cleared: marker gone"], seen);   // saved and committed first, deleted second
        Assert.Equal([name], f.Rows("SELECT name FROM quarantined"));
        Assert.Empty(Directory.GetFiles(f.DecodingDir));
    }

    [Fact]
    public async Task Unreadable_quarantine_folder_does_not_block_open()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        Directory.CreateDirectory(f.DecodingDir);
        var marker = Path.Combine(f.DecodingDir, "7-bbbb.marker");
        await File.WriteAllTextAsync(marker, Path.Combine(f.FilesRoot, ".staging", new string('b', 64) + ".png"), Ct);
        // Listing the folder fails, as for a folder this process may not read (chmod 000 does nothing to root, so the store throws).
        var files = new EnumerateHookStore(dir => { if (dir.EndsWith(".decoding", StringComparison.Ordinal)) throw new UnauthorizedAccessException("no access to " + dir); });
        using var trace = CapturingTraceListener.Attach();
        var steps = new StepLog();

        await using (var host = await f.OpenAsync(options: f.Options(steps), files: files))
        {
            Assert.NotNull(host.Pipeline);
        }

        Assert.True(File.Exists(marker));                                  // the markers stay where they were
        Assert.Empty(f.Rows("SELECT name FROM quarantined"));
        Assert.Contains(trace.Lines, l => l.Contains(f.DecodingDir, StringComparison.Ordinal) && l.Contains("marker", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("move.resumed", steps.Steps);                     // and opening went on
    }

    [Fact]
    public async Task Staging_repair_runs_before_jobs_resume()
    {
        using var f = new HostFixture();
        string source;
        await using (var host = await f.OpenAsync(create: true))
        {
            source = Path.Combine(f.Tmp.Path, "photo.txt");
            await File.WriteAllTextAsync(source, "a queued import", Ct);
            host.Scheduler.Pause(ImportPipeline.JobType, "test");   // the job is saved and waits
            await host.Scheduler.EnqueueAsync(ImportPipeline.JobType, ImportPayload(source));
        }

        var leftover = Path.Combine(f.FilesRoot, ".staging", Guid.NewGuid().ToString("N") + ".part");   // what a crashed copy leaves
        await File.WriteAllTextAsync(leftover, "half a copy", Ct);
        var steps = new StepLog();
        var leftoverAt = new ConcurrentQueue<string>();
        steps.At("jobs.resumed", () => leftoverAt.Enqueue(File.Exists(leftover) ? "still there" : "gone"));
        var jobsBeforeRepair = new ConcurrentQueue<string>();
        steps.At("staging.repaired", () => jobsBeforeRepair.Enqueue(string.Join(',', f.Rows("SELECT state FROM jobs"))));

        await using (var host = await f.OpenAsync(options: f.Options(steps)))
        {
            await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);

            Assert.Equal(["gone"], leftoverAt);                          // repair was done when the jobs resumed
            Assert.Equal(["queued"], jobsBeforeRepair);                  // and no job had run yet
            Assert.Equal(["done"], f.Rows("SELECT state FROM jobs"));
            Assert.Equal(["1"], f.Rows("SELECT count(*) FROM files"));
        }
    }

    [Fact]
    public async Task Pending_move_failure_becomes_a_notice()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");
        var steps = new StepLog();

        await using var host = await f.OpenAsync(options: f.Options(steps));

        var notice = Assert.Single(host.StartupNotices.OfType<MovePendingNotice>());
        Assert.Equal("not/an/absolute/path", notice.Target);
        Assert.Contains("move_files_root.invalid", notice.Error, StringComparison.Ordinal);
        Assert.Contains("sync.checked", steps.Steps);   // opening continued past the failed resume
    }

    /// <summary>Sets a pending files-root move to a target that is not refused by itself.</summary>
    private static void SetPendingMove(HostFixture f, string target) =>
        f.Sql($"INSERT INTO settings(key, value) VALUES ('files_root_move_pending', '{target.Replace("'", "''", StringComparison.Ordinal)}')");

    /// <summary>
    /// Fails what the move's scan asks of the files root while <see cref="Armed"/>: one folder unreadable or a link, or the whole
    /// root listing nothing (an unplugged drive: neither <c>.staging</c> nor <c>.trash</c> is there).
    /// </summary>
    private sealed class ScanFaultStore(string folder, bool unreadable, bool linked, bool unplugged = false) : IFileStore
    {
        private readonly FileStore _inner = new();

        public bool Armed { get; set; }

        private bool Hit(string path) => Armed && string.Equals(path, folder, StringComparison.Ordinal);

        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Flush(Stream stream) => _inner.Flush(stream);
        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
        public void Delete(string path) => _inner.Delete(path);
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<string> EnumerateEntries(string directory) =>
            unplugged && Armed && string.Equals(directory, Path.GetDirectoryName(folder), StringComparison.Ordinal) ? [] : _inner.EnumerateEntries(directory);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
        public bool IsLink(string path) => (linked && Hit(path)) || _inner.IsLink(path);

        public IEnumerable<FileStat> Enumerate(string directory) =>
            unreadable && Hit(directory) ? throw new UnauthorizedAccessException("Access to the path is denied.") : _inner.Enumerate(directory);
    }

    [Theory]
    [InlineData(true, false, false, "denied")]                                  // the folder cannot be listed
    [InlineData(false, true, false, MoveFilesRoot.LinkedFiles)]                 // a library folder is a link
    [InlineData(false, false, true, MoveFilesRoot.UnreachableRoot)]             // the drive is not there
    public async Task A_pending_move_that_cannot_scan_the_current_root_becomes_a_notice_and_the_library_opens(bool unreadable, bool linked, bool unplugged,
        string expected)
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var target = Path.Combine(f.Tmp.Path, "new-root");
        SetPendingMove(f, target);
        var store = new ScanFaultStore(Path.Combine(f.FilesRoot, "00"), unreadable, linked, unplugged);
        var steps = new StepLog();
        steps.At("quarantine.read", () => store.Armed = true);   // only the resume of the move meets the fault
        steps.At("move.resumed", () => store.Armed = false);

        await using var host = await f.OpenAsync(options: f.Options(steps), files: store);

        var notice = Assert.Single(host.StartupNotices.OfType<MovePendingNotice>());
        Assert.Equal(target, notice.Target);
        Assert.Contains(expected, notice.Error, StringComparison.Ordinal);
        Assert.Contains("sync.checked", steps.Steps);
        Assert.Equal(target, host.Move.PendingTarget);   // still pending: the next open tries again, and AbandonPendingAsync can end it
    }

    [Fact]
    public async Task Sync_folder_hits_become_notices()
    {
        using var f = new HostFixture();
        var database = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        var filesRoot = new SyncFolderHit(SyncHitKind.NetworkDrive, "Network");
        f.Sync.Hits[f.Root] = database;
        f.Sync.Hits[f.FilesRoot] = filesRoot;

        await using var host = await f.OpenAsync(create: true);

        Assert.Equal([f.Root, f.FilesRoot], f.Sync.Asked);   // both normalised
        Assert.Contains(new SyncFolderNotice(database, SyncTarget.Database), host.StartupNotices);
        Assert.Contains(new SyncFolderNotice(filesRoot, SyncTarget.FilesRoot), host.StartupNotices);
    }

    [Fact]
    public async Task No_sync_hits_no_sync_notices()
    {
        using var f = new HostFixture();

        await using var host = await f.OpenAsync(create: true);

        Assert.Empty(host.StartupNotices.OfType<SyncFolderNotice>());
    }

    [Fact]
    public async Task The_sync_check_looks_at_the_configured_files_root()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var elsewhere = Path.Combine(f.Tmp.Path, "elsewhere");
        f.Sql($"INSERT INTO settings(key, value) VALUES ('files_root', '{elsewhere.Replace("'", "''")}')");
        Directory.CreateDirectory(Path.Combine(elsewhere, ".staging"));

        await using var host = await f.OpenAsync();

        Assert.Equal([f.Root, elsewhere], f.Sync.Asked.TakeLast(2));   // the first two are the open that created the library
    }

    // ---- media

    [Fact]
    public async Task Missing_ffmpeg_becomes_a_notice()
    {
        using var f = new HostFixture();

        await using var host = await f.OpenAsync(create: true);

        Assert.Null(host.Media.Video);
        Assert.Null(host.Media.Ffmpeg);
        Assert.Contains(new FfmpegNotice(FfmpegStatus.Missing), host.StartupNotices);
        Assert.Contains("ffmpeg/none", host.Media.Analyzer.Capability, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Tampered_ffmpeg_is_not_used()
    {
        using var f = new HostFixture();
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var folder = Path.Combine(f.Tmp.Path, "tampered");
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(Path.Combine(folder, "ffmpeg" + exe), "not ffmpeg", Ct);
        await File.WriteAllTextAsync(Path.Combine(folder, "ffprobe" + exe), "not ffprobe", Ct);
        var tools = FfmpegTools.Locate(folder, new FfmpegManifest("9.1", new string('0', 64), new string('0', 64), "cfg"));
        Assert.Equal(FfmpegStatus.Tampered, tools.Status);

        await using var host = await f.OpenAsync(create: true, new HostOptions { Ffmpeg = tools });

        Assert.Null(host.Media.Video);
        Assert.Null(host.Media.Ffmpeg);
        Assert.Contains(new FfmpegNotice(FfmpegStatus.Tampered), host.StartupNotices);
    }

    [Fact]
    public async Task Ready_ffmpeg_is_shared_by_the_analyzer_and_the_thumbnail_maker()
    {
        using var f = new HostFixture();
        var tools = TestFfmpeg.Require();

        await using var host = await f.OpenAsync(create: true, new HostOptions { Ffmpeg = tools });

        Assert.Same(tools, host.Media.Ffmpeg);
        Assert.NotNull(host.Media.Video);
        Assert.DoesNotContain(host.StartupNotices, n => n is FfmpegNotice);
        Assert.Contains($"ffmpeg/{tools.DecoderVersion}", host.Media.Analyzer.Capability, StringComparison.Ordinal);
        Assert.Contains("fallback/on", host.Media.Analyzer.Capability, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_an_embedded_manifest_ffmpeg_counts_as_missing()
    {
        using var f = new HostFixture();
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        File.WriteAllText(Path.Combine(f.AppFolder, "ffmpeg" + exe), "an unchecked file next to the app");
        File.WriteAllText(Path.Combine(f.AppFolder, "ffprobe" + exe), "an unchecked file next to the app");

        // A shipped app always embeds a manifest; a build without one never runs an exe it cannot check.
        Assert.Equal(FfmpegStatus.Missing, PlatformFactory.LocateFfmpeg(f.AppFolder, embedded: null, developerFolder: null).Status);
        Assert.Equal(FfmpegStatus.Missing, PlatformFactory.LocateFfmpeg(f.AppFolder, embedded: null, developerFolder: "").Status);

        // With a manifest the exes next to the app are hash-checked: these are not what it names.
        var tampered = PlatformFactory.LocateFfmpeg(f.AppFolder, new FfmpegManifest("9.1", new string('0', 64), new string('0', 64), "cfg"), developerFolder: null);
        Assert.Equal(FfmpegStatus.Tampered, tampered.Status);
        Assert.Equal(Path.Combine(f.AppFolder, "ffmpeg" + exe), tampered.FfmpegPath);   // next to the app, where the build copies them

        // A manifest wins over the developer folder: the shipped app never looks elsewhere.
        var shipped = PlatformFactory.LocateFfmpeg(f.AppFolder, new FfmpegManifest("9.1", new string('0', 64), new string('0', 64), "cfg"), developerFolder: f.EmptyFfmpegFolder);
        Assert.Equal(Path.Combine(f.AppFolder, "ffmpeg" + exe), shipped.FfmpegPath);
    }

    [Fact]
    public void Without_an_embedded_manifest_a_named_developer_folder_is_used_unchecked()
    {
        using var f = new HostFixture();
        var ready = TestFfmpeg.Require();

        var named = PlatformFactory.LocateFfmpeg(f.AppFolder, embedded: null, developerFolder: Path.GetDirectoryName(ready.FfmpegPath));

        Assert.Equal(FfmpegStatus.Ready, named.Status);
        Assert.Equal(ready.FfmpegPath, named.FfmpegPath);
    }

    // ---- notices

    [Fact]
    public async Task Pause_changes_become_notices()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;

        host.Scheduler.Pause("import", "disk_full");
        host.Scheduler.Resume("import");

        Assert.Equal([new PauseNotice("import", "disk_full"), new PauseNotice("import", null)], notices);
    }

    [Fact]
    public async Task Notices_raised_before_anyone_subscribes_go_to_the_first_subscriber_in_order()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        // The shell subscribes after a thread hop: resumed imports can pause in the gap, and the banner must not be lost.
        host.Scheduler.Pause("import", "disk_full");
        host.Scheduler.Resume("import");
        host.Scheduler.Pause("thumbs_rebuild", "store_error");

        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;
        host.Scheduler.Resume("thumbs_rebuild");   // after the subscription: delivered live, after the buffered ones

        Assert.Equal(
            [new PauseNotice("import", "disk_full"), new PauseNotice("import", null), new PauseNotice("thumbs_rebuild", "store_error"),
                new PauseNotice("thumbs_rebuild", null)],
            notices);

        // A later subscriber starts with what happens from then on: the buffer was handed over once.
        var second = new ConcurrentQueue<HostNotice>();
        host.Notice += second.Enqueue;
        Assert.Empty(second);
    }

    // ---- folders

    [Fact]
    public async Task Host_opens_and_closes_folders()
    {
        using var f = new HostFixture();
        var host = await f.OpenAsync(create: true);
        var files = SearchSeed.InsertMany(host.Session.Db, 3, (_, _) => { });
        var request = new SearchRequest(SearchParser.Parse("folder:Fate", DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc).Query, LibraryView.All, SortOrder.Default);
        Assert.Empty(await Collect(host, request));

        var folder = (await host.Folders.CreateAsync(null, "Fate", Ct)).Folder!.Value;
        await host.Folders.AddFilesAsync(folder, [files[1]], null, Ct);

        // The service and the search share one index.
        Assert.Equal([files[1]], await Collect(host, request));
        Assert.Equal([files[1]], await Collect(host, new SearchRequest(null, LibraryView.All, new SortOrder(SortKey.FolderOrder, false), new FolderScope(folder, false))));
        Assert.Same(host.Folders.Tree, host.TagIndex.Folders);

        var folders = host.Folders;
        await host.DisposeAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => folders.CreateAsync(null, "late", Ct));
    }

    // ---- tags

    [Fact]
    public async Task The_host_searches_by_tag_and_sees_an_edit()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var files = SearchSeed.InsertMany(host.Session.Db, 3, (_, _) => { });
        var request = new SearchRequest(SearchParser.Parse("cat", DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc).Query, LibraryView.All, SortOrder.Default);
        Assert.Empty(await Collect(host, request));

        await host.Tags.AddAsync([files[1]], [new TagRequest(new TagRef("", "cat"), "cat")], null, Ct);

        Assert.Equal([files[1]], await Collect(host, request));
        Assert.NotNull(host.TagIndex);
        Assert.Empty(host.StartupNotices.OfType<IntegrityNotice>());
    }

    [Fact]
    public async Task A_tag_rename_reaches_the_hosts_smart_folders()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var cat = await host.Tags.EnsureTagAsync(new TagRequest(new TagRef("", "cat"), "cat"), Ct);
        await host.Folders.SaveSmartAsync("Cats", new SmartSearch("cat", LibraryView.All, SortOrder.Default), Ct);
        var told = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Folders.Changed += change => { if (change.Smart) told.TrySetResult(host.Folders.Smart[0].Search.Text); };

        await host.Tags.RenameAsync(cat, new TagRequest(new TagRef("", "dog"), "dog"), false, Ct);

        Assert.Equal("dog", await told.Task.WaitAsync(Timeout, Ct));
    }

    [Fact]
    public async Task A_library_with_looping_tag_rules_opens_and_says_so()
    {
        using var f = new HostFixture();
        await using (var first = await f.OpenAsync(create: true))
        {
            var (a, b) = (TagSeed.Tag(first.Session.Db, "a"), TagSeed.Tag(first.Session.Db, "b"));
            TagSeed.Parent(first.Session.Db, a, b);
            TagSeed.Parent(first.Session.Db, b, a);
        }

        await using var host = await f.OpenAsync();

        Assert.True(host.Tags.RulesBroken);
        Assert.Single(host.StartupNotices.OfType<TagRulesNotice>());
        Assert.Empty(host.StartupNotices.OfType<IntegrityNotice>());
    }

    [Fact]
    public async Task Closing_the_host_ends_a_running_tag_edit_first()
    {
        using var f = new HostFixture();
        var host = await f.OpenAsync(create: true);
        var files = SearchSeed.InsertMany(host.Session.Db, 12_000, (_, _) => { });
        Task? closing = null;

        var edit = await host.Tags.AddAsync(files, [new TagRequest(new TagRef("", "cat"), "cat")],
            new Reports(_ => closing ??= host.DisposeAsync().AsTask()), Ct);
        await closing!.WaitAsync(Timeout, Ct);   // a failed close (the database closed under the edit) throws here

        Assert.True(edit.Cancelled);
        Assert.Null(edit.Error);
        AssertLockIsFree(f.Root);
    }

    private static List<string> Matches(LibraryHost host)
    {
        using var c = host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT name, ifnull(match_count, '-') FROM tags ORDER BY name";
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add($"{r.GetString(0)} {r.GetValue(1)}");
        return lines;
    }

    private static async Task AssertMatches(LibraryHost host, params string[] expected)
    {
        var limit = DateTime.UtcNow + Timeout;
        while (!Matches(host).SequenceEqual(expected) && DateTime.UtcNow < limit) await Task.Delay(10, Ct);
        Assert.Equal(expected, Matches(host));
    }

    [Fact]
    public async Task Match_counts_are_right_after_a_start_and_follow_rule_and_trash_changes()
    {
        using var f = new HostFixture();
        long[] files;
        await using (var first = await f.OpenAsync(create: true))
        {
            files = [.. SearchSeed.InsertMany(first.Session.Db, 3, (_, _) => { })];
            var (cat, animal) = (TagSeed.Tag(first.Session.Db, "cat"), TagSeed.Tag(first.Session.Db, "animal"));
            TagSeed.Give(first.Session.Db, cat, files[0], files[1]);
            TagSeed.Parent(first.Session.Db, cat, animal);
        }

        await using var host = await f.OpenAsync(options: Quick(f));
        host.Maintenance.Start();
        await AssertMatches(host, "animal 2", "cat 2");

        await host.Tags.AddAsync([files[2]], [new TagRequest(new TagRef("", "cat"), "cat")], null, Ct);
        await AssertMatches(host, "animal 3", "cat 3");

        await host.Trash.TrashAsync(files[0]);
        await AssertMatches(host, "animal 2", "cat 2");
        await host.Trash.RestoreAsync(files[0]);
        await AssertMatches(host, "animal 3", "cat 3");

        var cat2 = (await host.Suggest.FindAsync("", "cat", Ct))!.Id;
        var animal2 = (await host.Suggest.FindAsync("", "animal", Ct))!.Id;
        await host.Tags.RemoveParentAsync(cat2, animal2, Ct);
        await AssertMatches(host, "animal -", "cat -");
    }

    [Fact]
    public async Task Closing_the_host_stops_a_recount_that_waits_for_a_search()
    {
        using var f = new HostFixture();
        var host = await f.OpenAsync(create: true, Quick(f));
        var cat = await host.Tags.EnsureTagAsync(new TagRequest(new TagRef("", "cat"), "cat"), Ct);
        var animal = await host.Tags.EnsureTagAsync(new TagRequest(new TagRef("", "animal"), "animal"), Ct);
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        host.Maintenance.SearchStarted();   // and never ends

        await host.Tags.AddParentAsync(cat, animal, Ct);
        await Task.Delay(200, Ct);   // only gives a wrong implementation the time to show it
        Assert.Equal(["animal -", "cat -"], Matches(host));

        await host.DisposeAsync().AsTask().WaitAsync(Timeout, Ct);
        AssertLockIsFree(f.Root);
    }

    [Fact]
    public async Task Check_library_waits_for_a_search_before_it_recounts_the_tags()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true, Quick(f));
        host.Maintenance.SearchStarted();

        var check = host.Check.VerifyAllAsync(new Progress<double>(), Ct);
        await Task.WhenAny(check, Task.Delay(500, Ct));
        Assert.False(check.IsCompleted);

        host.Maintenance.SearchEnded();
        await check.WaitAsync(Timeout, Ct);
    }

    // ---- export

    private sealed class SettableSpace : Curio.Core.Files.IFreeSpace
    {
        public long Bytes { get; set; } = long.MaxValue;
        public long AvailableBytes(string directory) => Bytes;
    }

    // Imports one image and returns its id.
    private static async Task<long> ImportOneAsync(HostFixture f, LibraryHost host)
    {
        var source = PngFiles.ZeroPng(f.Tmp.Path, "picture.png", 16, 16, 8, 2);
        await host.Scheduler.EnqueueAsync(Curio.Data.Import.ImportPipeline.JobType, ImportPayload(source));
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        return long.Parse(Assert.Single(f.Rows("SELECT id FROM files")), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task An_export_writes_the_files_and_a_refused_target_enqueues_nothing()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);
        var id = await ImportOneAsync(f, host);
        var target = Directory.CreateDirectory(Path.Combine(f.Tmp.Path, "out")).FullName;

        var refused = await host.ExportAsync(new ExportRequest(f.FilesRoot, [id], null, false, "{name}", false));
        var started = await host.ExportAsync(new ExportRequest(target + Path.DirectorySeparatorChar, [id], null, false, "{name}", false));
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);

        Assert.Equal(new ExportStart(ExportTargetProblem.InsideLibrary, null), refused);
        Assert.Null(started.Problem);
        Assert.NotNull(started.BatchId);
        Assert.Equal(["done"], f.Rows("SELECT state FROM jobs WHERE type = 'export'"));
        Assert.Equal(["exported"], f.Rows("SELECT done FROM export_items"));
        Assert.Equal(["picture.png"], Directory.GetFiles(target).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_export_set_aside_holds_no_job_type_stays_so_after_a_restart_and_is_continued()
    {
        using var f = new HostFixture();
        var space = new SettableSpace();
        var target = Directory.CreateDirectory(Path.Combine(f.Tmp.Path, "out")).FullName;
        var notices = new List<HostNotice>();
        await using (var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, true), f.Platform() with { FreeSpace = space },
                         new RecordingProgress(), Ct, f.Options()))
        {
            host.Notice += n => { lock (notices) notices.Add(n); };
            var id = await ImportOneAsync(f, host);
            space.Bytes = 0;
            await host.ExportAsync(new ExportRequest(target, [id], null, false, "{name}", false));
            await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);

            lock (notices) Assert.DoesNotContain(notices, n => n is PauseNotice);
            Assert.False(host.Scheduler.IsPaused(Curio.Data.Export.ExportJob.JobType));
            Assert.False(host.Scheduler.IsPaused(Curio.Data.Import.ImportPipeline.JobType));
            Assert.Empty(Directory.GetFileSystemEntries(target));
        }

        await using var again = await f.OpenAsync();
        await again.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(["failed|disk_full"], f.Rows("SELECT state || '|' || last_error FROM jobs WHERE type = 'export'"));
        Assert.Empty(Directory.GetFileSystemEntries(target));
        var job = long.Parse(Assert.Single(f.Rows("SELECT id FROM jobs WHERE type = 'export'")), System.Globalization.CultureInfo.InvariantCulture);

        await again.ContinueExportAsync(job);
        await again.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);

        Assert.Equal(["done"], f.Rows("SELECT state FROM jobs WHERE type = 'export'"));
        Assert.Equal(["picture.png"], Directory.GetFiles(target).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_cancelled_export_that_was_not_running_loses_its_temporary_file(bool atOpen)
    {
        using var f = new HostFixture();
        var space = new SettableSpace();
        var target = Directory.CreateDirectory(Path.Combine(f.Tmp.Path, "out")).FullName;
        Task<LibraryHost> Open(bool create) => LibraryHost.OpenAsync(new HostOpenRequest(f.Root, create),
            f.Platform() with { FreeSpace = space }, new RecordingProgress(), Ct, f.Options());

        var host = await Open(create: true);
        var id = await ImportOneAsync(f, host);
        space.Bytes = 0;
        await host.ExportAsync(new ExportRequest(target, [id], null, false, "{name}", false));
        await host.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        var job = long.Parse(Assert.Single(f.Rows("SELECT id FROM jobs WHERE type = 'export'")), System.Globalization.CultureInfo.InvariantCulture);
        var token = Assert.Single(f.Rows($"SELECT json_extract(payload, '$.Token') FROM jobs WHERE id = {job}"));
        var part = Path.Combine(target, $"~curio-{token}-0.part");
        File.WriteAllText(part, "left by a crash");

        // Queued again, with its planned rows, and not running.
        host.Scheduler.Pause(Curio.Data.Export.ExportJob.JobType, Curio.Core.Jobs.JobScheduler.StoreErrorReason);
        await host.ContinueExportAsync(job);
        Assert.Equal(["queued"], f.Rows($"SELECT state FROM jobs WHERE id = {job}"));

        if (atOpen)
        {
            await host.DisposeAsync();
            f.Sql($"UPDATE jobs SET state = 'cancelled' WHERE id = {job}");
            host = await Open(create: false);
        }
        else
        {
            Assert.True(host.Scheduler.Cancel(job));
        }

        await host.DisposeAsync();   // waits for the clean-up

        Assert.False(File.Exists(part));
    }

    private sealed class Reports(Action<int> report) : IProgress<int>
    {
        public void Report(int value) => report(value);
    }

    private static async Task<List<long>> Collect(LibraryHost host, SearchRequest request)
    {
        var ids = new List<long>();
        await foreach (var chunk in host.Search.StreamIdsAsync(request, Ct)) ids.AddRange(chunk);
        return ids;
    }

    // ---- shutdown

    [Fact]
    public async Task Dispose_runs_the_steps_in_order()
    {
        using var f = new HostFixture();
        var steps = new StepLog();
        var host = await f.OpenAsync(create: true, f.Options(steps));

        await host.DisposeAsync();
        await host.DisposeAsync();   // a second dispose does nothing

        Assert.Equal(
            ["dispose.maintenance", "dispose.match_counts", "dispose.scheduler", "dispose.export_sweeps", "dispose.loop_queue", "dispose.pipeline", "dispose.near_match", "dispose.thumbnails", "dispose.tags", "dispose.folders", "dispose.library"],
            steps.Steps.Where(s => s.StartsWith("dispose.", StringComparison.Ordinal)));
        AssertLockIsFree(f.Root);
    }

    [Fact]
    public async Task Dispose_continues_after_a_failing_step()
    {
        using var f = new HostFixture();
        var steps = new StepLog();
        steps.At("dispose.scheduler", () => throw new InvalidOperationException("scheduler would not stop"));
        steps.At("dispose.near_match", () => throw new IOException("index would not close"));
        var host = await f.OpenAsync(create: true, f.Options(steps));

        var e = await Assert.ThrowsAsync<AggregateException>(() => host.DisposeAsync().AsTask());

        Assert.Equal(2, e.InnerExceptions.Count);
        Assert.Contains(e.InnerExceptions, x => x is InvalidOperationException);
        Assert.Contains(e.InnerExceptions, x => x is IOException);
        Assert.Equal(
            ["dispose.maintenance", "dispose.match_counts", "dispose.scheduler", "dispose.export_sweeps", "dispose.loop_queue", "dispose.pipeline", "dispose.near_match", "dispose.thumbnails", "dispose.tags", "dispose.folders", "dispose.library"],
            steps.Steps.Where(s => s.StartsWith("dispose.", StringComparison.Ordinal)));   // the later steps still ran
        AssertLockIsFree(f.Root);   // the library closed and let go of its lock
        await host.DisposeAsync();  // nothing is retried
    }

    [Fact]
    public async Task One_failing_step_rethrows_that_exception()
    {
        using var f = new HostFixture();
        var steps = new StepLog();
        steps.At("dispose.pipeline", () => throw new InvalidOperationException("pipeline would not stop"));
        var host = await f.OpenAsync(create: true, f.Options(steps));

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => host.DisposeAsync().AsTask());

        Assert.Equal("pipeline would not stop", e.Message);
        AssertLockIsFree(f.Root);
    }

    [Fact]
    public async Task An_imported_animation_gets_its_loop_in_the_background_outside_any_batch()
    {
        using var f = new HostFixture();
        var source = Path.Combine(f.Tmp.Path, "moving.gif");
        using (var dark = NetVips.Image.Black(40, 30, bands: 3))
        using (var light = dark + 200.0)
        using (var stack = dark.Join(light, NetVips.Enums.Direction.Vertical))
        using (var bytes = stack.Cast(NetVips.Enums.BandFormat.Uchar))
        using (var animation = bytes.Mutate(m =>
               {
                   m.Set(NetVips.GValue.GIntType, "page-height", 30);
                   m.Set(NetVips.GValue.ArrayIntType, "delay", new[] { 100, 100 });
               }))
        {
            animation.Gifsave(source);
        }

        await using (var host = await f.OpenAsync(create: true))
        {
            var batch = await host.Jobs.NextBatchIdAsync();
            await host.Scheduler.EnqueueAsync(ImportPipeline.JobType, ImportPayload(source), batchId: batch);
            var deadline = DateTime.UtcNow + Timeout;
            while (f.Rows("SELECT state FROM jobs WHERE type='preview_loop'") is not ["done"])
            {
                Assert.True(DateTime.UtcNow < deadline, "the loop job never finished");
                await Task.Delay(20, Ct);
            }

            Assert.NotNull(host.Session.Thumbs.Get(1, ThumbKind.Loop));
            Assert.Equal((1, 1), await host.Jobs.CountBatchAsync(batch));   // the batch is the import alone
            Assert.Equal([batch], await host.Jobs.ListOpenBatchIdsAsync());
        }

        await using var again = await f.OpenAsync();
        Assert.Empty(f.Rows("SELECT state FROM jobs WHERE type='preview_loop'"));   // finished loop jobs are not kept
    }

    [Fact]
    public async Task Dispose_commits_pending_batch_and_job_resumes_next_open()
    {
        using var f = new HostFixture();
        var source = PngFiles.ZeroPng(f.Tmp.Path, "pending.png", 64, 64, 8, 2);   // an image goes through the analyzer
        var writerBlocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var releaseWriter = new ManualResetEventSlim();
        // After the analysis the import's commit waits in the batcher; a blocker on the writer thread keeps it pending until released.
        var options = f.Options() with
        {
            WrapAnalyzer = (session, inner) => new AfterAnalysisAnalyzer(inner, () =>
            {
                _ = session.Db.Writer.RunAsync((_, _) =>
                {
                    writerBlocked.TrySetResult();
                    releaseWriter.Wait(Timeout);
                    return 0;
                });
            }),
        };

        var host = await f.OpenAsync(create: true, options);
        await host.Scheduler.EnqueueAsync(ImportPipeline.JobType, ImportPayload(source));
        await writerBlocked.Task.WaitAsync(Timeout, Ct);
        // The import has asked for its commit (it waits in the batcher behind the blocked writer): only now may the host close.
        using (var giveUp = CancellationTokenSource.CreateLinkedTokenSource(Ct))
        {
            giveUp.CancelAfter(Timeout);
            while (host.Pipeline.PendingCommits == 0) await Task.Delay(10, giveUp.Token);   // polls a state, never a pass condition by time
        }

        var dispose = host.DisposeAsync().AsTask();
        releaseWriter.Set();
        await dispose.WaitAsync(Timeout, Ct);

        Assert.Equal(["1"], f.Rows("SELECT count(*) FROM files"));        // the batch was committed, not dropped
        Assert.DoesNotContain("failed", f.Rows("SELECT state FROM jobs")); // and its job did not end Failed

        await using var reopened = await f.OpenAsync();
        await reopened.Scheduler.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(["done"], f.Rows("SELECT state FROM jobs"));
        Assert.Equal(["1"], f.Rows("SELECT count(*) FROM files"));        // the resumed job did not import it twice
    }

    [Fact]
    public async Task Restore_newest_backup_after_close()
    {
        using var f = new HostFixture();
        string backup;
        await using (var host = await f.OpenAsync(create: true))
        {
            backup = Path.GetFileName(await host.Session.Backups.CreateAsync("test"));
        }

        var restored = await LibraryHost.RestoreNewestBackupAsync(f.Root, f.Platform());

        Assert.Equal(backup, restored);
        Assert.NotEmpty(Directory.GetFiles(f.Root, "library-damaged-*.db"));
        await using var again = await f.OpenAsync();   // the restored copy opens
    }

    [Fact]
    public async Task Restore_without_a_backup_says_so()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var backups = Path.Combine(f.Root, "backups");
        if (Directory.Exists(backups)) Directory.Delete(backups, recursive: true);

        var e = await Assert.ThrowsAsync<FileNotFoundException>(() => LibraryHost.RestoreNewestBackupAsync(f.Root, f.Platform()));

        Assert.Equal(LibraryRestore.NoBackup, e.Message);
    }

    // ---- maintenance, wired by the host

    [Fact]
    public async Task Maintenance_runs_the_steps_the_brief_lists_in_order()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true);

        Assert.Equal(["quick_check", "backup", "tag_warmup", "match_counts", "check", "trash_purge", "pixel_hash_recompute", "reanalysis", "thumbnail_eviction"],
            host.Maintenance.StepNames);
    }

    private HostOptions Quick(HostFixture f) => f.Options() with
    {
        // The start delay passes at once; the polls of a busy runner come quickly; the periodic drop waits for the dispose.
        MaintenanceDelay = (span, ct) =>
            span == MaintenanceRunner.StartDelay ? Task.CompletedTask
            : span == MaintenanceRunner.IdleDropInterval ? Task.Delay(System.Threading.Timeout.Infinite, ct)
            : Task.Delay(5, ct),
    };

    [Fact]
    public async Task Daily_backup_rotates_to_seven()
    {
        using var f = new HostFixture();
        for (var day = 0; day < 9; day++)
        {
            await using var host = await f.OpenAsync(create: day == 0, Quick(f));
            host.Maintenance.Start();
            await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
            Assert.DoesNotContain(host.StartupNotices, n => n is IntegrityNotice or BackupFailedNotice);
            f.Clock.Advance(TimeSpan.FromHours(25));   // the next run is a day later: a backup is due again
        }

        var backups = Directory.GetFiles(Path.Combine(f.Root, "backups"), "library-*.db").Select(p => Path.GetFileName(p)!).Order().ToList();
        Assert.Equal(7, backups.Count);
        // Days 0 to 8 each made one; the two oldest were rotated away.
        var stamps = Enumerable.Range(0, 9).Select(d => DateTimeOffset.FromUnixTimeMilliseconds(1_700_000_000_000 + d * 25L * 3600 * 1000).UtcDateTime
            .ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture)).Skip(2).Select(s => $"library-{s}.db").ToList();
        Assert.Equal(stamps, backups);
    }

    /// <summary>As <see cref="Quick"/>, but the interval of the periodic work passes when the test releases it.</summary>
    private static (HostOptions Options, Func<Task> Interval) Stepped(HostFixture f)
    {
        var waits = System.Threading.Channels.Channel.CreateUnbounded<TaskCompletionSource>();
        var options = f.Options() with
        {
            MaintenanceDelay = (span, ct) =>
            {
                if (span == MaintenanceRunner.StartDelay) return Task.CompletedTask;
                if (span != MaintenanceRunner.IdleDropInterval) return Task.Delay(5, ct);
                var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                waits.Writer.TryWrite(wait);
                return wait.Task.WaitAsync(ct);
            },
        };
        TaskCompletionSource? current = null;
        // Lets one interval pass and returns once the work after it is done (the next interval is asked for).
        return (options, async () =>
        {
            current ??= await waits.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct);
            current.SetResult();
            current = await waits.Reader.ReadAsync(Ct).AsTask().WaitAsync(Timeout, Ct);
        });
    }

    [Fact]
    public async Task A_new_version_backs_the_library_up_and_says_when_it_cannot()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();

        await using (var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, false), f.Platform() with { AppVersion = "0.2.0" },
                         new RecordingProgress(), Ct, f.Options()))
        {
            Assert.DoesNotContain(host.StartupNotices, n => n is VersionBackupFailedNotice);
        }

        Assert.Single(Directory.GetFiles(Path.Combine(f.Root, "backups"), "library-before-0.2.0-*.db"));

        var files = new EnsureDirectoryFaultStore(dir => dir.EndsWith("backups", StringComparison.Ordinal));
        var progress = new RecordingProgress();
        await using var again = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, false), f.Platform(files) with { AppVersion = "0.3.0" },
            progress, Ct, f.Options());

        var notice = Assert.Single(again.StartupNotices.OfType<VersionBackupFailedNotice>());
        Assert.Contains(OpenStage.Migrating, progress.Stages);
        Assert.Equal($"No backup could be made before this version opened the library: {notice.Detail}", HostNoticeText.Text(notice));
        Assert.Equal(BannerTone.Warning, HostNoticeText.Tone(notice));
        Assert.True(HostNoticeText.Dismissable(notice));
    }

    [Fact]
    public void The_app_gives_its_version_to_the_library() =>
        Assert.Equal(AppVersion.Text, PlatformFactory.CreateDefault().AppVersion);

    private static int BackupCount(HostFixture f) => Directory.GetFiles(Path.Combine(f.Root, "backups"), "library-*.db").Length;

    [Fact]
    public async Task A_library_left_open_gets_its_daily_backup()
    {
        using var f = new HostFixture();
        var (options, interval) = Stepped(f);
        await using var host = await f.OpenAsync(create: true, options);
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        Assert.Equal(1, BackupCount(f));

        await interval();
        Assert.Equal(1, BackupCount(f));   // not due yet
        f.Clock.Advance(TimeSpan.FromHours(25));
        await interval();
        Assert.Equal(2, BackupCount(f));
        await interval();
        Assert.Equal(2, BackupCount(f));
    }

    [Fact]
    public async Task A_backup_that_fails_in_an_open_library_is_tried_again_a_day_later_not_every_interval()
    {
        using var f = new HostFixture();
        var armed = false;
        var files = new EnsureDirectoryFaultStore(dir => Volatile.Read(ref armed) && dir.EndsWith("backups", StringComparison.Ordinal));
        var (options, interval) = Stepped(f);
        await using var host = await f.OpenAsync(create: true, options, files);
        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        Volatile.Write(ref armed, true);
        f.Clock.Advance(TimeSpan.FromHours(25));

        await interval();
        await interval();
        Assert.Single(notices.OfType<BackupFailedNotice>());

        f.Clock.Advance(TimeSpan.FromHours(25));
        await interval();
        Assert.Equal(2, notices.OfType<BackupFailedNotice>().Count());
    }

    [Fact]
    public async Task A_library_damaged_while_open_gets_no_daily_backup()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        f.Sql("CREATE TABLE junk(id INTEGER PRIMARY KEY, v TEXT)");
        var (options, interval) = Stepped(f);
        await using var host = await f.OpenAsync(options: options);
        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        var before = BackupCount(f);
        // A CHECK the rows break makes quick_check fail without harming a page.
        await host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "PRAGMA ignore_check_constraints=1; CREATE TABLE broken(v INTEGER CHECK (v > 0)); INSERT INTO broken VALUES (-1); PRAGMA ignore_check_constraints=0";
            return cmd.ExecuteNonQuery();
        }, Ct);
        f.Clock.Advance(TimeSpan.FromHours(25));

        await interval();
        await interval();

        Assert.Equal(before, BackupCount(f));
        Assert.Single(notices.OfType<IntegrityNotice>());
    }

    [Fact]
    public async Task Closing_during_the_daily_quick_check_starts_no_backup()
    {
        using var f = new HostFixture();
        var interval = new TaskCompletionSource();
        LibraryHost? host = null;
        Task? closing = null;
        var armed = false;
        var options = f.Options() with
        {
            MaintenanceDelay = (span, ct) =>
                span == MaintenanceRunner.StartDelay ? Task.CompletedTask
                : span == MaintenanceRunner.IdleDropInterval ? interval.Task.WaitAsync(ct)
                : Task.Delay(5, ct),
            QuickChecked = () =>
            {
                if (Volatile.Read(ref armed)) Volatile.Write(ref closing, host!.DisposeAsync().AsTask());
            },
        };
        host = await f.OpenAsync(create: true, options);
        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);
        var before = BackupCount(f);
        f.Clock.Advance(TimeSpan.FromHours(25));   // a backup is due
        Volatile.Write(ref armed, true);

        interval.SetResult();
        for (var i = 0; i < 3000 && Volatile.Read(ref closing) is null; i++) await Task.Delay(10, Ct);
        Assert.NotNull(closing);
        await closing.WaitAsync(Timeout, Ct);

        Assert.Equal(before, BackupCount(f));
    }

    [Fact]
    public async Task The_recount_of_Check_library_waits_for_searches_and_not_for_an_import()
    {
        using var f = new HostFixture();
        var source = PngFiles.ZeroPng(f.Tmp.Path, "pending.png", 64, 64, 8, 2);
        var analysing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var options = Quick(f) with
        {
            WrapAnalyzer = (_, inner) => new AfterAnalysisAnalyzer(inner, () =>
            {
                analysing.TrySetResult();
                release.Wait(Timeout);
            }),
        };
        await using var host = await f.OpenAsync(create: true, options);
        await host.Scheduler.EnqueueAsync(ImportPipeline.JobType, ImportPayload(source));
        await analysing.Task.WaitAsync(Timeout, Ct);
        try
        {
            Assert.True(host.Scheduler.IsActive(ImportPipeline.JobType));

            await host.Check.BetweenSlices(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);

            host.Maintenance.SearchStarted();
            var wait = host.Check.BetweenSlices(Ct);
            await Task.Delay(100, Ct);   // only gives a wrong implementation the time to show it
            Assert.False(wait.IsCompleted);
            host.Maintenance.SearchEnded();
            await wait.WaitAsync(Timeout, Ct);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task A_failing_backup_raises_a_notice_and_the_next_step_runs()
    {
        using var f = new HostFixture();
        var armed = false;
        var files = new EnsureDirectoryFaultStore(dir => Volatile.Read(ref armed) && dir.EndsWith("backups", StringComparison.Ordinal));
        await using var host = await f.OpenAsync(create: true, Quick(f), files);
        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;
        Volatile.Write(ref armed, true);
        f.Clock.Advance(TimeSpan.FromHours(25));   // a backup is due

        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        var notice = Assert.Single(notices.OfType<BackupFailedNotice>());
        Assert.False(string.IsNullOrWhiteSpace(notice.Detail));
        Assert.Empty(notices.OfType<IntegrityNotice>());   // quick_check, the step before the backup, ran and found nothing
        Assert.False(host.Maintenance.IsBusy);
    }

    [Fact]
    public async Task Quick_check_finds_nothing_wrong_in_a_healthy_library()
    {
        using var f = new HostFixture();
        await using var host = await f.OpenAsync(create: true, Quick(f));
        var notices = new ConcurrentQueue<HostNotice>();
        host.Notice += notices.Enqueue;

        host.Maintenance.Start();
        await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);

        Assert.Empty(notices.OfType<IntegrityNotice>());
    }

    /// <summary>Adds a table with an index to the closed library and zeroes a page of its rows: <c>quick_check</c> reports it, the library still opens.</summary>
    private static void DamageLibrary(HostFixture f)
    {
        f.Sql("CREATE TABLE junk(id INTEGER PRIMARY KEY, v TEXT); CREATE INDEX ix_junk ON junk(v);" +
              "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 5000) INSERT INTO junk(v) SELECT hex(randomblob(16)) FROM n");
        var path = Path.Combine(f.Root, "library.db");
        Assert.False(File.Exists(path + "-wal") && new FileInfo(path + "-wal").Length > 0, "the rows must be in the database file");
        using var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        fs.Position = fs.Length - 4096 * 3;
        fs.Write(new byte[4096]);
    }

    [Fact]
    public async Task A_damaged_database_takes_no_backup_and_rotates_nothing()
    {
        using var f = new HostFixture();
        await using (var host = await f.OpenAsync(create: true))
        {
            for (var i = 0; i < 7; i++)
            {
                await host.Session.Backups.CreateAsync("good");
                f.Clock.Advance(TimeSpan.FromMinutes(1));
            }
        }

        var before = Directory.GetFiles(Path.Combine(f.Root, "backups")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(7, before.Count);
        f.Sql("INSERT INTO tags(group_id, name, sort_key, display, created_at, file_count) VALUES (1, 'cat', 'cat', 'cat', 0, 5), (1, 'animal', 'animal', 'animal', 0, 0);" +
              "INSERT INTO tag_parents(child_id, parent_id, created_at) SELECT c.id, a.id, 0 FROM tags c, tags a WHERE c.name = 'cat' AND a.name = 'animal'");
        DamageLibrary(f);
        f.Clock.Advance(TimeSpan.FromHours(25));   // a daily backup is due, and Rotate would drop the oldest good one

        await using (var host = await f.OpenAsync(options: Quick(f)))
        {
            var notices = new ConcurrentQueue<HostNotice>();
            host.Notice += notices.Enqueue;
            host.Maintenance.Start();
            await host.Maintenance.WhenFinishedAsync.WaitAsync(Timeout, Ct);

            Assert.Single(notices.OfType<IntegrityNotice>());
            Assert.Empty(notices.OfType<BackupFailedNotice>());
            Assert.Equal(["animal -", "cat -"], Matches(host));   // no match counts written into a damaged database

            await host.Check.VerifyAllAsync(new Progress<double>(), Ct);   // "Check library" repairs no count in it either
            using var c = host.Session.Db.OpenReader();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT file_count FROM tags WHERE name = 'cat'";
            Assert.Equal(5L, cmd.ExecuteScalar());
        }

        Assert.Equal(before, Directory.GetFiles(Path.Combine(f.Root, "backups")).Select(Path.GetFileName).Order().ToList());   // no copy of the damage, no good one gone
    }

    [Fact]
    public void A_quick_check_that_cannot_open_its_reader_is_an_integrity_failure()
    {
        // A header that SQLite cannot read fails when the reader opens, before any pragma runs.
        Assert.Equal("file is not a database", LibraryHost.QuickCheck(() => throw new SqliteException("file is not a database", 26)));
        Assert.Equal("denied", LibraryHost.QuickCheck(() => throw new UnauthorizedAccessException("denied")));
        Assert.Equal("gone", LibraryHost.QuickCheck(() => throw new IOException("gone")));
        // A reader that opens but whose pragma fails is reported by the same check, as before.
        using var tmp = new Curio.Data.Tests.TempDir();
        var path = Path.Combine(tmp.Path, "not-a-database.db");
        File.WriteAllBytes(path, Enumerable.Repeat((byte)0x5A, 8192).ToArray());
        Assert.False(string.IsNullOrEmpty(LibraryHost.QuickCheck(() =>
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            c.Open();
            return c;
        })));
        // Anything else is a bug, not damage.
        Assert.Throws<InvalidOperationException>(() => LibraryHost.QuickCheck(() => throw new InvalidOperationException("bug")));
    }

    [Fact]
    public void A_damaged_database_fails_the_quick_check()
    {
        using var tmp = new Curio.Data.Tests.TempDir();
        var path = Path.Combine(tmp.Path, "damaged.db");
        var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using (var c = new SqliteConnection(cs))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "CREATE TABLE t(id INTEGER PRIMARY KEY, v TEXT); CREATE INDEX ix ON t(v);";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 5000) INSERT INTO t(v) SELECT hex(randomblob(16)) FROM n";
            cmd.ExecuteNonQuery();
        }

        using (var fs = new FileStream(path, FileMode.Open, FileAccess.ReadWrite))
        {
            fs.Position = 4096 * 5;
            fs.Write(new byte[4096]);   // a page of zeros
        }

        using var reader = new SqliteConnection(cs);
        reader.Open();
        Assert.False(string.IsNullOrEmpty(LibraryHost.QuickCheck(reader)));
    }

    private sealed class AfterAnalysisAnalyzer(Curio.Core.Import.IMediaAnalyzer inner, Action after) : Curio.Core.Import.IMediaAnalyzer
    {
        public string Capability => inner.Capability;

        public async Task<Curio.Core.Import.ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, Curio.Core.Import.AnalysisLimits limits, CancellationToken ct)
        {
            var a = await inner.AnalyzeImageAsync(path, sniffedExt, limits, ct);
            after();
            return a;
        }

        public async Task<Curio.Core.Import.ImageAnalysis> AnalyzeVideoAsync(string path, Curio.Core.Import.AnalysisLimits limits, CancellationToken ct)
        {
            var a = await inner.AnalyzeVideoAsync(path, limits, ct);
            after();
            return a;
        }

        public async Task<Curio.Core.Import.ImageAnalysis> AnalyzeVectorAsync(string path, Curio.Core.Import.AnalysisLimits limits, CancellationToken ct)
        {
            var a = await inner.AnalyzeVectorAsync(path, limits, ct);
            after();
            return a;
        }
    }
}
