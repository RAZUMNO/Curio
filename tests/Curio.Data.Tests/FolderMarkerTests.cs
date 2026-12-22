using System.Security.Cryptography;
using System.Text;
using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>The identity file <c>.curio-library</c> in the files folder, and the steps that delete because of it (ts-ahp.15).</summary>
public class FolderMarkerTests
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

    private static async Task<PipelineFixture> ElsewhereAsync()
    {
        var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        return f;
    }

    private static string Stranger(string folder, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content))) + ".txt");
        File.WriteAllText(path, content);
        return path;
    }

    private static void MarkForeign(string root)
    {
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(root, Marker), $$"""{"library":"{{Guid.NewGuid():N}}"}""");
    }

    private static SortedDictionary<string, string> Snapshot(string root)
    {
        var map = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (!Directory.Exists(root)) return map;
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            map[Path.GetRelativePath(root, path)] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        return map;
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)));
    }

    // Another library's folder: a file with the same bytes as one of ours at the same place, and files of their own.
    private static void AnotherLibraryAt(string root, IReadOnlyDictionary<string, string> ours, string oursRoot, bool marked)
    {
        var twin = ours.Keys.First(k => k != Marker);
        var bytes = File.ReadAllBytes(Path.Combine(oursRoot, twin));
        if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        Directory.CreateDirectory(Path.Combine(root, Path.GetDirectoryName(twin)!));
        File.WriteAllBytes(Path.Combine(root, twin), bytes);
        Stranger(Path.Combine(root, "ab"), "theirs 1");
        Stranger(Path.Combine(root, ".trash"), "theirs 2");
        Stranger(Path.Combine(root, ".staging"), "theirs 3");
        Directory.CreateDirectory(Path.Combine(root, ".move-tmp"));
        File.WriteAllText(Path.Combine(root, ".move-tmp", "x"), "theirs 4");
        if (marked) MarkForeign(root);
    }

    private static async Task<(MoveFilesRoot Move, string Target)> InterruptedMoveAsync(PipelineFixture f, JobScheduler jobs)
    {
        await ImportAsync(f, 5);
        var target = f.Src("target");
        var move = Move(f, jobs);
        move.ThrowAfterFilesForTests = 3;
        await Assert.ThrowsAsync<IOException>(() => move.RunAsync(target, new Progress<double>(), Ct));
        move.ThrowAfterFilesForTests = -1;
        return (move, target);
    }

    // ---- finding 1: a resumed or abandoned move against another library at the target

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_resumed_move_leaves_another_library_at_its_target_alone(bool marked)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = Jobs(f);
        var (move, target) = await InterruptedMoveAsync(f, jobs);
        var root = f.Session.Layout.FilesRoot;
        AnotherLibraryAt(target, Snapshot(root), root, marked);
        var there = Snapshot(target);
        var mine = Snapshot(root);

        await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));

        Assert.Equal(there, Snapshot(target));
        Assert.Equal(mine, Snapshot(root));
        Assert.Equal(target, move.PendingTarget);
        Assert.Equal(root, f.Session.Layout.FilesRoot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_abandoned_move_leaves_another_library_at_its_target_alone(bool marked)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = Jobs(f);
        var (move, target) = await InterruptedMoveAsync(f, jobs);
        var root = f.Session.Layout.FilesRoot;
        AnotherLibraryAt(target, Snapshot(root), root, marked);
        var there = Snapshot(target);

        await move.AbandonPendingAsync(Ct);

        Assert.Equal(there, Snapshot(target));
        Assert.Equal(target, move.PendingTarget);
    }

    // Marker or not: a name the library has no record of is never a stale copy of its own.
    [Fact]
    public async Task A_resumed_move_keeps_a_name_the_library_has_no_record_of_at_its_target()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = Jobs(f);
        var (move, target) = await InterruptedMoveAsync(f, jobs);
        var unknown = Stranger(Path.Combine(target, ".trash"), "nobody knows");

        await move.ResumePendingAsync(new Progress<double>(), Ct);

        Assert.True(File.Exists(unknown));
    }

    // ---- finding 3: a small library whose files are gone, moved by the app itself

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_small_library_opens_after_its_own_move(bool onlyTrashedAndGone)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await ImportAsync(f, 2);
        if (onlyTrashedAndGone)
        {
            var trash = new TrashService(f.Session, f.NearMatch);
            foreach (var id in ids) await trash.TrashAsync(id);
            foreach (var file in Directory.GetFiles(f.Session.Layout.TrashDir)) File.Delete(file);
        }
        else
        {
            // Deleted outside the app, the shard folders left: the check reports them.
            foreach (var file in Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories)) File.Delete(file);
            await f.ReopenAndRepairAsync();
            Assert.Equal(2, f.Count("SELECT count(*) FROM findings WHERE kind='missing'"));
        }

        await using (var jobs = Jobs(f))
            await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);

        await f.ReopenAndRepairAsync();

        Assert.True(f.Session.FilesRootAvailable);
    }

    // ---- finding 4: an empty library and another library's files

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_empty_library_does_not_take_in_and_then_delete_another_librarys_files(bool marked)
    {
        await using var f = await ElsewhereAsync();
        var root = f.Session.Layout.FilesRoot;
        File.Delete(Path.Combine(root, Marker));
        var content = "theirs";
        var shard = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content)))[..2];
        var theirs = Stranger(Path.Combine(root, shard), content);
        if (marked) MarkForeign(root);

        await f.ReopenAndRepairAsync();

        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        await using var jobs = Jobs(f);
        try
        {
            await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);
        }
        catch (InvalidOperationException)
        {
            // a foreign folder is not moved at all
        }

        Assert.True(File.Exists(theirs));
    }

    // ---- finding 5: the old root's cleanup, and whatever is at that path by then

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_resumed_cleanup_deletes_nothing_from_a_clone_or_another_library_at_the_old_path(bool foreign)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 5);
        var root = f.Session.Layout.FilesRoot;
        var clone = f.Src("clone");
        CopyTree(root, clone);
        f.Session.Crash = new CrashOnce(CrashPoint.MoveAfterSwitch);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.RunAsync(f.Src("target"), new Progress<double>(), Ct));
        Directory.Delete(root, recursive: true);
        Directory.Move(clone, root);
        if (foreign) MarkForeign(root);
        var there = Snapshot(root);

        await move.ResumePendingAsync(new Progress<double>(), Ct);

        Assert.Equal(there, Snapshot(root));
    }

    private sealed class CrashOnce(string point) : ICrashPoints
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
