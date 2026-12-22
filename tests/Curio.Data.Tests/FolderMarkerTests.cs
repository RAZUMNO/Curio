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

    // ---- the marks through a move

    private static string? MarkOf(string root) =>
        File.Exists(Path.Combine(root, Marker)) ? File.ReadAllText(Path.Combine(root, Marker)) : null;

    [Fact]
    public async Task A_move_leaves_the_mark_at_the_new_root_and_takes_the_old_one_away()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 2);
        var root = f.Session.Layout.FilesRoot;
        var mark = MarkOf(root);
        Assert.NotNull(mark);
        await using var jobs = Jobs(f);

        await Move(f, jobs).RunAsync(f.Src("target"), new Progress<double>(), Ct);

        Assert.Equal(mark, MarkOf(f.Src("target")));   // no move id left
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(CrashPoint.MoveAfterPending)]
    [InlineData(CrashPoint.MoveAfterTargetMarker)]
    [InlineData(CrashPoint.MoveAfterTemp)]
    [InlineData(CrashPoint.MoveAfterFile)]
    [InlineData(CrashPoint.MoveAfterOldMarker)]
    [InlineData(CrashPoint.MoveAfterSwitch)]
    [InlineData(CrashPoint.MoveAfterTargetUnmarked)]
    [InlineData(CrashPoint.MoveAfterDelete)]
    [InlineData(CrashPoint.MoveAfterCleanupKey)]
    public async Task A_move_stopped_after_any_step_is_finished_at_the_next_open(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var target = f.Src("target");
        f.Session.Crash = new CrashOnce(point);
        await using (var jobs = Jobs(f))
            await Assert.ThrowsAsync<SimulatedCrashException>(() => Move(f, jobs).RunAsync(target, new Progress<double>(), Ct));

        await f.ReopenAndRepairAsync(async fx =>
        {
            Assert.True(fx.Session.FilesRootAvailable);
            await using var jobs = Jobs(fx);
            await Move(fx, jobs).ResumePendingAsync(new Progress<double>(), Ct);
        });

        Assert.Equal(target, f.Session.Layout.FilesRoot);
        f.AssertConsistent();
        Assert.DoesNotContain("move", MarkOf(target)!.Replace("\"library\"", ""));
        Assert.Equal(0, f.Count("SELECT count(*) FROM settings WHERE key LIKE 'files_root_move%'"));
        // Stopped after the cleanup forgot the old root, its mark stays behind; nothing else does.
        if (point != CrashPoint.MoveAfterCleanupKey) Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(CrashPoint.MoveAfterPending)]
    [InlineData(CrashPoint.MoveAfterTargetMarker)]
    [InlineData(CrashPoint.MoveAfterTemp)]
    [InlineData(CrashPoint.MoveAfterFile)]
    [InlineData(CrashPoint.MoveAfterOldMarker)]
    public async Task A_move_stopped_before_the_switch_can_be_abandoned(string point)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mine = Snapshot(root);
        var target = f.Src("target");
        f.Session.Crash = new CrashOnce(point);
        await using var jobs = Jobs(f);
        var move = Move(f, jobs);
        await Assert.ThrowsAsync<SimulatedCrashException>(() => move.RunAsync(target, new Progress<double>(), Ct));

        var result = await move.AbandonPendingAsync(Ct);

        Assert.False(result.TargetNotOurs);
        Assert.Equal(0, result.KeptCount);
        Assert.Null(move.PendingTarget);
        Assert.Equal(mine, Snapshot(root));   // the move id is out of the mark again
        Assert.Empty(Snapshot(target));
    }

    [Fact]
    public async Task A_resume_starts_an_emptied_target_again_and_refuses_one_that_lost_its_mark()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await using var jobs = Jobs(f);
        var (move, target) = await InterruptedMoveAsync(f, jobs);
        File.Delete(Path.Combine(target, Marker));
        var there = Snapshot(target);

        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => move.ResumePendingAsync(new Progress<double>(), Ct));
        Assert.Equal(MoveFilesRoot.TargetNotOurs, e.Message);
        Assert.True((await move.AbandonPendingAsync(Ct)).TargetNotOurs);
        Assert.Equal(there, Snapshot(target));
        Assert.Equal(target, move.PendingTarget);

        Directory.Delete(target, recursive: true);

        Assert.Equal(MoveOutcome.Moved, (await move.ResumePendingAsync(new Progress<double>(), Ct)).Outcome);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Another_librarys_folder_is_refused_as_a_move_target()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 1);
        var target = f.Src("target");
        MarkForeign(target);
        await using var jobs = Jobs(f);

        var e = await Assert.ThrowsAsync<ArgumentException>(() => Move(f, jobs).RunAsync(target, new Progress<double>(), Ct));

        Assert.StartsWith(MoveFilesRoot.ForeignTarget, e.Message);
        Assert.Equal([Marker], Snapshot(target).Keys);
    }

    // ---- the verdict at open

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task Another_librarys_folder_is_never_taken_not_even_on_the_users_word(int files)
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, files);
        var root = f.Session.Layout.FilesRoot;
        MarkForeign(root);
        var there = Snapshot(root);

        await f.PointFilesRootAsync(root);

        Assert.False(f.Session.FilesRootAvailable);
        Assert.True(f.Session.FilesRootIsForeign);
        Assert.False(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask, useAnyway: true));
        Assert.Equal(there, Snapshot(root));
    }

    [Theory]
    [InlineData("junk")]
    [InlineData("{}")]
    [InlineData("big")]
    public async Task An_unreadable_mark_is_replaced_only_when_the_files_are_there(string content)
    {
        if (content == "big") content = new string(' ', 5000) + "{}";
        await using var f = await ElsewhereAsync();
        var ids = await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var path = Path.Combine(root, Marker);
        File.WriteAllText(path, content);

        await f.PointFilesRootAsync(root);

        Assert.True(f.Session.FilesRootAvailable);
        Assert.NotEqual(content, File.ReadAllText(path));

        File.WriteAllText(path, content);
        foreach (var file in Directory.GetFiles(root, "*.txt", SearchOption.AllDirectories)) File.Delete(file);
        await f.PointFilesRootAsync(root);

        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public async Task A_copy_of_the_library_database_keeps_the_id()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 1);
        var mark = MarkOf(f.Session.Layout.FilesRoot);
        var backup = f.Session.Backups.Create("test");

        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Pooling=False");
        c.Open();

        Assert.Contains(LibraryMarker.ReadId(c)!, mark);
    }

    // ---- a database with no library id (an older backup restored, an M1a library) and a marked folder

    private static async Task ForgetLibraryIdAsync(PipelineFixture f) =>
        await f.Session.Db.Writer.RunAsync((c, tx) => { SettingsRepository.Remove(c, tx, LibraryMarker.IdKey); return 0; }, Ct);

    private static string? LibraryId(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        return LibraryMarker.ReadId(c);
    }

    [Fact]
    public async Task A_database_without_an_id_takes_it_from_the_folder_that_shows_its_files()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mark = MarkOf(root);
        await ForgetLibraryIdAsync(f);

        await f.PointFilesRootAsync(root);

        Assert.True(f.Session.FilesRootAvailable);
        Assert.False(f.Session.DeletionsOff());
        Assert.Contains(LibraryId(f)!, mark);
        Assert.Equal(mark, MarkOf(root));
    }

    [Fact]
    public async Task A_database_without_an_id_takes_none_from_another_librarys_folder()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        Directory.Delete(root, recursive: true);
        Stranger(Path.Combine(root, "ab"), "theirs 1");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        MarkForeign(root);
        var there = Snapshot(root);
        await ForgetLibraryIdAsync(f);

        await f.PointFilesRootAsync(root);

        Assert.False(f.Session.FilesRootAvailable);
        Assert.True(f.Session.FilesRootIsForeign);
        Assert.True(f.Session.DeletionsOff());
        Assert.Null(LibraryId(f));
        Assert.False(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask, useAnyway: true));
        Assert.Null(LibraryId(f));
        Assert.Equal(there, Snapshot(root));
    }

    [Fact]
    public async Task A_database_without_an_id_takes_it_when_its_folder_comes_back()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mark = MarkOf(root);
        await ForgetLibraryIdAsync(f);
        var away = f.Src("unplugged");
        Directory.Move(root, away);
        await f.PointFilesRootAsync(root);
        Assert.False(f.Session.FilesRootAvailable);
        Assert.Null(LibraryId(f));

        Directory.Move(away, root);

        Assert.True(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask));
        Assert.Contains(LibraryId(f)!, mark);
    }

    [Fact]
    public async Task A_database_without_an_id_is_relocated_to_its_marked_folder()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 3);
        var root = f.Session.Layout.FilesRoot;
        var mark = MarkOf(root);
        await ForgetLibraryIdAsync(f);
        var moved = f.Src("moved");
        Directory.Move(root, moved);
        await f.PointFilesRootAsync(root);
        var report = await new RelocateFilesRoot(f.Session).RunAsync(moved, verifyAll: false, new Progress<double>(), Ct);

        Assert.Equal(RelocateResult.Switched, report.Result);
        Assert.Contains(LibraryId(f)!, mark);
        Assert.False(f.Session.DeletionsOff());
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
