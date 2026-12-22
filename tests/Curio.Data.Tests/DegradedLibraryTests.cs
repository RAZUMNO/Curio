using Curio.Core.Files;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Opening a library whose files root cannot be reached (ts-ahp.15): nothing that needs the files acts.</summary>
public class DegradedLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Away(PipelineFixture f) => Path.Combine(Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!, "unplugged");

    /// <summary>Two stored files, one trashed, one held in review; the files folder then "unplugged" and the library opened again.</summary>
    private static async Task<(PipelineFixture F, long Plain, long Trashed, string Root)> UnpluggedAsync(bool leaveEmptyFolder = false)
    {
        var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "trashed", Ct);
        var plain = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trashed = (await f.Import(f.Src("b.txt"))).FileId!.Value;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);
        var root = f.Session.Layout.FilesRoot;
        Directory.Move(root, Away(f));
        if (leaveEmptyFolder) Directory.CreateDirectory(root);
        await ReopenAsync(f);
        return (f, plain, trashed, root);
    }

    private static Task ReopenAsync(PipelineFixture f) => f.PointFilesRootAsync(f.Session.Layout.FilesRoot);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Opens_degraded_when_files_root_unreachable(bool emptyFolder)
    {
        var (f, _, _, _) = await UnpluggedAsync(emptyFolder);
        await using var _f = f;
        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task Does_not_create_folders_in_degraded_mode()
    {
        var (f, _, _, root) = await UnpluggedAsync();
        await using var _f = f;
        Assert.False(Directory.Exists(root));
        Assert.False(await f.Session.AttachFilesRootAsync(() => Task.CompletedTask));
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task A_new_empty_root_with_its_own_folders_is_not_taken_for_the_librarys()
    {
        var (f, _, _, root) = await UnpluggedAsync();
        await using var _f = f;
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));

        await ReopenAsync(f);

        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task Another_librarys_root_is_not_taken_for_this_ones()
    {
        var (f, _, _, root) = await UnpluggedAsync();
        await using var _f = f;
        await using var other = await PipelineFixture.CreateAsync();
        for (var i = 0; i < 5; i++)
        {
            await File.WriteAllTextAsync(other.Src($"{i}.txt"), "other " + i, Ct);
            await other.Import(other.Src($"{i}.txt"));
        }

        var theirs = other.Session.Layout.FilesRoot;
        await other.CloseAsync();
        Directory.Move(theirs, root);

        await ReopenAsync(f);

        Assert.False(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task A_file_deleted_outside_the_app_does_not_make_the_root_unavailable()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "plain", Ct);
        await f.Import(f.Src("a.txt"));
        foreach (var file in Directory.GetFiles(f.Session.Layout.FilesRoot, "*", SearchOption.AllDirectories)) File.Delete(file);

        await ReopenAsync(f);

        Assert.True(f.Session.FilesRootAvailable);
    }

    private static async Task<PipelineFixture> ManyAsync(int count)
    {
        var f = await PipelineFixture.CreateAsync();
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), "many " + i, Ct);
            await f.Import(f.Src($"{i}.txt"));
        }

        return f;
    }

    // The folder structure without the files (a half-restored drive): every file would look missing.
    [Fact]
    public async Task A_folder_skeleton_without_the_files_is_not_taken_for_the_librarys()
    {
        await using var f = await ManyAsync(8);
        foreach (var file in Directory.GetFiles(f.Session.Layout.FilesRoot, "*", SearchOption.AllDirectories)) File.Delete(file);

        await ReopenAsync(f);

        Assert.False(f.Session.FilesRootAvailable);
    }

    // Another library on the same drive letter can hold one of the same pictures.
    [Fact]
    public async Task One_shared_file_does_not_make_a_folder_the_librarys()
    {
        await using var f = await ManyAsync(20);
        var files = Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories);
        foreach (var file in files[1..]) File.Delete(file);
        f.ForgetMarker();   // a marked folder needs no sample

        await ReopenAsync(f);

        Assert.False(f.Session.FilesRootAvailable);
    }

    // Start-up repair has to run before anything may use the returned folder.
    [Fact]
    public async Task Staging_repair_runs_while_the_folder_is_attached()
    {
        var (f, _, _, root) = await UnpluggedAsync();
        await using var _f = f;
        Directory.Move(Away(f), root);
        var temp = f.Session.Layout.StagingTempPath(Guid.NewGuid());
        await File.WriteAllTextAsync(temp, "half a copy", Ct);
        var repaired = 0;

        Assert.True(await f.Session.AttachFilesRootAsync(async () =>
            repaired = (await new LibraryCheck(f.Session, f.Pipeline).RepairStagingAsync()).Deleted));

        Assert.Equal(1, repaired);
        Assert.False(File.Exists(temp));
    }

    [Fact]
    public async Task Attach_brings_the_library_back_when_the_files_are_there_again()
    {
        var (f, _, _, root) = await UnpluggedAsync();
        await using var _f = f;
        Directory.Move(Away(f), root);
        var ranBefore = false;

        Assert.True(await f.Session.AttachFilesRootAsync(() =>
        {
            ranBefore = !f.Session.FilesRootAvailable;
            return Task.CompletedTask;
        }));

        Assert.True(ranBefore);
        Assert.True(f.Session.FilesRootAvailable);
    }

    [Fact]
    public async Task Nothing_that_needs_the_files_acts_while_degraded()
    {
        var (f, plain, trashed, root) = await UnpluggedAsync(leaveEmptyFolder: true);
        await using var _f = f;
        f.Clock.NowMs += 400L * 24 * 3600 * 1000;   // the trashed file is due for the purge
        var trash = new TrashService(f.Session, f.NearMatch);
        var check = new LibraryCheck(f.Session, f.Pipeline);
        var before = f.Count("SELECT count(*) FROM files") + f.Count("SELECT count(*) FROM known_hashes");

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.TrashAsync(plain));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.RestoreAsync(trashed));
        Assert.Equal(0, await trash.PurgeAsync(Ct));
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(Ct);
        await check.CheckShardAsync(0, Ct);
        await check.CheckTrashAsync(Ct);
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => check.VerifyAllAsync(new Progress<double>(), Ct));
        var actions = new ImportReviewActions(f.Session, f.NearMatch);
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => actions.ImportAnywayAsync(1));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => actions.RestoreFromTrashAsync(1));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => actions.SkipAsync(1));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => actions.DiscardAsync(1));
        await File.WriteAllTextAsync(f.Src("new.txt"), "new", Ct);
        var pause = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("new.txt")));
        Assert.Equal(LibrarySession.FilesRootUnavailableReason, pause.Reason);
        await using var jobs = new JobScheduler(new JobStore(f.Session.Db, f.Session.Clock), 1);
        var move = new MoveFilesRoot(f.Session, jobs, new NoSyncDetector(), new FakeFreeSpace());
        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            move.RunAsync(Away(f) + "-target", new Progress<double>(), Ct));
        Assert.Equal(MoveFilesRoot.UnreachableRoot, refused.Message);

        Assert.Equal(before, f.Count("SELECT count(*) FROM files") + f.Count("SELECT count(*) FROM known_hashes"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM findings"));
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    private sealed class NoSyncDetector : ISyncFolderDetector
    {
        public SyncFolderHit? Detect(string path) => null;
    }
}
