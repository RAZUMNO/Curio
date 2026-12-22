using System.Security.Cryptography;
using System.Text;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Part I: the ways out of an unfinished move, and what an unproven files folder may not do.</summary>
public class FilesRootRecoveryTests
{
    private const string Marker = ".curio-library";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class NoSync : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }

    private static JobScheduler Jobs(PipelineFixture f) => new(new JobStore(f.Session.Db, f.Session.Clock), 1);

    private static MoveFilesRoot Move(PipelineFixture f, JobScheduler jobs) => new(f.Session, jobs, new NoSync(), new FakeFreeSpace());

    private static async Task<List<long>> ImportAsync(PipelineFixture f, int count)
    {
        var ids = new List<long>();
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"mine{i}.txt"), $"mine {i}", Ct);
            ids.Add((await f.Import(f.Src($"mine{i}.txt"))).FileId!.Value);
        }

        return ids;
    }

    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(path) != Marker) map[Path.GetRelativePath(root, path)] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }

        return map;
    }

    /// <summary>A file named as the library would store it, in its shard: one the library has no row for.</summary>
    private static string Unknown(string root, string content)
    {
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
        Directory.CreateDirectory(Path.Combine(root, sha[..2]));
        var path = Path.Combine(root, sha[..2], sha + ".txt");
        File.WriteAllText(path, content);
        return path;
    }

    private static async Task InterruptAsync(MoveFilesRoot move, string target, int files)
    {
        move.ThrowAfterFilesForTests = files;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        move.ThrowAfterFilesForTests = -1;
    }

    // ---- I-1: the target's drive is away, or another one sits at its path

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_move_outlives_an_open_without_its_drive(bool otherStick, bool abandon)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var mine = Snapshot(f.Session.Layout.FilesRoot);
        var drive = f.Src("drive");
        Directory.CreateDirectory(drive);
        var target = Path.Combine(drive, "target");
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await InterruptAsync(move, target, 3);
        var away = f.Src("unplugged");
        Directory.Move(drive, away);

        if (otherStick)
        {
            // An empty stick at the path: the resume starts on it and is cut short there.
            Directory.CreateDirectory(drive);
            await InterruptAsync(move, target, 1);
            Directory.Delete(drive, recursive: true);
        }
        else
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));
            Assert.Equal(MoveFilesRoot.TargetUnreachable, e.Message);
            Assert.False(Directory.Exists(drive));
        }

        Directory.Move(away, drive);

        if (abandon)
        {
            var result = await move.AbandonPendingAsync(Ct);
            Assert.False(result.TargetNotOurs);
            Assert.Null(move.PendingTarget);
            Assert.Empty(Snapshot(target));
            Assert.Equal(mine, Snapshot(f.Session.Layout.FilesRoot));
        }
        else
        {
            Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
            f.AssertConsistent();
        }
    }

    // ---- I-2: the old root cannot take the move's id

    [Fact]
    public async Task A_move_waits_when_the_old_root_cannot_take_its_id()
    {
        string? full = null;
        var store = new CreateHookStore(path =>
        {
            if (full is not null && path.StartsWith(Path.Combine(full, Marker), StringComparison.Ordinal))
                throw new IOException("There is not enough space on the disk.", unchecked((int)0x80070070));
        });
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mine = Snapshot(root);
        var target = f.Src("target");
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        full = root;

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.RunAsync(target, new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.OldRootNotWritable, e.Message);
        Assert.Equal(root, f.Session.Layout.FilesRoot);
        Assert.Equal(target, move.PendingTarget);
        Assert.Null(move.PendingCleanupRoot);
        Assert.Equal(mine, Snapshot(root));

        full = null;
        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
        Assert.False(Directory.Exists(root));
        f.AssertConsistent();
    }

    [Fact]
    public void The_mark_is_written_again_after_a_sharing_violation()
    {
        using var tmp = new TempDir();
        var failures = 2;
        var store = new CreateHookStore(_ =>
        {
            if (failures-- > 0) throw new IOException("in use", unchecked((int)0x80070020));
        });

        Assert.True(LibraryMarker.TryWrite(store, tmp.Path, LibraryMarker.NewId()));
        Assert.True(File.Exists(Path.Combine(tmp.Path, Marker)));
    }

    // ---- I-3: unknown stored names in an unmarked custom folder

    private static async Task<(PipelineFixture F, string Theirs)> BesideUnknownAsync()
    {
        var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        f.ForgetMarker();
        var theirs = Unknown(root, "theirs");
        await f.PointFilesRootAsync(root);
        await ImportAsync(f, 1);
        return (f, theirs);
    }

    [Fact]
    public async Task An_unmarked_folder_with_unknown_files_is_not_adopted_marked_or_moved()
    {
        var (f, theirs) = await BesideUnknownAsync();
        await using var _ = f;
        var root = f.Session.Layout.FilesRoot;

        await new LibraryCheck(f.Session, f.Pipeline).VerifyAllAsync(new Progress<double>(), Ct);
        await f.PointFilesRootAsync(root);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.RunAsync(f.Src("target"), new Progress<double>(), Ct));

        Assert.Equal(MoveFilesRoot.FolderNotProven, e.Message);
        Assert.Null(move.PendingTarget);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM findings WHERE detail='{LibraryCheck.FolderNotProven}'"));
        Assert.False(File.Exists(Path.Combine(root, Marker)));
        Assert.True(f.Session.FilesRootAvailable);
        Assert.True(f.Session.FilesRootNeedsConfirmation());
        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public async Task A_move_never_leads_to_deleting_the_unknown_files_of_an_unmarked_folder()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        f.ForgetMarker();
        var theirs = Unknown(root, "theirs");
        await f.PointFilesRootAsync(root);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        try
        {
            await move.RunAsync(f.Src("target"), new Progress<double>(), Ct);
        }
        catch (InvalidOperationException)
        {
            // refused
        }

        await new LibraryCheck(f.Session, f.Pipeline).VerifyAllAsync(new Progress<double>(), Ct);
        await move.ResumePendingAsync(new Progress<double>(), Ct);

        Assert.True(File.Exists(theirs));
    }

    [Fact]
    public async Task Confirming_the_folder_takes_its_unknown_files_in()
    {
        var (f, _) = await BesideUnknownAsync();
        await using var __ = f;
        var root = f.Session.Layout.FilesRoot;

        Assert.True(await f.Session.ConfirmFilesRootAsync());
        await new LibraryCheck(f.Session, f.Pipeline).VerifyAllAsync(new Progress<double>(), Ct);

        Assert.True(File.Exists(Path.Combine(root, Marker)));
        Assert.False(f.Session.FilesRootNeedsConfirmation());
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        await using var jobs = Jobs(f);
        Assert.Equal(MoveOutcome.Moved, (await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct)).Outcome);
        f.AssertConsistent();
    }

    // ---- I-5: an abandon cut short after it took the target's mark away

    [Fact]
    public async Task An_abandon_cut_short_after_unmarking_is_not_stuck()
    {
        string? mark = null;
        var store = new DeleteHookStore(path =>
        {
            if (path != mark) return;
            mark = null;
            File.Delete(path);
            throw new SimulatedCrashException("after unmarking");
        });
        await using var f = await PipelineFixture.CreateAsync(files: store);
        await ImportAsync(f, 5);
        var target = f.Src("target");
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await InterruptAsync(move, target, 3);
        // One original is lost, so its copy has no twin and is kept.
        var copy = Snapshot(target).Keys.First(k => !k.StartsWith('.'));
        File.Delete(Path.Combine(f.Session.Layout.FilesRoot, copy));
        mark = Path.Combine(target, Marker);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.AbandonPendingAsync(Ct));

        Assert.Null(move.PendingTarget);
        Assert.False(move.AbandonRequested);
        Assert.True(File.Exists(Path.Combine(target, copy)));
    }

    // ---- I-6: the target's path comes to point at the old root itself

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_target_path_that_points_at_the_old_root_costs_nothing(bool resume)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mine = Snapshot(root);
        var target = f.Src("target");
        f.Session.Crash = new CrashAt(CrashPoint.MoveAfterOldMarker);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        Directory.Delete(target, recursive: true);
        Directory.CreateSymbolicLink(target, root);

        if (resume)
        {
            var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));
            Assert.Equal(MoveFilesRoot.TargetNotOurs, e.Message);
        }
        else
        {
            Assert.True((await move.AbandonPendingAsync(Ct)).TargetNotOurs);
        }

        Assert.Equal(mine, Snapshot(root));
        Assert.Equal(target, move.PendingTarget);
    }

    // ---- I-7: what the user vouched for does not stand against another library's mark

    [Fact]
    public async Task A_vouched_folder_that_now_carries_another_librarys_mark_is_not_proven()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        await ImportAsync(f, 5);
        f.ForgetMarker();
        foreach (var file in Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories).Order().Skip(1)) File.Delete(file);
        await f.PointFilesRootAsync(root);
        Assert.False(f.Session.FilesRootAvailable);
        var mark = Path.Combine(root, Marker);
        Directory.CreateDirectory(mark);   // the folder takes no mark, so only the user's word stands
        Assert.True(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask, useAnyway: true));
        Assert.True(f.Session.ProveFilesRoot());
        Directory.Delete(mark);
        File.WriteAllText(mark, $$"""{"library":"{{Guid.NewGuid():N}}"}""");

        Assert.False(f.Session.ProveFilesRoot());
        Assert.False(f.Session.FilesRootAvailable);
    }

    private sealed class CrashAt(string point) : ICrashPoints
    {
        private bool _done;

        public void Hit(string p)
        {
            if (_done || p != point) return;
            _done = true;
            throw new SimulatedCrashException(p);
        }
    }
}
