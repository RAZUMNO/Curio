using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Import;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Thumbs;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>
/// The steps that delete or forget a user's files, against a files folder that is not (or not wholly) the library's
/// (ts-ahp.15, review of part C: C-I1, C-I2, C-M1..C-M3).
/// </summary>
public class FilesRootSafetyTests
{
    private const long Day = 24L * 3600 * 1000;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NoSync : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }

    private sealed class CrashHook(string point, int hit, Action then) : ICrashPoints
    {
        private int _hits;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Increment(ref _hits) == hit) then();
        }
    }

    private static JobScheduler Jobs(PipelineFixture f) => new(new JobStore(f.Session.Db, f.Session.Clock), 1);

    private static MoveFilesRoot Move(PipelineFixture f, JobScheduler jobs) => new(f.Session, jobs, new NoSync(), new FakeFreeSpace());

    private static async Task<List<long>> ImportAsync(PipelineFixture f, int count, string prefix = "mine")
    {
        var ids = new List<long>();
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{prefix}{i}.txt"), $"{prefix} {i}", Ct);
            ids.Add((await f.Import(f.Src($"{prefix}{i}.txt"))).FileId!.Value);
        }

        return ids;
    }

    /// <summary>A files folder of the user's own choosing (the library's default one holds nobody else's files).</summary>
    private static async Task<PipelineFixture> ElsewhereAsync()
    {
        var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        return f;
    }

    private static string Stranger(string folder, string content = "someone else's")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content))) + ".txt");
        File.WriteAllText(path, content);
        return path;
    }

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

    /// <summary>Another library's files folder, built beside the fixture: files in a shard, in .trash and in .staging.</summary>
    private static string OtherLibrary(PipelineFixture f)
    {
        var other = f.Src("other");
        Stranger(Path.Combine(other, "ab"), "theirs 1");
        Stranger(Path.Combine(other, ".trash"), "theirs 2");
        Stranger(Path.Combine(other, ".staging"), "theirs 3");
        return other;
    }

    private static string EmptyStructure(PipelineFixture f)
    {
        var other = f.Src("empty");
        Directory.CreateDirectory(Path.Combine(other, ".staging"));
        Directory.CreateDirectory(Path.Combine(other, ".trash"));
        return other;
    }

    /// <summary>The drive at the files root is swapped for <paramref name="other"/>; returns where the library's folder went.</summary>
    private static string Swap(string root, string other)
    {
        var away = root + "-away";
        Directory.Move(root, away);
        Directory.Move(other, root);
        return away;
    }

    private static long Keys(PipelineFixture f) =>
        f.Count("SELECT count(*) FROM settings WHERE key IN ('files_root', 'files_root_move_pending', 'files_root_move_cleanup')");

    // ---- C-I1: a move proves the folder before it copies, switches and deletes

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_move_after_the_drive_was_swapped_refuses_and_leaves_the_other_folder_alone(bool emptyFolder)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var root = f.Session.Layout.FilesRoot;
        Swap(root, emptyFolder ? EmptyStructure(f) : OtherLibrary(f));
        var there = Snapshot(root);
        var target = f.Src("target");
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => Move(f, jobs).RunAsync(target, new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.UnreachableRoot, e.Message);
        Assert.Equal(there, Snapshot(root));
        Assert.Equal(root, f.Session.Layout.FilesRoot);
        Assert.Equal(0, Keys(f));
        Assert.Empty(Snapshot(target));
        Assert.False(f.Session.FilesRootAvailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_drive_swapped_during_the_copy_is_not_switched_away_from_nor_deleted(bool emptyFolder)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var root = f.Session.Layout.FilesRoot;
        var other = emptyFolder ? EmptyStructure(f) : OtherLibrary(f);
        SortedDictionary<string, string>? there = null;
        f.Session.Crash = new CrashHook(CrashPoint.MoveAfterFile, 5, () =>
        {
            Swap(root, other);
            there = Snapshot(root);
        });
        var target = f.Src("target");
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.RunAsync(target, new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.UnreachableRoot, e.Message);
        Assert.Equal(there, Snapshot(root));
        Assert.Equal(root, f.Session.Layout.FilesRoot);
        Assert.Equal(target, move.PendingTarget);
        Assert.Null(move.PendingCleanupRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resuming_a_move_against_a_swapped_folder_keeps_the_targets_copies(bool emptyFolder)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var root = f.Session.Layout.FilesRoot;
        var target = f.Src("target");
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 3;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        move.ThrowAfterFilesForTests = -1;
        var copies = Snapshot(target);
        Assert.Equal(3, copies.Count);
        Swap(root, emptyFolder ? EmptyStructure(f) : OtherLibrary(f));
        var there = Snapshot(root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));

        Assert.Equal(copies, Snapshot(target));
        Assert.Equal(there, Snapshot(root));
        Assert.Equal(target, move.PendingTarget);
    }

    [Fact]
    public async Task A_resumed_cleanup_against_a_swapped_new_folder_deletes_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var root = f.Session.Layout.FilesRoot;
        var target = f.Src("target");
        f.Session.Crash = new CrashHook(CrashPoint.MoveAfterSwitch, 1, () => throw new SimulatedCrashException("switched"));
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        var old = Snapshot(root);
        Swap(target, EmptyStructure(f));

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.UnreachableRoot, e.Message);
        Assert.Equal(old, Snapshot(root));
        Assert.False(f.Session.FilesRootAvailable);
    }

    // The old drive now holds another library that has bytes this one once purged: not this library's to delete.
    [Fact]
    public async Task A_resumed_cleanup_of_a_swapped_old_folder_deletes_none_of_its_files()
    {
        await using var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, 6);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(ids[0]);
        f.Clock.NowMs += 400 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        var root = f.Session.Layout.FilesRoot;
        var target = f.Src("target");
        f.Session.Crash = new CrashHook(CrashPoint.MoveAfterSwitch, 1, () => throw new SimulatedCrashException("switched"));
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        var other = OtherLibrary(f);
        Stranger(Path.Combine(other, "cd"), "mine 0");   // the purged bytes
        Swap(root, other);
        var there = Snapshot(root);

        await move.ResumePendingAsync(new Progress<double>(), Ct);

        Assert.Equal(there, Snapshot(root));
    }

    // With no file of its own a library cannot prove any folder. Moving would copy the strangers into a marked folder, where
    // the check takes them in and the cleanup then deletes the originals: the move is refused.
    [Fact]
    public async Task A_move_of_an_empty_library_keeps_the_files_of_whoever_is_in_its_folder()
    {
        await using var f = await ElsewhereAsync();
        var root = f.Session.Layout.FilesRoot;
        Directory.Delete(root, recursive: true);
        Directory.Move(OtherLibrary(f), root);
        var there = Snapshot(root);
        await using var jobs = Jobs(f);

        var move = Move(f, jobs);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.RunAsync(f.Src("target"), new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.FolderNotProven, e.Message);
        Assert.Null(move.PendingTarget);
        Assert.False(Directory.Exists(f.Src("target")));
        Assert.Equal(there, Snapshot(root));
    }

    // ---- C-M2: in the recorded folder, strangers switch the deletions off and nothing else

    [Theory]
    [InlineData(".staging")]
    [InlineData(".trash")]
    [InlineData("ab")]
    public async Task A_small_library_opens_beside_strangers_in_its_folder(string folder)
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 1);
        var stranger = Stranger(Path.Combine(f.Session.Layout.FilesRoot, folder));

        await f.ReopenAndRepairAsync();

        Assert.True(f.Session.FilesRootAvailable);
        // A shard's stranger may be adopted, but its bytes stay in the folder.
        Assert.Contains("someone else's", Directory.EnumerateFiles(f.Session.Layout.FilesRoot, "*", SearchOption.AllDirectories).Select(File.ReadAllText));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Strangers_switch_off_staging_deletions_and_the_trash_sweep(int files)
    {
        await using var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, files + 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(ids[^1]);
        f.Clock.NowMs += 400 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        var layout = f.Session.Layout;
        var leftover = Stranger(layout.TrashDir, $"mine {files}");   // the purged bytes, back in .trash
        var temp = layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(temp, "someone's", Ct);
        var stranger = Stranger(layout.StagingDir);
        var check = new LibraryCheck(f.Session, f.Pipeline);

        await check.RepairStagingAsync();
        await check.CheckTrashAsync(Ct);

        Assert.True(File.Exists(stranger));
        Assert.True(File.Exists(temp));
        Assert.True(File.Exists(leftover));

        File.Delete(stranger);   // looked at again at each step: without strangers the clean-up works
        await check.RepairStagingAsync();
        await check.CheckTrashAsync(Ct);

        Assert.False(File.Exists(temp));
        Assert.False(File.Exists(leftover));
    }

    private static async Task<(PipelineFixture F, List<long> Ids)> OnlyTrashedAndGoneAsync(int count)
    {
        var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, count);
        var trash = new TrashService(f.Session, f.NearMatch);
        foreach (var id in ids) await trash.TrashAsync(id);
        foreach (var file in Directory.GetFiles(f.Session.Layout.TrashDir)) File.Delete(file);
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);
        return (f, ids);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public async Task A_library_of_only_trashed_files_that_are_gone_opens_and_forgets_none(int count)
    {
        var (f, _) = await OnlyTrashedAndGoneAsync(count);
        await using var _f = f;
        Assert.True(f.Session.FilesRootAvailable);
        f.Clock.NowMs += 400 * Day;

        Assert.Equal(0, await new TrashService(f.Session, f.NearMatch).PurgeAsync(Ct));

        Assert.Equal(count, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task Trashed_files_that_are_gone_are_purged_once_another_file_proves_the_folder()
    {
        await using var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, 3);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(ids[0]);
        foreach (var file in Directory.GetFiles(f.Session.Layout.TrashDir)) File.Delete(file);
        f.Clock.NowMs += 400 * Day;

        Assert.Equal(1, await trash.PurgeAsync(Ct));
    }

    // ---- C-M1: a library of held items only

    private static async Task<PipelineFixture> OnlyHeldAsync(int count)
    {
        var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, count);
        var trash = new TrashService(f.Session, f.NearMatch);
        foreach (var id in ids) await trash.TrashAsync(id);
        f.Clock.NowMs += 400 * Day;
        await trash.PurgeAsync(Ct);
        for (var i = 0; i < count; i++) await f.Import(f.Src($"mine{i}.txt"));
        Assert.Equal(count, f.Count("SELECT count(*) FROM import_review"));
        return f;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Held_items_with_no_copy_there_do_not_prove_the_folder(int count)
    {
        await using var f = await OnlyHeldAsync(count);
        foreach (var file in f.Staging()) File.Delete(file);
        f.ForgetMarker();

        Assert.False(f.Session.ProveFilesRoot());
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);
        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task One_held_copy_that_is_there_proves_the_folder()
    {
        await using var f = await OnlyHeldAsync(3);
        foreach (var file in f.Staging()[1..]) File.Delete(file);

        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);

        Assert.True(f.Session.FilesRootAvailable);
    }

    // ---- C-M3: what the user vouched for

    private static async Task<PipelineFixture> VouchedAsync()
    {
        var f = await ElsewhereAsync();
        await ImportAsync(f, 5);
        foreach (var file in Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories)) File.Delete(file);
        Stranger(Path.Combine(f.Session.Layout.FilesRoot, "ab"));
        f.ForgetMarker();
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);
        Assert.False(f.Session.FilesRootAvailable);
        Assert.True(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask, useAnyway: true));
        return f;
    }

    [Fact]
    public async Task A_folder_taken_on_the_users_word_passes_the_next_proof()
    {
        await using var f = await VouchedAsync();

        Assert.True(f.Session.ProveFilesRoot());
    }

    [Fact]
    public async Task Files_imported_since_the_user_vouched_are_evidence_too()
    {
        await using var f = await VouchedAsync();
        await ImportAsync(f, 2, "new");
        var root = f.Session.Layout.FilesRoot;
        Assert.True(f.Session.ProveFilesRoot());

        Swap(root, EmptyStructure(f));

        Assert.False(f.Session.ProveFilesRoot());
    }

    [Fact]
    public async Task A_move_keeps_what_the_user_vouched_for()
    {
        await using var f = await VouchedAsync();
        await ImportAsync(f, 2, "new");
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);

        Assert.True(f.Session.FilesRootVouched);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(1);
        f.Clock.NowMs += 400 * Day;
        Assert.Equal(0, await trash.PurgeAsync(Ct));   // its file is absent: not forgotten
    }

    // Nothing of the vouched files is there to judge by: the mark written on the user's word tells the folder apart.
    [Fact]
    public async Task A_folder_vouched_for_with_nothing_to_judge_by_is_still_told_from_another()
    {
        await using var f = await VouchedAsync();

        Swap(f.Session.Layout.FilesRoot, EmptyStructure(f));

        Assert.False(f.Session.ProveFilesRoot());
    }

    // In a folder without a mark, a staged copy of bytes the library only remembers may be another library's.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_remembered_hash_counts_for_a_staged_copy_only_in_a_marked_folder(bool marked)
    {
        await using var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, 2);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(ids[0]);
        f.Clock.NowMs += 400 * Day;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        Stranger(f.Session.Layout.StagingDir, "mine 0");   // the purged bytes
        if (!marked) f.ForgetMarker();

        Assert.Equal(!marked, f.Session.DeletionsOff());
    }

    // ---- C-I2: a move whose abandon was asked for does not block "Locate folder"

    [Fact]
    public async Task Relocating_drops_a_move_the_user_gave_up()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 3);
        var drive = f.Src("drive");
        Directory.CreateDirectory(drive);
        await using (var jobs = Jobs(f))
        {
            var move = Move(f, jobs);
            move.ThrowAfterFilesForTests = 1;
            await Assert.ThrowsAsync<IOException>(() => move.RunAsync(Path.Combine(drive, "files"), new Progress<double>(), Ct));
            Directory.Delete(drive, recursive: true);   // the target drive is dead
            Assert.True((await move.AbandonPendingAsync(Ct)).TargetUnreachable);
        }

        var root = f.Session.Layout.FilesRoot;
        var byHand = f.Src("by-hand");
        Directory.Move(root, byHand);
        await f.PointFilesRootAsync(root);

        var report = await new RelocateFilesRoot(f.Session).RunAsync(byHand, false, new Progress<double>(), Ct);

        Assert.Equal(RelocateResult.Switched, report.Result);
        Assert.Equal(0, f.Count("SELECT count(*) FROM settings WHERE key IN ('files_root_move_pending', 'files_root_move_abandon')"));
    }

    [Fact]
    public async Task A_target_that_cannot_be_listed_is_not_reported_as_cleared()
    {
        var fail = false;
        var target = "";
        await using var f = await PipelineFixture.CreateAsync(files: new EnumerateFaultStore(path => fail && path.StartsWith(target, StringComparison.Ordinal)));
        target = f.Src("target");
        await ImportAsync(f, 3);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 1;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        fail = true;

        var result = await move.AbandonPendingAsync(Ct);

        Assert.Null(result.KeptCount);
    }

    // ---- R-5: rebuilds wait for a move; a file briefly in use is tried again

    private static async Task ImportImagesAsync(PipelineFixture f, int count)
    {
        for (var i = 0; i < count; i++)
        {
            using (var image = PipelineFixture.Flat(32, 32, 40 * (i + 1))) image.WriteToFile(f.Src($"{i}.png"));
            await f.Import(f.Src($"{i}.png"));
        }

        Assert.Equal(count, f.Count("SELECT count(*) FROM files WHERE decode_state='ok'"));
    }

    [Fact]
    public async Task A_rebuild_reads_no_file_while_the_files_folder_moves()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportImagesAsync(f, 2);
        var maker = new CountingMaker();
        await using var thumbs = new ThumbnailService(f.Session, maker);
        await using var jobs = Jobs(f);
        jobs.Register(ThumbnailService.RebuildJobType, thumbs.AsRebuildHandler());
        var during = -1;
        var move = new MoveFilesRoot(f.Session, jobs, new NoSync(), new FakeFreeSpace())
        {
            WhileHeldForTests = async () =>
            {
                await jobs.EnqueueAsync(ThumbnailService.RebuildJobType,
                    JsonSerializer.Serialize(new ThumbRebuildPayload(0), JobJson.Default.ThumbRebuildPayload));
                await Task.Delay(500, Ct);
                during = maker.Calls.Count;
            },
        };

        await move.RunAsync(f.Src("target"), new Progress<double>(), Ct);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(0, during);
        Assert.Equal(2, maker.Calls.Count);
        Assert.All(maker.Calls, c => Assert.StartsWith(f.Src("target"), c.Path));
    }

    [Fact]
    public async Task A_move_waits_only_for_the_file_a_running_rebuild_is_reading()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportImagesAsync(f, 3);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var maker = new CountingMaker { Hold = release, OnCall = _ => started.TrySetResult() };
        await using var thumbs = new ThumbnailService(f.Session, maker);
        await using var jobs = Jobs(f);
        jobs.Register(ThumbnailService.RebuildJobType, thumbs.AsRebuildHandler());
        await jobs.EnqueueAsync(ThumbnailService.RebuildJobType,
            JsonSerializer.Serialize(new ThumbRebuildPayload(0), JobJson.Default.ThumbRebuildPayload));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var moving = Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);
        await Task.Delay(200, Ct);
        Assert.False(moving.IsCompleted);   // the open file cannot be moved

        maker.Hold = null;
        release.SetResult();

        Assert.Equal(MoveOutcome.Moved, (await moving.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Outcome);
        await jobs.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(3, maker.Calls.Count);
    }

    [Fact]
    public async Task An_old_copy_briefly_in_use_is_deleted_on_a_second_try()
    {
        var root = "";
        var failures = 0;
        await using var f = await PipelineFixture.CreateAsync(files: new DeleteHookStore(path =>
        {
            if (root.Length > 0 && path.StartsWith(root, StringComparison.Ordinal) && Interlocked.Increment(ref failures) == 1)
                throw new IOException("in use");
        }));
        await ImportAsync(f, 2);
        root = f.Session.Layout.FilesRoot + Path.DirectorySeparatorChar;
        await using var jobs = Jobs(f);

        var result = await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);

        Assert.Equal(MoveOutcome.Moved, result.Outcome);
        Assert.True(failures > 2);
    }
}
