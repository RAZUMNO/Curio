using Curio.Core.Files;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Sql;
using static Curio.Data.Tests.TrashTestHelpers;

namespace Curio.Data.Tests;

/// <summary>Deleting chosen files from the Trash for good.</summary>
public class TrashDeleteTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static TrashService Service(PipelineFixture f) => new(f.Session, f.NearMatch);

    private static async Task<long> ImportAsync(PipelineFixture f, string name, string text)
    {
        await File.WriteAllTextAsync(f.Src(name), text, Ct);
        return (await f.Import(f.Src(name))).FileId!.Value;
    }

    /// <summary>Files <c>0.txt</c>, <c>1.txt</c>, ... of different sizes, all in the Trash.</summary>
    private static async Task<long[]> TrashedAsync(PipelineFixture f, int count)
    {
        var ids = new long[count];
        for (var i = 0; i < count; i++)
        {
            ids[i] = await ImportAsync(f, $"{i}.txt", "file " + new string('x', i + 1));
            await Service(f).TrashAsync(ids[i]);
        }

        return ids;
    }

    private static void AssertKept(PipelineFixture f, long id)
    {
        var row = Row(f, id);
        Assert.Equal("trashed", row.Status);
        Assert.True(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task List_gives_only_trashed_files_with_their_sizes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trashed = await TrashedAsync(f, 2);
        var live = await ImportAsync(f, "live.txt", "live");
        var trash = Service(f);
        TrashedFile[] expected = [.. trashed.Select(id => new TrashedFile(id, 1000, new FileInfo(Trashed(f, Row(f, id))).Length))];

        Assert.Equal(expected, trash.List());
        Assert.Equal([expected[0]], trash.List([live, trashed[0], 999]));
        Assert.Empty(trash.List([]));
        // More ids than SQLite takes parameters.
        Assert.Equal(expected, trash.List([.. Enumerable.Range(1, 40_000).Select(i => (long)i)]));
    }

    [Fact]
    public async Task Delete_removes_only_the_given_files()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 3);
        var rows = ids.Select(id => Row(f, id)).ToArray();
        foreach (var id in ids) await f.Session.Thumbs.PutAsync(id, ThumbKind.T768, new EncodedThumb([1, 2], 1, 1), "k");
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List([ids[0], ids[1]]), Ct);

        Assert.Equal([ids[0], ids[1]], result.Deleted);
        Assert.Empty(result.Missing);
        Assert.Equal((0, rows[0].Size + rows[1].Size), (result.Left, result.FreedBytes));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.False(File.Exists(Trashed(f, rows[0])));
        Assert.False(File.Exists(Trashed(f, rows[1])));
        Assert.Null(f.Session.Thumbs.Get(ids[0], ThumbKind.T768));
        Assert.Null(f.Session.Thumbs.Get(ids[1], ThumbKind.T768));
        Assert.NotNull(f.Session.Thumbs.Get(ids[2], ThumbKind.T768));
        AssertKept(f, ids[2]);
        Assert.Equal(4, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted' AND file_id IS NULL"));   // sha256 and md5 of both
        f.AssertConsistent();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Remember_deleted_files_counts_here_too(bool remember)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = remember });
        await TrashedAsync(f, 1);
        var trash = Service(f);

        await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal(2, f.Count($"SELECT count(*) FROM known_hashes WHERE status='deleted' AND do_not_reimport={(remember ? 1 : 0)}"));
        var again = await f.Import(f.Src("0.txt"));
        Assert.Equal(remember ? ImportOutcomeKind.HeldForReview : ImportOutcomeKind.Imported, again.Kind);
    }

    [Fact]
    public async Task Restored_or_trashed_again_meanwhile_stays()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 2);
        var trash = Service(f);
        var asked = trash.List();
        await trash.RestoreAsync(ids[0]);
        await trash.RestoreAsync(ids[1]);
        f.Clock.NowMs += 1;
        await trash.TrashAsync(ids[1]);

        var result = await trash.DeleteAsync(asked, Ct);

        Assert.Empty(result.Deleted);
        Assert.Empty(result.Missing);
        Assert.Equal((0, 0L), (result.Left, result.FreedBytes));
        Assert.True(File.Exists(Stored(f, Row(f, ids[0]))));
        AssertKept(f, ids[1]);
        f.AssertConsistent();
    }

    [Fact]
    public async Task Delete_without_the_files_folder_changes_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await TrashedAsync(f, 2);
        var trash = Service(f);
        var asked = trash.List();
        var root = f.Session.Layout.FilesRoot;
        Directory.Move(root, root + ".away");

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync(asked, Ct));
        // And again, now that the session knows the folder is gone.
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync(asked, Ct));
        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync([], Ct));

        Assert.Equal(2, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
    }

    [Fact]
    public async Task A_folder_that_goes_while_its_files_are_looked_for_loses_no_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await TrashedAsync(f, 2);
        var root = f.Session.Layout.FilesRoot;
        var trash = new TrashService(f.Session, f.NearMatch) { AfterFileChecksForTests = () => Directory.Move(root, root + ".away") };

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync(trash.List(), Ct));

        Assert.Equal(2, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
    }

    [Fact]
    public async Task A_folder_that_is_not_the_librarys_has_nothing_moved()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 5);
        var stored = Stored(f, Row(f, ids[0]));
        var trash = Service(f);
        var asked = trash.List();
        var root = f.Session.Layout.FilesRoot;
        Directory.Move(root, root + ".away");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        await File.WriteAllTextAsync(stored, "file x", Ct);   // the first file's bytes, in another folder

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync(asked, Ct));

        Assert.True(File.Exists(stored));
        Assert.Equal(5, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));
    }

    [Fact]
    public async Task A_missing_stored_copy_is_kept_when_the_folder_shows_no_file_of_ours()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        File.Delete(Trashed(f, Row(f, ids[0])));
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Empty(result.Deleted);
        Assert.Equal(ids, result.Missing);
        Assert.Equal((0, 0L), (result.Left, result.FreedBytes));
        Assert.Equal("trashed", Row(f, ids[0]).Status);
    }

    [Fact]
    public async Task A_missing_stored_copy_is_forgotten_when_the_folder_shows_a_file_of_ours()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        await ImportAsync(f, "live.txt", "live");
        File.Delete(Trashed(f, Row(f, ids[0])));
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal(ids, result.Deleted);
        Assert.Empty(result.Missing);
        Assert.Equal((0, 0L), (result.Left, result.FreedBytes));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task A_locked_file_is_reported_as_left()
    {
        string? locked = null;
        await using var f = await PipelineFixture.CreateAsync(files: new DeleteHookStore(p =>
        {
            if (p == locked) throw new IOException("in use");
        }));
        var ids = await TrashedAsync(f, 2);
        var rows = ids.Select(id => Row(f, id)).ToArray();
        locked = Trashed(f, rows[0]);
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal(ids, result.Deleted);
        Assert.Equal((1, rows[1].Size), (result.Left, result.FreedBytes));
        Assert.True(File.Exists(locked));
        var leftover = locked;
        locked = null;
        await f.ReopenAndRepairAsync();
        Assert.False(File.Exists(leftover));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Delete_is_refused_while_a_restore_is_pending()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        var trash = Service(f);
        var asked = trash.List();
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Put(c, tx, SettingsRepository.RestoredAtKey, "1");
            return 0;
        }, Ct);

        Assert.Throws<RestorePendingException>(() => trash.List());   // nothing to ask about
        await Assert.ThrowsAsync<RestorePendingException>(() => trash.DeleteAsync(asked, Ct));

        AssertKept(f, ids[0]);
    }

    [Fact]
    public async Task Busy_library_refuses_delete()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        var trash = Service(f);
        var asked = trash.List();

        using (await f.Session.Maintenance.EnterExclusiveAsync(Ct))
            await Assert.ThrowsAsync<LibraryBusyException>(() => trash.DeleteAsync(asked, Ct));

        AssertKept(f, ids[0]);
    }

    [Fact]
    public async Task Cancelled_before_the_commit_deletes_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var trash = new TrashService(f.Session, f.NearMatch) { AfterFileChecksForTests = cts.Cancel };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => trash.DeleteAsync(trash.List(), cts.Token));

        AssertKept(f, ids[0]);
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='deleted'"));
    }

    [Fact]
    public async Task Files_on_a_drive_that_goes_after_the_commit_are_reported_as_left()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 2);
        var trash = Service(f);
        var root = f.Session.Layout.FilesRoot;
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () => Directory.Move(root, root + ".away"));

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal(ids, result.Deleted);
        Assert.Equal((2, 0L), (result.Left, result.FreedBytes));
    }

    [Fact]
    public async Task Bytes_imported_anew_meanwhile_are_neither_freed_nor_left()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await f.Session.SaveSettingsAsync(f.Session.Settings with { RememberDeleted = false });
        var ids = await TrashedAsync(f, 1);
        var row = Row(f, ids[0]);
        var trash = Service(f);
        ImportOutcome? back = null;
        f.Session.Crash = new HookAt(CrashPoint.PurgeAfterCommit, () => back = f.Import(f.Src("0.txt")).GetAwaiter().GetResult());

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal(ids, result.Deleted);
        Assert.Equal((0, 0L), (result.Left, result.FreedBytes));
        Assert.Equal(ImportOutcomeKind.Imported, back?.Kind);
        Assert.Equal("inbox", Row(f, back!.FileId!.Value).Status);
        Assert.True(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
    }

    [Fact]
    public async Task A_file_given_twice_is_counted_once()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        var size = Row(f, ids[0]).Size;
        var trash = Service(f);
        var asked = trash.List();

        var result = await trash.DeleteAsync([.. asked, .. asked], Ct);

        Assert.Equal(ids, result.Deleted);
        Assert.Equal((0, size), (result.Left, result.FreedBytes));
    }

    /// <summary>A store whose files at <paramref name="locked"/> paths cannot be moved, as with a video open in a player.</summary>
    private static MoveFaultStore Locking(HashSet<string> locked) =>
        new((from, _) => locked.Contains(from) ? new IOException("in use") : null);

    /// <summary>The file is trashed while locked: the row says so, its bytes stay in the store.</summary>
    private static async Task<long> TrashedWhileLockedAsync(PipelineFixture f, HashSet<string> locked, string name)
    {
        var id = await ImportAsync(f, name, "file " + name);
        locked.Add(Stored(f, Row(f, id)));
        await Assert.ThrowsAsync<IOException>(() => Service(f).TrashAsync(id));
        Assert.Equal("trashed", Row(f, id).Status);
        return id;
    }

    [Fact]
    public async Task A_file_locked_since_the_Del_stays_in_the_Trash_until_it_is_let_go()
    {
        HashSet<string> locked = [];
        await using var f = await PipelineFixture.CreateAsync(files: Locking(locked));
        var id = await TrashedWhileLockedAsync(f, locked, "a.txt");
        var row = Row(f, id);
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal([id], result.InUse);
        Assert.Empty(result.Deleted);
        Assert.Empty(result.Missing);
        Assert.Equal((0, 0L), (result.Left, result.FreedBytes));
        Assert.Equal("trashed", Row(f, id).Status);
        Assert.True(File.Exists(Stored(f, row)));
        await new LibraryCheck(f.Session, f.Pipeline).CheckShardAsync(Convert.ToByte(LibraryLayout.Shard(row.Sha256), 16), Ct);
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));

        locked.Clear();
        var again = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal([id], again.Deleted);
        Assert.Empty(again.InUse);
        Assert.Equal((0, row.Size), (again.Left, again.FreedBytes));
        Assert.False(File.Exists(Stored(f, row)));
        Assert.False(File.Exists(Trashed(f, row)));
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_locked_file_does_not_keep_the_free_one()
    {
        HashSet<string> locked = [];
        await using var f = await PipelineFixture.CreateAsync(files: Locking(locked));
        var held = await TrashedWhileLockedAsync(f, locked, "held.txt");
        var free = (await TrashedAsync(f, 1))[0];
        var trash = Service(f);

        var result = await trash.DeleteAsync(trash.List(), Ct);

        Assert.Equal([free], result.Deleted);
        Assert.Equal([held], result.InUse);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
    }

    [Fact]
    public async Task A_restored_file_that_is_locked_is_in_no_list()
    {
        HashSet<string> locked = [];
        await using var f = await PipelineFixture.CreateAsync(files: Locking(locked));
        var id = await TrashedWhileLockedAsync(f, locked, "a.txt");
        var trash = Service(f);
        var asked = trash.List();
        await trash.RestoreAsync(id);

        var result = await trash.DeleteAsync(asked, Ct);

        Assert.Empty(result.Deleted);
        Assert.Empty(result.Missing);
        Assert.Empty(result.InUse);
    }

    [Fact]
    public async Task A_folder_that_goes_while_a_file_is_taken_out_of_the_store_is_not_told_as_in_use()
    {
        string? root = null;
        string? stored = null;
        await using var f = await PipelineFixture.CreateAsync(files: new MoveFaultStore((from, _) =>
        {
            if (from != stored) return null;
            if (root is not null) Directory.Move(root, root + ".away");
            return new IOException("gone");
        }));
        var id = await ImportAsync(f, "a.txt", "a");
        stored = Stored(f, Row(f, id));
        var trash = Service(f);
        await Assert.ThrowsAsync<IOException>(() => trash.TrashAsync(id));
        root = f.Session.Layout.FilesRoot;

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => trash.DeleteAsync(trash.List(), Ct));

        Assert.Equal("trashed", Row(f, id).Status);
    }

    [Fact]
    public async Task Cancelled_with_a_locked_file_deletes_nothing()
    {
        HashSet<string> locked = [];
        await using var f = await PipelineFixture.CreateAsync(files: Locking(locked));
        var id = await TrashedWhileLockedAsync(f, locked, "a.txt");
        var trash = Service(f);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => trash.DeleteAsync(trash.List(), cts.Token));

        Assert.Equal("trashed", Row(f, id).Status);
    }

    [Fact]
    public async Task A_crash_after_the_commit_is_finished_by_the_check()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = await TrashedAsync(f, 1);
        var path = Trashed(f, Row(f, ids[0]));
        var trash = Service(f);
        f.Session.Crash = new CrashAt(CrashPoint.PurgeAfterCommit);

        await Assert.ThrowsAsync<SimulatedCrashException>(() => trash.DeleteAsync(trash.List(), Ct));

        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.True(File.Exists(path));
        await f.ReopenAndRepairAsync();
        Assert.False(File.Exists(path));
        f.AssertConsistent();
    }
}
