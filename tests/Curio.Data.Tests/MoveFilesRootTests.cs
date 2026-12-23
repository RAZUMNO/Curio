using System.Security.Cryptography;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Export;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Thumbs;

namespace Curio.Data.Tests;

public class MoveFilesRootTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly char Sep = Path.DirectorySeparatorChar;

    private sealed class NoSync : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }

    private sealed class AlwaysNetwork : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => new(SyncHitKind.NetworkDrive, "Network");
    }

    /// <summary>Stops the real code dead at the <paramref name="hit"/>-th hit of <paramref name="point"/> (spec §9.2).</summary>
    private sealed class CrashAtHit(string point, int hit) : ICrashPoints
    {
        private int _hits;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Increment(ref _hits) == hit) throw new SimulatedCrashException(p);
        }
    }

    /// <summary>Records every report synchronously (<see cref="Progress{T}"/> posts them later).</summary>
    private sealed class Recorder : IProgress<double>
    {
        private readonly List<double> _values = [];

        public IReadOnlyList<double> Values { get { lock (_values) return [.. _values]; } }

        public void Report(double value)
        {
            lock (_values) _values.Add(value);
        }
    }

    /// <summary>a.txt stored, b.txt trashed, c.png stored, and d.jpg (a near match of c.png) held in Import review: four files.</summary>
    private static async Task<(long Trashed, long Plain)> SeedAsync(PipelineFixture f)
    {
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "trashed", Ct);
        using (var img = PipelineFixture.Photoish(512, 384, 1)) img.WriteToFile(f.Src("c.png"));
        using (var img = PipelineFixture.Photoish(512, 384, 1))
        using (var half = img.Resize(0.5)) half.WriteToFile(f.Src("d.jpg"), new NetVips.VOption { { "Q", 75 } });
        var plain = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trashed = (await f.Import(f.Src("b.txt"))).FileId!.Value;
        await f.Import(f.Src("c.png"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("d.jpg"))).Kind);   // lives in .staging
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);
        return (trashed, plain);
    }

    private static string NewRoot(PipelineFixture f) => Path.Combine(Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!, "moved-files");

    private static JobScheduler Jobs(PipelineFixture f) => new(new JobStore(f.Session.Db, f.Session.Clock), 1);

    private static MoveFilesRoot Move(PipelineFixture f, JobScheduler jobs, ISyncFolderDetector? detector = null, IFreeSpace? space = null) =>
        new(f.Session, jobs, detector ?? new NoSync(), space ?? new FakeFreeSpace());

    /// <summary>Every file under <paramref name="root"/>: relative path → SHA-256 (hex).</summary>
    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) != ".curio-library")   // the folder's mark, not a file of the library
                map[Path.GetRelativePath(root, path)] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }

        return map;
    }

    /// <summary>The files under <paramref name="root"/>, the folder's mark (not a file of the library) left out.</summary>
    private static IEnumerable<string> LibraryFiles(string root) =>
        Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Where(p => Path.GetFileName(p) != ".curio-library");

    private static long MoveKeys(PipelineFixture f) => f.Count("SELECT count(*) FROM settings WHERE key IN ('files_root_move_pending', 'files_root_move_cleanup')");

    private static Task ResumeAtStartUpAsync(PipelineFixture f) => f.ReopenAndRepairAsync(async fx =>
    {
        await using var jobs = Jobs(fx);
        Assert.Equal(new MoveResult(MoveOutcome.Moved, 0, null), await Move(fx, jobs).ResumePendingAsync(new Progress<double>(), Ct));
    });

    private static IReadOnlyList<Finding> Findings(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        return FindingsRepository.List(c);
    }

    /// <summary>
    /// What a restore sets aside in <c>.restored</c> (final review L-2): a file named after other bytes than it holds, and a
    /// numbered second one of the same name, each with its finding. Returns their relative paths.
    /// </summary>
    private static async Task<string[]> SetAsideAsync(PipelineFixture f)
    {
        var folder = Path.Combine(f.Session.Layout.FilesRoot, ".restored");
        Directory.CreateDirectory(folder);
        var name = Convert.ToHexStringLower(SHA256.HashData("what the name says"u8.ToArray())) + ".txt";
        string[] relative = [Path.Combine(".restored", name), Path.Combine(".restored", "1-" + name)];
        foreach (var r in relative)
        {
            var path = Path.Combine(f.Session.Layout.FilesRoot, r);
            await File.WriteAllTextAsync(path, "what it holds " + r, Ct);
            await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                FindingsRepository.SetPath(c, tx, LibraryCheck.CheckFailed, path, LibraryCheck.SetAsideAfterRestore, 1);
                return 0;
            }, Ct);
        }

        return relative;
    }

    private static void AssertFindingsPointAtFiles(PipelineFixture f, string root, string[] relative)
    {
        var paths = Findings(f).Where(x => x.Detail == LibraryCheck.SetAsideAfterRestore).Select(x => x.Path).Order(StringComparer.Ordinal);
        Assert.Equal(relative.Select(r => Path.Combine(root, r)).Order(StringComparer.Ordinal), paths);
        Assert.All(relative, r => Assert.True(File.Exists(Path.Combine(root, r))));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_takes_the_set_aside_files_along(bool customOldRoot)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        if (customOldRoot) await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);
        var relative = await SetAsideAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        var target = NewRoot(f) + "-again";

        var result = await Move(f, jobs).RunAsync(target, new Progress<double>(), Ct);

        Assert.Equal(MoveOutcome.Moved, result.Outcome);
        Assert.Equal(before, Snapshot(target));
        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(0, MoveKeys(f));
        AssertFindingsPointAtFiles(f, target, relative);
    }

    [Fact]
    public async Task An_abandoned_and_a_resumed_move_handle_the_set_aside_files()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var relative = await SetAsideAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        var interrupted = Move(f, jobs);
        interrupted.ThrowAfterFilesForTests = before.Count;
        await Assert.ThrowsAsync<IOException>(() => interrupted.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        Assert.Equal(before, Snapshot(NewRoot(f)));

        Assert.Equal(0, (await Move(f, jobs).AbandonPendingAsync(Ct)).KeptCount);

        Assert.Empty(Snapshot(NewRoot(f)));
        Assert.Equal(before, Snapshot(oldRoot));
        AssertFindingsPointAtFiles(f, oldRoot, relative);

        interrupted.ThrowAfterFilesForTests = 2;
        await Assert.ThrowsAsync<IOException>(() => interrupted.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        Assert.Equal(MoveOutcome.Moved, (await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        AssertFindingsPointAtFiles(f, NewRoot(f), relative);
    }

    /// <summary>A set-aside file may be the only copy of its bytes: it goes only against its own verified copy.</summary>
    [Fact]
    public async Task A_resumed_cleanup_keeps_a_set_aside_file_whose_copy_is_gone_or_differs()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var relative = await SetAsideAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);
        await CrashAfterSwitchAsync(f, jobs);
        File.Delete(Path.Combine(NewRoot(f), relative[0]));
        await File.WriteAllTextAsync(Path.Combine(NewRoot(f), relative[1]), "something else", Ct);

        var result = await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct);

        Assert.Equal((MoveOutcome.MovedCleanupPending, 2), (result.Outcome, result.KeptCount));
        Assert.All(relative, r => Assert.True(File.Exists(Path.Combine(oldRoot, r))));
    }

    [Fact]
    public async Task Moves_stored_staged_and_trashed_files_and_switches_the_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        Assert.Equal(4, before.Count);
        await using var jobs = Jobs(f);

        // Given with a trailing separator: stored normalised, like every location (findings match paths by prefix).
        await Move(f, jobs).RunAsync(NewRoot(f) + Sep, new Progress<double>(), Ct);

        Assert.Equal(NewRoot(f), f.Session.Layout.FilesRoot);
        Assert.Equal(NewRoot(f), f.Session.Settings.FilesRoot);
        Assert.Equal(before, Snapshot(NewRoot(f)));   // every file, at the same place under the new root, with the same bytes
        f.AssertConsistent();
        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(0, MoveKeys(f));
        await f.ReopenAndRepairAsync();
        Assert.Equal(NewRoot(f), f.Session.Settings.FilesRoot);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Imports_wait_and_trash_is_refused_while_moving()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register(ImportPipeline.JobType, f.Pipeline.AsJobHandler());
        await File.WriteAllTextAsync(f.Src("late.txt"), "late", Ct);
        var trash = new TrashService(f.Session, f.NearMatch);
        long jobId = 0;
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = async () =>
            {
                var payload = JsonSerializer.Serialize(new ImportJobPayload(f.Src("late.txt"), "late.txt", false), JobJson.Default.ImportJobPayload);
                jobId = await jobs.EnqueueAsync(ImportPipeline.JobType, payload);
                await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);   // held: not runnable
                Assert.Equal(JobState.Queued, (await store.LoadUnfinishedAsync()).Single(j => j.Id == jobId).State);
                await Assert.ThrowsAsync<LibraryBusyException>(() => trash.TrashAsync(plain));
            },
        };

        await move.RunAsync(NewRoot(f), new Progress<double>(), Ct);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.DoesNotContain(await store.LoadUnfinishedAsync(), j => j.Id == jobId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='late.txt'"));   // imported under the new root
        await trash.TrashAsync(plain);
        f.AssertConsistent();
        Assert.Equal(NewRoot(f), f.Session.Layout.FilesRoot);
    }

    [Fact]
    public async Task Preview_loops_wait_while_moving()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 2);
        var ran = false;
        jobs.Register(PreviewLoopJob.JobType, (_, _, _) => { ran = true; return Task.FromResult<string?>(null); });
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = async () =>
            {
                await jobs.EnqueueAsync(PreviewLoopJob.JobType, PreviewLoopJob.Payload(1));
                await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10), Ct);
                Assert.False(ran);
            },
        };

        await move.RunAsync(NewRoot(f), new Progress<double>(), Ct);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.True(ran);
    }

    // Imports stand still for no longer than the move itself takes: it waits for the export before it holds them.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Imports_go_on_while_a_move_waits_for_a_running_export(bool abandon)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var export = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var imported = 0;
        var exports = 0;
        jobs.Register(ExportJob.JobType, async (_, _, _) =>
        {
            Interlocked.Increment(ref exports);
            started.TrySetResult();
            await export.Task;
            return null;
        }, maxRunning: 1);
        jobs.Register(ImportPipeline.JobType, (_, _, _) => { Interlocked.Increment(ref imported); return Task.FromResult<string?>(null); });
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace());
        var waits = new List<bool>();
        move.WaitingForExport += waiting => { lock (waits) waits.Add(waiting); };
        await jobs.EnqueueAsync(ExportJob.JobType, "{}");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var oldRoot = f.Session.Layout.FilesRoot;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        Task moving = abandon ? move.AbandonPendingAsync(cancel.Token) : move.RunAsync(NewRoot(f), new Progress<double>(), cancel.Token);
        await jobs.EnqueueAsync(ImportPipeline.JobType, "{}");
        for (var i = 0; i < 500 && Volatile.Read(ref imported) == 0; i++) await Task.Delay(10, Ct);

        Assert.Equal(1, Volatile.Read(ref imported));
        Assert.False(moving.IsCompleted);
        if (!abandon) lock (waits) Assert.Equal([true], waits);

        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => moving);

        if (!abandon) lock (waits) Assert.Equal([true, false], waits);
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Null(move.PendingTarget);
        // Nothing stays held: both kinds run again.
        export.SetResult();
        await jobs.EnqueueAsync(ExportJob.JobType, "{}");
        await jobs.EnqueueAsync(ImportPipeline.JobType, "{}");
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal((2, 2), (exports, imported));
    }

    [Fact]
    public async Task A_move_without_a_running_export_says_nothing_of_one()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace());
        var waits = 0;
        move.WaitingForExport += _ => waits++;

        await move.RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.Equal(0, waits);
    }

    [Fact]
    public async Task A_move_waits_for_the_loop_that_is_running()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 2);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var loop = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = false;
        jobs.Register(PreviewLoopJob.JobType, async (_, _, _) => { started.SetResult(); await loop.Task; return null; });
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = () => { held = true; return Task.CompletedTask; },
        };
        await jobs.EnqueueAsync(PreviewLoopJob.JobType, PreviewLoopJob.Payload(1));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        var oldRoot = f.Session.Layout.FilesRoot;

        var moving = move.RunAsync(NewRoot(f), new Progress<double>(), Ct);
        await Task.Delay(200, Ct);
        Assert.False(moving.IsCompleted);
        Assert.False(held);
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);

        loop.SetResult();
        await moving.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.NotEqual(oldRoot, f.Session.Layout.FilesRoot);
    }

    [Fact]
    public async Task Review_actions_are_refused_while_moving_and_work_afterwards_under_the_new_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        var actions = new ImportReviewActions(f.Session, f.NearMatch);
        await using var jobs = Jobs(f);
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = async () =>
            {
                await Assert.ThrowsAsync<LibraryBusyException>(() => actions.ImportAnywayAsync(item.Id));
                await Assert.ThrowsAsync<LibraryBusyException>(() => actions.SkipAsync(item.Id));
                await Assert.ThrowsAsync<LibraryBusyException>(() => actions.DiscardAsync(item.Id));
                await Assert.ThrowsAsync<LibraryBusyException>(() => actions.RestoreFromTrashAsync(item.Id));
            },
        };

        await move.RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.False(Directory.Exists(oldRoot));   // nothing was left behind under the old root
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.True(File.Exists(Path.Combine(NewRoot(f), ".staging", item.StagedName)));
        Assert.Equal(ImportOutcomeKind.Imported, (await actions.ImportAnywayAsync(item.Id)).Kind);
        Assert.Equal(Path.Combine(NewRoot(f), item.File.Sha256.ToHex()[..2], $"{item.File.Sha256.ToHex()}.{item.File.Ext}"),
            f.Session.Layout.StoredPath(item.File.Sha256, item.File.Ext));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Interrupted_move_resumes_without_duplicates()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 1;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);   // nothing switched: the library goes on as it was
        f.AssertConsistent();

        move.ThrowAfterFilesForTests = -1;
        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);

        f.AssertConsistent();
        Assert.Equal(before, Snapshot(NewRoot(f)));   // every file present exactly once
        Assert.Equal(4, LibraryFiles(NewRoot(f)).Count());
        Assert.Equal(MoveOutcome.NothingPending, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
    }

    [Fact]
    public async Task Refuses_nested_network_and_non_empty_targets()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        var nested = Path.Combine(f.Session.Layout.FilesRoot, "sub");
        Assert.StartsWith("move_files_root.nested", (await Assert.ThrowsAsync<ArgumentException>(() => move.RunAsync(nested, new Progress<double>(), Ct))).Message);

        var busy = NewRoot(f);
        Directory.CreateDirectory(busy);
        await File.WriteAllTextAsync(Path.Combine(busy, "someone-elses.txt"), "x", Ct);
        Assert.StartsWith("move_files_root.not_empty", (await Assert.ThrowsAsync<ArgumentException>(() => move.RunAsync(busy, new Progress<double>(), Ct))).Message);

        var net = Move(f, jobs, new AlwaysNetwork());
        Assert.StartsWith("move_files_root.network", (await Assert.ThrowsAsync<ArgumentException>(() => net.RunAsync(busy + "2", new Progress<double>(), Ct))).Message);
        Assert.Equal(0, MoveKeys(f));
        Assert.False(Directory.Exists(busy + "2"));
    }

    /// <summary>Targets the library manages otherwise, or that would put the backup folder inside the files root, are refused before anything is touched.</summary>
    [Theory]
    [InlineData("files", "move_files_root.nested")]
    [InlineData("files/sub", "move_files_root.nested")]
    [InlineData("FILES/sub", "move_files_root.nested")]   // Windows path rules on every OS: case does not matter
    [InlineData("files/.trash/sub", "move_files_root.nested")]
    [InlineData("", "move_files_root.reserved")]          // the library root itself
    [InlineData("..", "move_files_root.reserved")]        // a folder holding the library
    [InlineData("backups", "move_files_root.reserved")]   // the backup folder
    [InlineData(".backup-tmp/files", "move_files_root.reserved")]
    public async Task Refuses_targets_inside_or_around_the_library_s_own_folders(string relative, string key)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await f.Import(f.Src("a.txt"));
        var target = Path.GetFullPath(Path.Combine([f.Session.Layout.LibraryRoot, .. relative.Split('/', StringSplitOptions.RemoveEmptyEntries)]));
        var existed = Directory.Exists(target);
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(target, new Progress<double>(), Ct));

        Assert.StartsWith(key, e.Message);
        Assert.Equal(existed, Directory.Exists(target));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Refuses_a_target_holding_the_backup_folder_and_a_relative_path()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var outside = Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!;
        await f.Session.SaveSettingsAsync(f.Session.Settings with { BackupFolder = Path.Combine(outside, "media", "bk") });
        await using var jobs = Jobs(f);

        // The backup folder would end up inside the files root, which the settings refuse.
        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(Path.Combine(outside, "media"), new Progress<double>(), Ct));
        Assert.StartsWith("move_files_root.reserved", e.Message);
        e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(Path.Combine("relative", "files"), new Progress<double>(), Ct));
        Assert.StartsWith("move_files_root.invalid", e.Message);
        Assert.Equal(0, MoveKeys(f));
    }

    /// <summary>Round 2 C: a custom backup folder does not free the default one (<c>backups</c>) as a target: resetting the setting would put the backups inside the files root.</summary>
    [Fact]
    public async Task Refuses_a_target_that_is_the_default_backup_folder_even_when_a_custom_one_is_set()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var outside = Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!;
        await f.Session.SaveSettingsAsync(f.Session.Settings with { BackupFolder = Path.Combine(outside, "custom-bk") });
        await using var jobs = Jobs(f);
        var target = Path.Combine(f.Session.Layout.LibraryRoot, "backups");

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(target, new Progress<double>(), Ct));

        Assert.StartsWith("move_files_root.reserved", e.Message);
        Assert.False(Directory.Exists(target));
        Assert.Equal(0, MoveKeys(f));
    }

    [Fact]
    public async Task Refuses_a_target_without_room_for_the_files_and_the_reserve()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var bytes = LibraryFiles(f.Session.Layout.FilesRoot).Sum(p => new FileInfo(p).Length);
        var space = new FakeFreeSpace { Bytes = bytes + DiskFull.ReserveBytes - 1 };
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs, space: space).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.StartsWith("move_files_root.no_space", e.Message);
        Assert.False(Directory.Exists(NewRoot(f)));
        Assert.Equal(0, MoveKeys(f));

        space.Bytes++;   // exactly enough
        await Move(f, jobs, space: space).RunAsync(NewRoot(f), new Progress<double>(), Ct);
        Assert.Equal(NewRoot(f), f.Session.Layout.FilesRoot);
        f.AssertConsistent();
    }

    /// <summary>
    /// Spec §9.2 for the move: stopped dead before anything is copied, between a copy and its rename, after some or all
    /// copies, after the switch, and during the cleanup. The next start-up resumes the move before start-up repair, and the
    /// library ends whole at the new root with nothing left under the old one.
    /// </summary>
    [Theory]
    [InlineData(CrashPoint.MoveAfterPending, 1)]
    [InlineData(CrashPoint.MoveAfterTemp, 2)]
    [InlineData(CrashPoint.MoveAfterFile, 1)]
    [InlineData(CrashPoint.MoveAfterFile, 4)]     // every file copied, not yet switched
    [InlineData(CrashPoint.MoveAfterSwitch, 1)]
    [InlineData(CrashPoint.MoveAfterDelete, 2)]
    public async Task A_crash_at_any_stage_is_finished_by_the_next_start_up(string point, int hit)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        f.Session.Crash = new CrashAtHit(point, hit);
        await using (var jobs = Jobs(f))
        {
            var crash = await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
            Assert.Equal(point, crash.Point);
        }

        await ResumeAtStartUpAsync(f);

        Assert.Equal(NewRoot(f), f.Session.Settings.FilesRoot);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
        await using var again = Jobs(f);
        Assert.Equal(MoveOutcome.NothingPending, (await Move(f, again).ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
    }

    /// <summary>Before the switch the old root is whole, after it the new one: start-up repair may run before the move resumes.</summary>
    [Theory]
    [InlineData(CrashPoint.MoveAfterFile, 2, false)]
    [InlineData(CrashPoint.MoveAfterSwitch, 1, true)]
    [InlineData(CrashPoint.MoveAfterDelete, 2, true)]
    public async Task After_a_crash_the_library_is_whole_at_one_root_before_the_move_resumes(string point, int hit, bool switched)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        f.Session.Crash = new CrashAtHit(point, hit);
        await using (var jobs = Jobs(f))
            await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        await f.ReopenAndRepairAsync();   // no resume yet

        Assert.Equal(switched ? NewRoot(f) : oldRoot, f.Session.Layout.FilesRoot);
        f.AssertConsistent();
        if (point != CrashPoint.MoveAfterDelete) Assert.Equal(before, Snapshot(oldRoot));   // nothing under the old root was deleted yet
        await ResumeAtStartUpAsync(f);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    /// <summary>Runs <paramref name="action"/> at the first hit of <paramref name="point"/>, then lets the code go on.</summary>
    private sealed class RunAt(string point, Action action) : ICrashPoints
    {
        private int _done;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }

    [Fact]
    public async Task A_file_that_arrives_in_the_old_root_during_the_copy_moves_too()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await File.WriteAllTextAsync(f.Src("late.txt"), "late arrival", Ct);
        // An import that bypasses the job queue (nothing in the app does) stores a file while the copy runs.
        f.Session.Crash = new RunAt(CrashPoint.MoveAfterFile, () => Assert.Equal(ImportOutcomeKind.Imported, f.Import(f.Src("late.txt")).GetAwaiter().GetResult().Kind));
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.Equal(5, Snapshot(NewRoot(f)).Count);
        f.AssertConsistent();
    }

    [Fact]
    public async Task The_cleanup_keeps_an_old_file_whose_new_copy_does_not_verify()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, plain)!;
        var oldCopy = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await using (var jobs = Jobs(f))
            await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        MoveResult? resumed = null;
        await f.ReopenAndRepairAsync(async fx =>
        {
            // The copy under the new root went bad after the switch (same size, other bytes): the old file must not go.
            await File.WriteAllTextAsync(fx.Session.Layout.StoredPath(row.Sha256, row.Ext), "PLAIN", Ct);
            await using var jobs = Jobs(fx);
            resumed = await Move(fx, jobs).ResumePendingAsync(new Progress<double>(), Ct);
        });

        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 1, oldRoot), resumed);
        Assert.Equal("plain", await File.ReadAllTextAsync(oldCopy, Ct));
        Assert.Equal([oldCopy], LibraryFiles(oldRoot));   // the verified ones went
        // Told, not only traced: a finding without file or path names the old root, and the start-up check keeps it.
        Assert.Equal(
            [("move_leftovers", null, null, oldRoot), ("hash_mismatch", (long?)plain, (string?)f.Session.Layout.StoredPath(row.Sha256, row.Ext), (string?)null)],
            Findings(f).Select(x => (x.Kind, x.FileId, x.Path, x.Kind == "move_leftovers" ? x.Detail : null)));
        Assert.Equal(1, f.Count("SELECT count(*) FROM settings WHERE key='files_root_move_cleanup'"));   // tried again next time
        await using var again = Jobs(f);
        Assert.Equal(oldRoot, Move(f, again).PendingCleanupRoot);

        // Once the copy is good again, the next resume deletes the old file and the finding goes with the key.
        await File.WriteAllTextAsync(f.Session.Layout.StoredPath(row.Sha256, row.Ext), "plain", Ct);
        Assert.Equal(new MoveResult(MoveOutcome.Moved, 0, null), await Move(f, again).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.False(Directory.Exists(oldRoot));
        Assert.Null(Move(f, again).PendingCleanupRoot);
        Assert.DoesNotContain(Findings(f), x => x.Kind == "move_leftovers");
    }

    /// <summary>Minor 8: a cancellation during the copy leaves the move pending and the library whole at the old root; a resume finishes it.</summary>
    [Fact]
    public async Task Cancelling_during_the_copy_leaves_the_move_pending_and_the_library_whole_at_the_old_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Session.Crash = new RunAt(CrashPoint.MoveAfterFile, cts.Cancel);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), cts.Token));

        f.Session.Crash = NoCrashPoints.Instance;
        Assert.Equal((NewRoot(f), (string?)null), (move.PendingTarget, move.PendingCleanupRoot));
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Equal(before, Snapshot(oldRoot));
        f.AssertConsistent();
        Assert.Equal(MoveResult.Moved, await move.ResumePendingAsync(new Progress<double>(), Ct));   // the hold and the gate were let go
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    /// <summary>Important 2: once the switch committed, a cancellation stops only the cleanup; the move is reported done, its cleanup pending.</summary>
    [Fact]
    public async Task Cancelling_during_the_cleanup_returns_a_finished_move_whose_cleanup_is_pending()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Session.Crash = new RunAt(CrashPoint.MoveAfterDelete, cts.Cancel);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        var progress = new Recorder();

        var result = await move.RunAsync(NewRoot(f), progress, cts.Token);

        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 3, oldRoot), result);   // one of four deleted, then stopped
        Assert.Equal(1.0, progress.Values[^1]);
        Assert.Equal(NewRoot(f), f.Session.Settings.FilesRoot);
        Assert.Equal(oldRoot, move.PendingCleanupRoot);
        Assert.Equal(3, Snapshot(oldRoot).Count);
        Assert.Equal(("move_leftovers", oldRoot), Findings(f).Select(x => (x.Kind, x.Detail)).Single());

        Assert.Equal(new MoveResult(MoveOutcome.Moved, 0, null), await move.ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
        Assert.Equal(new MoveResult(MoveOutcome.NothingPending, 0, null), await move.ResumePendingAsync(new Progress<double>(), Ct));
    }

    [Fact]
    public async Task The_move_leftovers_finding_has_no_path_and_outlives_the_start_up_check()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.Add(c, tx, "move_leftovers", null, null, "/somewhere/old-root", 1);
            return 0;
        }, Ct);

        await new LibraryCheck(f.Session, f.Pipeline).RunStartupSlicesAsync(Ct);

        Assert.Equal(("move_leftovers", (string?)null, "/somewhere/old-root"), Findings(f).Select(x => (x.Kind, x.Path, x.Detail)).Single());
    }

    [Fact]
    public async Task A_move_to_another_volume_copies_and_never_renames_across_roots()
    {
        string? oldRoot = null;
        var acrossRoots = 0;
        var store = new MoveFaultStore((from, to) =>
        {
            if (Volatile.Read(ref oldRoot) is not { } root || from.StartsWith(root + Sep, StringComparison.Ordinal) == to.StartsWith(root + Sep, StringComparison.Ordinal)) return null;
            Interlocked.Increment(ref acrossRoots);
            return new IOException("Invalid cross-device link", unchecked((int)0x80070011));   // as NativeMove reports EXDEV
        });
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await SeedAsync(f);
        Volatile.Write(ref oldRoot, f.Session.Layout.FilesRoot);
        var before = Snapshot(oldRoot!);
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.Equal(0, acrossRoots);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_copy_that_does_not_read_back_the_same_stops_the_move_before_the_switch()
    {
        string? newRoot = null;
        var corrupt = true;
        var store = new ReadCorruptingStore(p => Volatile.Read(ref corrupt) && Volatile.Read(ref newRoot) is { } r && p.StartsWith(r + Sep, StringComparison.Ordinal));
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await SeedAsync(f);
        Volatile.Write(ref newRoot, NewRoot(f));
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);

        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Empty(Snapshot(NewRoot(f)));   // a copy that did not verify never gets a final name
        f.AssertConsistent();

        Volatile.Write(ref corrupt, false);
        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Path_findings_move_with_the_files_and_findings_about_other_roots_go()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var stray = $"{new string('a', 64)}.txt";
        var elsewhere = Path.Combine(Path.GetDirectoryName(oldRoot)!, "earlier-root", "00");
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            FindingsRepository.Add(c, tx, "unknown_in_trash", null, Path.Combine(oldRoot, ".trash", stray), null, 1);
            FindingsRepository.Add(c, tx, "check_failed", null, elsewhere, "could not list", 1);
            FindingsRepository.Add(c, tx, "missing", plain, Path.Combine(oldRoot, "00", stray), null, 1);
            FindingsRepository.Add(c, tx, "check_failed", null, null, "quick_check", 1);
            return 0;
        }, Ct);
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);

        var findings = new LibraryCheck(f.Session, f.Pipeline).ListFindings().Select(x => (x.Kind, x.FileId, x.Path)).ToList();
        Assert.Equal(
        [
            ("unknown_in_trash", null, Path.Combine(NewRoot(f), ".trash", stray)),
            ("missing", plain, Path.Combine(NewRoot(f), "00", stray)),
            ("check_failed", null, null),
        ], findings);
    }

    [Fact]
    public async Task Only_the_library_folders_move_and_other_content_stays_in_the_old_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await f.Import(f.Src("a.txt"));
        var oldRoot = f.Session.Layout.FilesRoot;
        await File.WriteAllTextAsync(Path.Combine(oldRoot, "notes.txt"), "mine", Ct);
        Directory.CreateDirectory(Path.Combine(oldRoot, "00", "sub"));
        await File.WriteAllTextAsync(Path.Combine(oldRoot, "00", "sub", "keep.txt"), "mine too", Ct);
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.Equal([Path.Combine("00", "sub", "keep.txt"), "notes.txt"], Snapshot(oldRoot).Keys);
        Assert.Single(Snapshot(NewRoot(f)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Progress_follows_the_bytes_rises_and_ends_at_one()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var big = new byte[8 << 20];
        new Random(5).NextBytes(big);
        await File.WriteAllBytesAsync(f.Src("big.dat"), big, Ct);
        await File.WriteAllTextAsync(f.Src("small.txt"), "small", Ct);
        await f.Import(f.Src("big.dat"));
        await f.Import(f.Src("small.txt"));
        var progress = new Recorder();
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), progress, Ct);

        var values = progress.Values;
        Assert.Equal(1.0, values[^1]);
        Assert.All(values.Zip(values.Skip(1)), p => Assert.True(p.First <= p.Second, $"{p.First} then {p.Second}"));
        // Two files by count would report 0.5 at most once in between; by bytes the big file alone moves it several times.
        Assert.True(values.Count(v => v is > 0.05 and < 0.95) >= 3, string.Join(", ", values));
    }

    /// <summary>
    /// Review round 1, Critical 1, end to end: the cleanup is cancelled after the switch, settings are saved from a snapshot
    /// taken before the move (its files root is the old one), a file is imported, and the next start-up resumes the cleanup.
    /// The save must not point the library back at the old root, and the cleanup must never delete the library's own files.
    /// </summary>
    [Fact]
    public async Task A_stale_settings_save_after_a_cancelled_cleanup_never_costs_a_library_file()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var stale = f.Session.Settings;   // taken before the move: its files root is the default one, the old root
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Session.Crash = new RunAt(CrashPoint.MoveAfterDelete, cts.Cancel);
        await using (var jobs = Jobs(f))
            Assert.Equal(MoveOutcome.MovedCleanupPending, (await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), cts.Token)).Outcome);

        f.Session.Crash = NoCrashPoints.Instance;
        Assert.Equal(NewRoot(f), f.Session.Layout.FilesRoot);
        await f.Session.SaveSettingsAsync(stale with { TrashDays = 7 });
        await File.WriteAllTextAsync(f.Src("new.txt"), "imported after the save", Ct);
        var added = (await f.Import(f.Src("new.txt"))).FileId!.Value;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, added)!;

        await ResumeAtStartUpAsync(f);

        Assert.True(File.Exists(f.Session.Layout.StoredPath(row.Sha256, row.Ext)), "the file imported after the save is gone");
        Assert.Equal(NewRoot(f), f.Session.Layout.FilesRoot);
        Assert.Equal(7, f.Session.Settings.TrashDays);
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    /// <summary>
    /// Important 3: between an interrupted copy and its resume the library goes on at the old root. A copy whose file has
    /// left that place meanwhile (trashed, or trashed and purged) must not come back after the switch.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_resumed_copy_drops_copies_of_files_that_left_their_place_meanwhile(bool purge)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 4;   // every file copied, not switched
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(plain);
        if (purge)
        {
            f.Clock.NowMs += 31L * 24 * 60 * 60 * 1000;
            Assert.Equal(2, await trash.PurgeAsync(Ct));
        }

        var before = Snapshot(oldRoot);
        move.ThrowAfterFilesForTests = -1;

        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);

        Assert.Equal(before, Snapshot(NewRoot(f)));
        f.AssertConsistent();
    }

    /// <summary>Important 3: a copy stays when a row expects its bytes there and the old root lost them meanwhile: it makes the library whole.</summary>
    [Fact]
    public async Task A_resumed_copy_keeps_copies_the_old_root_lost_meanwhile()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 4;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        foreach (var lost in before.Keys.Where(k => !k.StartsWith(".trash", StringComparison.Ordinal))) File.Delete(Path.Combine(oldRoot, lost));
        move.ThrowAfterFilesForTests = -1;

        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);

        Assert.Equal(before, Snapshot(NewRoot(f)));
        f.AssertConsistent();
    }

    /// <summary>
    /// Round 2 B: a row's file left in <c>.staging</c> for start-up repair is copied like the shard case's files; when the old
    /// root loses its own copy between runs, the target's copy stays (the shard case already keeps such a copy).
    /// </summary>
    [Fact]
    public async Task A_resumed_copy_keeps_the_staged_copy_of_a_rows_file_the_old_root_lost_meanwhile()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, plain)!;
        var stored = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        var staged = Path.Combine(f.Session.Layout.StagingDir, Path.GetFileName(stored));
        File.Move(stored, staged);   // as after a crash between the row's commit and the rename
        var count = LibraryFiles(oldRoot).Count();
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = count;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        var copy = Path.Combine(NewRoot(f), ".staging", Path.GetFileName(staged));
        Assert.True(File.Exists(copy));
        File.Delete(staged);
        move.ThrowAfterFilesForTests = -1;

        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);

        Assert.True(File.Exists(copy));
    }

    /// <summary>Stops the move right after its switch (the old root's copies are all still there); the session goes on at the new root.</summary>
    private static async Task CrashAfterSwitchAsync(PipelineFixture f, JobScheduler jobs)
    {
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;
    }

    /// <summary>
    /// Important 4(1): between the switch and a resumed cleanup the library goes on at the new root. An old file whose copy
    /// left its place meanwhile is deleted when its bytes are verified where the DB now says they are, or were purged.
    /// </summary>
    [Theory]
    [InlineData("trash")]
    [InlineData("restore")]
    [InlineData("purge")]
    public async Task A_resumed_cleanup_deletes_old_files_whose_bytes_moved_on_under_the_new_root(string change)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (trashed, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using (var jobs = Jobs(f)) await CrashAfterSwitchAsync(f, jobs);
        var trash = new TrashService(f.Session, f.NearMatch);
        switch (change)
        {
            case "trash":
                await trash.TrashAsync(plain);
                break;
            case "restore":
                await trash.RestoreAsync(trashed);
                break;
            default:
                await trash.TrashAsync(plain);
                f.Clock.NowMs += 31L * 24 * 60 * 60 * 1000;
                Assert.Equal(2, await trash.PurgeAsync(Ct));
                break;
        }

        await ResumeAtStartUpAsync(f);

        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    /// <summary>Important 4(1): start-up repair at the new root consumed a staged copy whose bytes are in the store: its old twin goes too.</summary>
    [Fact]
    public async Task A_resumed_cleanup_deletes_an_old_staged_copy_whose_bytes_are_stored_under_the_new_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, plain)!;
        File.Copy(f.Session.Layout.StoredPath(row.Sha256, row.Ext), f.Session.Layout.StagedPath(row.Sha256, row.Ext));   // a commit's leftover
        await using (var jobs = Jobs(f)) await CrashAfterSwitchAsync(f, jobs);
        await f.ReopenAndRepairAsync();   // repair at the new root drops its copy of that leftover: the stored file is in place
        Assert.False(File.Exists(f.Session.Layout.StagedPath(row.Sha256, row.Ext)));

        await using var again = Jobs(f);
        Assert.Equal(MoveResult.Moved, await Move(f, again).ResumePendingAsync(new Progress<double>(), Ct));

        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    /// <summary>Important 4(1): bytes nothing accounts for under the new root are never deleted in the old one; they are reported.</summary>
    [Fact]
    public async Task A_resumed_cleanup_keeps_old_files_whose_bytes_nothing_accounts_for()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var strayBytes = "a staged copy no row or item names"u8.ToArray();
        var stray = f.Session.Layout.StagedPath(Hash256.FromBytes(SHA256.HashData(strayBytes)), "txt");
        await File.WriteAllBytesAsync(stray, strayBytes, Ct);
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        var held = Path.Combine(oldRoot, ".staging", item.StagedName);
        await using (var jobs = Jobs(f)) await CrashAfterSwitchAsync(f, jobs);
        await f.ReopenAndRepairAsync();
        // The new root keeps its copy of the stray (nothing is deleted from a custom folder holding a name the library has no
        // record of): deleted here, so that no copy of those bytes is left under the new root.
        File.Delete(Path.Combine(f.Session.Layout.StagingDir, Path.GetFileName(stray)));
        File.Delete(Path.Combine(f.Session.Layout.StagingDir, item.StagedName));   // and the held copy is lost there

        await using var again = Jobs(f);
        var result = await Move(f, again).ResumePendingAsync(new Progress<double>(), Ct);

        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 2, oldRoot), result);
        Assert.Equal(
            new[] { held, Path.Combine(oldRoot, ".staging", Path.GetFileName(stray)) }.Order(StringComparer.Ordinal),
            LibraryFiles(oldRoot).Order(StringComparer.Ordinal));
    }

    /// <summary>A purge accounts only for the library's own copies (named after their bytes): an unfinished copy (<c>.part</c>) of purged bytes stays.</summary>
    [Fact]
    public async Task A_resumed_cleanup_keeps_an_old_partial_copy_even_of_purged_bytes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, plain)!;
        var part = Path.Combine(f.Session.Layout.StagingDir, $"{Guid.NewGuid():N}.part");
        File.Copy(f.Session.Layout.StoredPath(row.Sha256, row.Ext), part);   // an import's unfinished copy of those bytes
        await using (var jobs = Jobs(f)) await CrashAfterSwitchAsync(f, jobs);
        await f.ReopenAndRepairAsync();   // repair at the new root deletes its copy of the .part file
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(plain);
        f.Clock.NowMs += 31L * 24 * 60 * 60 * 1000;
        Assert.Equal(2, await trash.PurgeAsync(Ct));

        await using var again = Jobs(f);
        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 1, oldRoot), await Move(f, again).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal([part], LibraryFiles(oldRoot));
    }

    /// <summary>Important 4(3): a new move first finishes a pending cleanup; while that keeps old files, the move is refused and changes nothing more.</summary>
    [Fact]
    public async Task A_new_move_is_refused_while_a_cleanup_keeps_old_files_and_finishes_it_first_once_it_can()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        FileRow row;
        using (var c = f.Session.Db.OpenReader()) row = FilesRepository.GetById(c, null, plain)!;
        await using var jobs = Jobs(f);
        await CrashAfterSwitchAsync(f, jobs);
        var before = Snapshot(NewRoot(f));
        await File.WriteAllTextAsync(f.Session.Layout.StoredPath(row.Sha256, row.Ext), "PLAIN", Ct);   // its copy does not verify
        var other = NewRoot(f) + "-2";

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(other, new Progress<double>(), Ct));

        Assert.StartsWith(MoveFilesRoot.CleanupPending, e.Message);
        Assert.False(Directory.Exists(other));
        Assert.Null(Move(f, jobs).PendingTarget);
        Assert.Equal(oldRoot, Move(f, jobs).PendingCleanupRoot);
        Assert.Single(Snapshot(oldRoot));   // the cleanup ran: only the file it could not prove is copied stays

        await File.WriteAllTextAsync(f.Session.Layout.StoredPath(row.Sha256, row.Ext), "plain", Ct);
        Assert.Equal(MoveResult.Moved, await Move(f, jobs).RunAsync(other, new Progress<double>(), Ct));
        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(before, Snapshot(other));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Moving_back_to_a_root_whose_cleanup_is_pending_finishes_that_cleanup_first()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        await CrashAfterSwitchAsync(f, jobs);

        Assert.Equal(MoveResult.Moved, await Move(f, jobs).RunAsync(oldRoot, new Progress<double>(), Ct));

        Assert.Equal(oldRoot, f.Session.Settings.FilesRoot);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.False(Directory.Exists(NewRoot(f)));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
    }

    /// <summary>Minor 5: every check but the emptiness one comes before a pending cleanup runs, so a refused target deletes nothing.</summary>
    [Theory]
    [InlineData("nested")]
    [InlineData("reserved")]
    [InlineData("network")]
    [InlineData("no_space")]
    public async Task A_refused_target_deletes_nothing_while_a_cleanup_is_pending(string why)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        await CrashAfterSwitchAsync(f, jobs);
        var (move, target) = why switch
        {
            "nested" => (Move(f, jobs), Path.Combine(NewRoot(f), "sub")),
            "reserved" => (Move(f, jobs), f.Session.Layout.LibraryRoot),
            "network" => (Move(f, jobs, new AlwaysNetwork()), NewRoot(f) + "-2"),
            _ => (Move(f, jobs, space: new FakeFreeSpace { Bytes = 0 }), NewRoot(f) + "-2"),
        };

        var e = await Assert.ThrowsAsync<ArgumentException>(() => move.RunAsync(target, new Progress<double>(), Ct));

        Assert.StartsWith($"move_files_root.{why}", e.Message);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Equal(oldRoot, move.PendingCleanupRoot);
    }

    /// <summary>Minor 6: an unfinished move can be given up: its verified copies and temporary files go, the files root is untouched.</summary>
    [Fact]
    public async Task Abandoning_an_unfinished_move_deletes_its_copies_and_leaves_the_library_as_it_was()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterTemp, 2);   // one copy in place, the next one under its temporary name
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;
        Assert.Equal(2, Snapshot(NewRoot(f)).Count);
        var move = Move(f, jobs);
        Assert.Equal(NewRoot(f), move.PendingTarget);

        await move.AbandonPendingAsync(Ct);

        Assert.Null(move.PendingTarget);
        Assert.Empty(Snapshot(NewRoot(f)));
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        f.AssertConsistent();
        Assert.Equal(MoveResult.NothingPending, await move.ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal(new AbandonResult(null, false, 0), await move.AbandonPendingAsync(Ct));   // nothing pending: nothing happens

        Assert.Equal(MoveResult.Moved, await move.RunAsync(NewRoot(f), new Progress<double>(), Ct));   // the target is empty again
        f.AssertConsistent();
    }

    /// <summary>An abandon that was cut short is remembered, so that the next open finishes it and does not run the move.</summary>
    [Fact]
    public async Task A_cancelled_abandon_stays_requested_until_the_move_is_resumed_on_purpose()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 2;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        move.ThrowAfterFilesForTests = -1;
        Assert.False(move.AbandonRequested);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.AbandonPendingAsync(new CancellationToken(canceled: true)));
        Assert.True(move.AbandonRequested);
        Assert.NotNull(move.PendingTarget);

        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
        Assert.False(move.AbandonRequested);
    }

    /// <summary>Starting the same move again takes the abandon back, also when the start is refused or cancelled early.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Starting_the_same_move_again_takes_an_unfinished_abandon_back(bool refused)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 2;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.AbandonPendingAsync(new CancellationToken(canceled: true)));

        if (refused)
            await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs, space: new FakeFreeSpace { Bytes = 0 }).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        else
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), new CancellationToken(canceled: true)));

        Assert.False(move.AbandonRequested);
        Assert.NotNull(move.PendingTarget);
    }

    /// <summary>Another target is not that move: its abandon stays asked for.</summary>
    [Fact]
    public async Task A_refused_move_elsewhere_leaves_the_abandon_asked_for()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 2;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => move.AbandonPendingAsync(new CancellationToken(canceled: true)));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            Move(f, jobs, space: new FakeFreeSpace { Bytes = 0 }).RunAsync(NewRoot(f) + "-2", new Progress<double>(), Ct));

        Assert.True(move.AbandonRequested);
    }

    /// <summary>A-3: a target whose drive is not there cannot be cleared up, so the move is not forgotten.</summary>
    [Fact]
    public async Task Abandoning_with_the_target_unreachable_keeps_the_move_pending()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        await using var jobs = Jobs(f);
        var drive = f.Src("drive");
        Directory.CreateDirectory(drive);
        var target = Path.Combine(drive, "files");
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 2;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        Directory.Move(drive, drive + "-unplugged");

        var result = await move.AbandonPendingAsync(Ct);

        Assert.Equal(new AbandonResult(target, true, 0), result);
        Assert.Equal(target, move.PendingTarget);
        Assert.True(move.AbandonRequested);

        Directory.Move(drive + "-unplugged", drive);
        Assert.Equal(new AbandonResult(target, false, 0), await move.AbandonPendingAsync(Ct));
        Assert.Null(move.PendingTarget);
    }

    /// <summary>Minor 6: a copy whose twin in the files root does not verify (here: its file was purged meanwhile) is not the abandon's to delete.</summary>
    [Fact]
    public async Task Abandoning_keeps_target_files_without_a_verified_twin_in_the_files_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 4;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        // The purge takes the earlier trashed file too: both copies lose their twins.
        var lone = Snapshot(NewRoot(f)).Keys.Where(k => k.StartsWith("a1", StringComparison.Ordinal) || k.StartsWith(".trash", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, lone.Count);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(plain);
        f.Clock.NowMs += 31L * 24 * 60 * 60 * 1000;
        Assert.Equal(2, await trash.PurgeAsync(Ct));
        var before = Snapshot(oldRoot);

        await move.AbandonPendingAsync(Ct);

        Assert.Equal(lone, Snapshot(NewRoot(f)).Keys);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Null(move.PendingTarget);
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_switched_move_cannot_be_abandoned()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        await using var jobs = Jobs(f);
        await CrashAfterSwitchAsync(f, jobs);
        var move = Move(f, jobs);

        var e = await Assert.ThrowsAsync<MoveRefusedException>(() => move.AbandonPendingAsync(Ct));

        Assert.Equal(MoveFilesRoot.AlreadySwitched, e.Message);
        Assert.Equal(oldRoot, move.PendingCleanupRoot);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Equal(before, Snapshot(NewRoot(f)));
    }

    /// <summary>A real store whose folder listings (<see cref="IFileStore.EnumerateEntries"/>) can be replaced per folder.</summary>
    private sealed class ListingStore : IFileStore
    {
        private readonly Media.Files.FileStore _inner = new();

        public Dictionary<string, string[]> Listings { get; } = [];

        public IEnumerable<string> EnumerateEntries(string directory) =>
            Listings.TryGetValue(directory, out var entries) ? entries : _inner.EnumerateEntries(directory);

        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) => _inner.CreateNew(path);
        public void Flush(Stream stream) => _inner.Flush(stream);
        public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
        public void Delete(string path) => _inner.Delete(path);
        public bool Exists(string path) => _inner.Exists(path);
        public FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
        public bool IsLink(string path) => _inner.IsLink(path);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }

    /// <summary>
    /// Controller rule: Windows lists <c>System Volume Information</c> and <c>$RECYCLE.BIN</c> at every volume root, so at a
    /// volume root exactly those two (any case) do not count; anywhere else they do.
    /// </summary>
    [Fact]
    public void A_volume_root_holding_only_the_system_folders_counts_as_empty()
    {
        var store = new ListingStore();
        var root = Path.GetPathRoot(Path.GetTempPath())!;   // "/" here, "C:\" on Windows
        store.Listings[root] = [Path.Combine(root, "System Volume Information"), Path.Combine(root, "$Recycle.Bin")];
        Assert.True(MoveFilesRoot.IsEmptyFolder(store, root));

        store.Listings[root] = [.. store.Listings[root], Path.Combine(root, "photos")];
        Assert.False(MoveFilesRoot.IsEmptyFolder(store, root));
        store.Listings[root] = [Path.Combine(root, "$RECYCLE.BIN.old")];
        Assert.False(MoveFilesRoot.IsEmptyFolder(store, root));

        var folder = Path.Combine(root, "target");
        store.Listings[folder] = [Path.Combine(folder, "System Volume Information")];
        Assert.False(MoveFilesRoot.IsEmptyFolder(store, folder));
        store.Listings[folder] = [];
        Assert.True(MoveFilesRoot.IsEmptyFolder(store, folder));
    }

    [Fact]
    public async Task Whether_the_target_is_empty_is_asked_of_the_file_store()
    {
        var store = new ListingStore();
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await f.Import(f.Src("a.txt"));
        store.Listings[NewRoot(f)] = [Path.Combine(NewRoot(f), "someone-elses.txt")];
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.StartsWith(MoveFilesRoot.NonEmptyTarget, e.Message);
        Assert.Equal(0, MoveKeys(f));
    }

    private static Task SetSettingAsync(PipelineFixture f, string key, string value) => f.Session.Db.Writer.RunAsync((c, tx) =>
        c.Cmd("INSERT INTO settings(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value=excluded.value", tx)
            .P("$k", key).P("$v", value).RunNonQuery(), Ct);

    /// <summary>Critical 1 (a): a cleanup root that is the files root, or lies inside it or around it, is not cleaned: nothing is deleted and the key goes.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("00")]
    [InlineData("..")]
    public async Task A_cleanup_key_naming_the_files_root_or_a_folder_nested_with_it_deletes_nothing_and_goes(string relative)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var root = f.Session.Layout.FilesRoot;
        var before = Snapshot(root);
        await SetSettingAsync(f, "files_root_move_cleanup", Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(root, relative))));
        await using var jobs = Jobs(f);

        Assert.Equal(MoveOutcome.Moved, (await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct)).Outcome);

        Assert.Equal(before, Snapshot(root));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_new_move_does_not_clean_a_leftover_key_naming_the_files_root()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var before = Snapshot(f.Session.Layout.FilesRoot);
        await SetSettingAsync(f, "files_root_move_cleanup", f.Session.Layout.FilesRoot);
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);

        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
    }

    /// <summary>Critical 1 (a): an old file goes only when its copy is under the files root the DB has committed.</summary>
    [Fact]
    public async Task The_cleanup_deletes_nothing_when_the_committed_files_root_is_not_the_one_it_copied_to()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await using var jobs = Jobs(f);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;
        await SetSettingAsync(f, "files_root", NewRoot(f) + "-elsewhere");   // the DB no longer names the root this session switched to

        var result = await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct);

        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 4, oldRoot), result);
        Assert.Equal(before, Snapshot(oldRoot));
        Assert.Equal(1, f.Count("SELECT count(*) FROM settings WHERE key='files_root_move_cleanup'"));
    }

    /// <summary>
    /// Critical 1 (b): settings are saved without the files root, which only a move changes, so a snapshot taken before a move
    /// (or holding the pending target, or any other folder) cannot point the library elsewhere while the move is unfinished.
    /// A backup folder inside the pending target or the old root being cleaned is refused: the move would be stuck.
    /// </summary>
    [Fact]
    public async Task A_stale_settings_save_cannot_change_the_files_root_or_put_the_backups_in_an_unfinished_move()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var stale = f.Session.Settings;
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 1;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(NewRoot(f), new Progress<double>(), Ct));

        await f.Session.SaveSettingsAsync(stale with { FilesRoot = NewRoot(f) });   // the pending target
        Assert.Equal((oldRoot, (string?)null), (f.Session.Layout.FilesRoot, f.Session.Settings.FilesRoot));
        await f.Session.SaveSettingsAsync(stale with { FilesRoot = NewRoot(f) + "-other" });
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        var e = await Assert.ThrowsAsync<ArgumentException>(() => f.Session.SaveSettingsAsync(stale with { BackupFolder = Path.Combine(NewRoot(f), "bk"), TrashDays = 3 }));
        Assert.StartsWith(SettingsRepository.BackupFolderInMove, e.Message);
        Assert.Equal(30, f.Session.Settings.TrashDays);   // nothing was saved

        move.ThrowAfterFilesForTests = -1;
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;
        await f.Session.SaveSettingsAsync(stale);   // its files root is the default one: the old root
        Assert.Equal((NewRoot(f), NewRoot(f)), (f.Session.Layout.FilesRoot, f.Session.Settings.FilesRoot));
        e = await Assert.ThrowsAsync<ArgumentException>(() => f.Session.SaveSettingsAsync(stale with { BackupFolder = Path.Combine(oldRoot, "bk") }));
        Assert.StartsWith(SettingsRepository.BackupFolderInMove, e.Message);

        await ResumeAtStartUpAsync(f);
        Assert.Equal(NewRoot(f), f.Session.Settings.FilesRoot);
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_new_target_replaces_an_unfinished_move()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var before = Snapshot(f.Session.Layout.FilesRoot);
        await using var jobs = Jobs(f);
        var first = Move(f, jobs);
        first.ThrowAfterFilesForTests = 1;
        await Assert.ThrowsAsync<IOException>(() => first.RunAsync(NewRoot(f), new Progress<double>(), Ct));
        var other = NewRoot(f) + "-2";

        await Move(f, jobs).RunAsync(other, new Progress<double>(), Ct);

        Assert.Equal(other, f.Session.Layout.FilesRoot);
        Assert.Equal(before, Snapshot(other));
        Assert.Equal(0, MoveKeys(f));
        f.AssertConsistent();
        Assert.Equal(MoveOutcome.NothingPending, (await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
    }

    // ------------------------------------------------ final review M1: an old root that cannot be reached or listed

    private static FileRow RowOf(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    /// <summary>Final review M1: an unplugged drive (here the files root renamed away) must not pass for an empty files root.</summary>
    [Fact]
    public async Task A_move_is_refused_while_the_files_root_cannot_be_reached()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await f.Import(f.Src("a.txt"));
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        Directory.Move(oldRoot, oldRoot + "-away");
        Directory.CreateDirectory(NewRoot(f));
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<MoveRefusedException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.UnreachableRoot, e.Message);
        Assert.Equal((oldRoot, (string?)null), (f.Session.Layout.FilesRoot, f.Session.Settings.FilesRoot));
        Assert.Equal(0, MoveKeys(f));
        Assert.Empty(Directory.EnumerateFileSystemEntries(NewRoot(f)));

        Directory.Move(oldRoot + "-away", oldRoot);   // plugged in again: the move works
        await Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct);
        Assert.Equal(before, Snapshot(NewRoot(f)));
        f.AssertConsistent();
    }

    /// <summary>Final review M1: <see cref="IFileStore.Enumerate"/> skips links, so a row whose file is a link would lose it.</summary>
    [Fact]
    public async Task A_move_is_refused_while_a_library_folder_holds_a_linked_file()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        var row = RowOf(f, (await f.Import(f.Src("a.txt"))).FileId!.Value);
        var stored = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        var elsewhere = f.Src("elsewhere.txt");
        File.Move(stored, elsewhere);
        try
        {
            File.CreateSymbolicLink(stored, elsewhere);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Cannot create symbolic links here: " + x.Message);
        }

        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<MoveRefusedException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.LinkedFiles, e.Message);
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Equal(0, MoveKeys(f));
        Assert.False(Directory.Exists(NewRoot(f)));
        Assert.Equal("plain", await File.ReadAllTextAsync(stored, Ct));
    }

    /// <summary>
    /// Final review M1-b: a library folder that is itself a folder link (a shard, <c>.trash</c>), or that holds one, is
    /// refused like a linked file, before anything is copied or switched: what lies behind a link is not the library's to move.
    /// </summary>
    [Theory]
    [InlineData("shard")]
    [InlineData("trash")]
    [InlineData("inside a shard")]
    public async Task A_move_is_refused_while_a_library_folder_is_or_holds_a_folder_link(string which)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        var row = RowOf(f, (await f.Import(f.Src("a.txt"))).FileId!.Value);
        var layout = f.Session.Layout;
        var stored = layout.StoredPath(row.Sha256, row.Ext);
        var shard = Path.GetDirectoryName(stored)!;
        var elsewhere = f.Src("elsewhere");
        var link = which switch
        {
            "shard" => shard,
            "trash" => layout.TrashDir,
            _ => Path.Combine(shard, "folder"),
        };
        if (Directory.Exists(link)) Directory.Move(link, elsewhere);
        else Directory.CreateDirectory(elsewhere);
        try
        {
            Directory.CreateSymbolicLink(link, elsewhere);
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Cannot create symbolic links here: " + x.Message);
        }

        var oldRoot = layout.FilesRoot;
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<MoveRefusedException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.LinkedFiles, e.Message);
        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Equal(0, MoveKeys(f));
        Assert.False(Directory.Exists(NewRoot(f)));
        Assert.Equal("plain", await File.ReadAllTextAsync(stored, Ct));
    }

    /// <summary>Final review M1: a library folder that exists but cannot be listed fails the move before the switch.</summary>
    [Fact]
    public async Task A_move_fails_before_the_switch_while_a_library_folder_cannot_be_listed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        var row = RowOf(f, (await f.Import(f.Src("a.txt"))).FileId!.Value);
        var stored = f.Session.Layout.StoredPath(row.Sha256, row.Ext);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);

        using (UnlistableFolder.Lock(Path.GetDirectoryName(stored)!))
        {
            var e = await Assert.ThrowsAnyAsync<Exception>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
            Assert.True(e is IOException or UnauthorizedAccessException, e.ToString());
        }

        Assert.Equal(oldRoot, f.Session.Layout.FilesRoot);
        Assert.Equal(0, MoveKeys(f));
        Assert.Equal("plain", await File.ReadAllTextAsync(stored, Ct));
        f.AssertConsistent();
    }

    /// <summary>Final review M1: an old root that cannot be reached is not "nothing left": its key and finding stay.</summary>
    [Fact]
    public async Task A_cleanup_keeps_its_key_while_the_old_root_cannot_be_reached()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var before = Snapshot(oldRoot);
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await using var jobs = Jobs(f);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;
        Directory.Move(oldRoot, oldRoot + "-away");   // the old drive is unplugged before the cleanup

        Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 0, oldRoot), await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal(oldRoot, Move(f, jobs).PendingCleanupRoot);
        Assert.Equal(("move_leftovers", oldRoot), Findings(f).Select(x => (x.Kind, x.Detail)).Single());

        Directory.Move(oldRoot + "-away", oldRoot);
        Assert.Equal(MoveResult.Moved, await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.False(Directory.Exists(oldRoot));
        Assert.Equal(before, Snapshot(NewRoot(f)));
        Assert.Empty(Findings(f));
        f.AssertConsistent();
    }

    /// <summary>Final review M1: an old library folder that cannot be listed is not empty: the cleanup keeps its key.</summary>
    [Fact]
    public async Task A_cleanup_keeps_its_key_while_an_old_library_folder_cannot_be_listed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, plain) = await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        var row = RowOf(f, plain);
        var oldShard = Path.GetDirectoryName(f.Session.Layout.StoredPath(row.Sha256, row.Ext))!;
        f.Session.Crash = new CrashAtHit(CrashPoint.MoveAfterSwitch, 1);
        await using var jobs = Jobs(f);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(NewRoot(f), new Progress<double>(), Ct));
        f.Session.Crash = NoCrashPoints.Instance;

        using (UnlistableFolder.Lock(oldShard))
            Assert.Equal(new MoveResult(MoveOutcome.MovedCleanupPending, 0, oldRoot), await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal(oldRoot, Move(f, jobs).PendingCleanupRoot);

        Assert.Equal(MoveResult.Moved, await Move(f, jobs).ResumePendingAsync(new Progress<double>(), Ct));
        Assert.False(Directory.Exists(oldRoot));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Forget_pending_cleanup_removes_key_and_findings_and_moves_are_possible_again()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);
        using (var cts = new CancellationTokenSource())
        {
            var progress = new CancelAt(cts, 0.95);
            Assert.Equal(MoveOutcome.MovedCleanupPending, (await Move(f, jobs).RunAsync(NewRoot(f), progress, cts.Token)).Outcome);
        }

        var move = Move(f, jobs);
        Assert.Equal(oldRoot, move.PendingCleanupRoot);
        Directory.Delete(oldRoot, recursive: true);   // the user deleted the old folder by hand

        await move.ForgetPendingCleanupAsync();

        Assert.Null(move.PendingCleanupRoot);
        Assert.Equal(0, MoveKeys(f));
        Assert.DoesNotContain(Findings(f), x => x.Kind == MoveFilesRoot.LeftoversFinding);
        Assert.Equal(MoveOutcome.Moved, (await move.RunAsync(NewRoot(f) + "-again", new Progress<double>(), Ct)).Outcome);
    }

    [Fact]
    public async Task Forgetting_keeps_the_old_copies()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await SeedAsync(f);
        var oldRoot = f.Session.Layout.FilesRoot;
        await using var jobs = Jobs(f);
        using var cts = new CancellationTokenSource();
        await Move(f, jobs).RunAsync(NewRoot(f), new CancelAt(cts, 0.95), cts.Token);
        var before = Snapshot(oldRoot);
        Assert.NotEmpty(before);

        await Move(f, jobs).ForgetPendingCleanupAsync();

        Assert.Equal(before, Snapshot(oldRoot));
    }

    private sealed class CancelAt(CancellationTokenSource cts, double at) : IProgress<double>
    {
        public void Report(double value)
        {
            if (value > at) cts.Cancel();
        }
    }

}
