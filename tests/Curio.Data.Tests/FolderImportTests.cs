using System.Security.Cryptography;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Folders;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Imaging;

namespace Curio.Data.Tests;

public class FolderImportTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class At(string where, Action act) : ICrashPoints
    {
        public void Hit(string point)
        {
            if (point == where) act();
        }
    }

    private static FolderTarget To(params string[] path) => new(null, path);

    private static Task<ImportOutcome> Import(PipelineFixture f, string name, FolderTarget? folder, bool deleteOriginal = false) =>
        f.Pipeline.ImportAsync(new ImportRequest(f.Src(name), name, deleteOriginal, folder), Ct);

    private static async Task<long> Text(PipelineFixture f, string name, string content, FolderTarget? folder = null)
    {
        await File.WriteAllTextAsync(f.Src(name), content, Ct);
        var o = await Import(f, name, folder);
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        return o.FileId!.Value;
    }

    /// <summary>Every folder as "a/b", with the ids of the files in it.</summary>
    private static string[] Folders(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        using var cmd = c.Cmd("""
            WITH RECURSIVE t(id, path) AS (
              SELECT id, name FROM folders WHERE parent_id IS NULL
              UNION ALL SELECT f.id, t.path || '/' || f.name FROM folders f JOIN t ON f.parent_id = t.id)
            SELECT path || ':' || ifnull((SELECT group_concat(file_id) FROM
                   (SELECT file_id FROM folder_files WHERE folder_id = t.id ORDER BY file_id)), '')
              FROM t ORDER BY path
            """);
        using var r = cmd.ExecuteReader();
        var lines = new List<string>();
        while (r.Read()) lines.Add(r.GetString(0));
        return [.. lines];
    }

    private static ReviewItem Held(PipelineFixture f)
    {
        using var c = f.Session.Db.OpenReader();
        return Assert.Single(ImportReviewRepository.List(c));
    }

    private static void Sql(PipelineFixture f, string sql, params (string Name, object? Value)[] values) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx);
            foreach (var (name, value) in values) cmd.P(name, value);
            return cmd.ExecuteNonQuery();
        }, Ct).GetAwaiter().GetResult();

    [Fact]
    public async Task Old_payloads_still_import()
    {
        var old = JsonSerializer.Deserialize("""{"SourcePath":"x","ArrivalName":"a.txt","DeleteOriginal":false}""", JobJson.Default.ImportJobPayload)!;
        Assert.Null(old.Folder);
        var with = new ImportJobPayload("x", "a.txt", false, new FolderTarget(7, ["Cats", "Kittens"]));
        Assert.Equal(with, JsonSerializer.Deserialize(JsonSerializer.Serialize(with, JobJson.Default.ImportJobPayload), JobJson.Default.ImportJobPayload));

        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "a", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "b", Ct);
        async Task<string> Run(string payload) => (await f.Pipeline.AsJobHandler()(
            new JobRecord(1, ImportPipeline.JobType, payload, JobState.Running, null, 0, 1, null, null), null!, Ct))!;

        var src = JsonSerializer.Serialize(f.Src("a.txt"), JobJson.Default.String);
        Assert.Contains("Imported", await Run($$"""{"SourcePath":{{src}},"ArrivalName":"a.txt","DeleteOriginal":false}"""), StringComparison.Ordinal);
        Assert.Empty(Folders(f));
        await Run(JsonSerializer.Serialize(new ImportJobPayload(f.Src("b.txt"), "b.txt", false, To("Cats")), JobJson.Default.ImportJobPayload));
        Assert.Equal(["Cats:2"], Folders(f));
    }

    [Theory]
    [InlineData("imported", ImportOutcomeKind.Imported)]
    [InlineData("same bytes", ImportOutcomeKind.AlreadyInLibrary)]
    [InlineData("same pixels", ImportOutcomeKind.SamePixels)]
    [InlineData("known same pixels", ImportOutcomeKind.SamePixels)]
    [InlineData("replaced", ImportOutcomeKind.OriginalExists)]
    [InlineData("restored meanwhile", ImportOutcomeKind.AlreadyInLibrary)]
    public async Task Every_outcome_places_the_file(string how, ImportOutcomeKind kind)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 1);
        img.WriteToFile(f.Src("a.png"));
        img.Pngsave(f.Src("b.png"), compression: 1);
        long stored = 0;
        var source = "a.png";
        if (how != "imported") stored = (await f.Import(f.Src("a.png"))).FileId!.Value;
        if (how == "same pixels") source = "b.png";
        if (how == "known same pixels")
        {
            source = "b.png";
            await f.Import(f.Src("b.png"));
        }

        if (how == "replaced")
        {
            await File.WriteAllTextAsync(f.Src("old.txt"), "old", Ct);
            var old = (await f.Import(f.Src("old.txt"))).FileId!.Value;
            Sql(f, "UPDATE known_hashes SET status='replaced', file_id=NULL, replaced_by_file_id=$by WHERE file_id=$id AND algo='sha256'", ("$by", stored), ("$id", old));
            source = "old.txt";
        }

        if (how == "restored meanwhile")
        {
            // Trashed between the look and the commit of the live match, restored again before the newcomer would be held.
            var trash = new TrashService(f.Session, f.NearMatch);
            f.Session.Crash = new At(CrashPoint.ImportBeforeMatchCommit, () => trash.TrashAsync(stored).GetAwaiter().GetResult());
            f.Analyzer.After = async (_, a, _) =>
            {
                await trash.RestoreAsync(stored);
                return a;
            };
        }

        f.FolderNews.Clear();
        var o = await Import(f, source, To("Cats", "Kittens"));

        Assert.Equal(kind, o.Kind);
        var id = how == "imported" ? o.FileId!.Value : stored;
        Assert.Equal(["Cats:", $"Cats/Kittens:{id}"], Folders(f));
        var (tree, folders) = Assert.Single(f.FolderNews);
        Assert.True(tree);
        Assert.Equal([2L], folders);
    }

    [Fact]
    public async Task A_replaced_original_whose_replacement_is_gone_makes_no_folder()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var old = await Text(f, "old.txt", "old");
        var by = await Text(f, "new.txt", "new");
        Sql(f, "UPDATE known_hashes SET status='replaced', file_id=NULL, replaced_by_file_id=$by WHERE file_id=$id AND algo='sha256'", ("$by", by), ("$id", old));
        await new TrashService(f.Session, f.NearMatch).TrashAsync(by);

        Assert.Equal(ImportOutcomeKind.OriginalExists, (await Import(f, "old.txt", To("Cats"))).Kind);

        Assert.Empty(Folders(f));
        Assert.Empty(f.FolderNews);
    }

    [Fact]
    public async Task Skipped_and_failed_files_leave_no_folder()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await Text(f, "a.txt", "a");
        Sql(f, "UPDATE known_hashes SET status='ignored', file_id=NULL WHERE file_id=$id AND algo='sha256'", ("$id", id));
        Assert.Equal(ImportOutcomeKind.Skipped, (await Import(f, "a.txt", To("Cats"))).Kind);
        Assert.Equal(ImportOutcomeKind.Failed, (await Import(f, "missing.txt", To("Cats"))).Kind);

        Assert.Empty(Folders(f));
        Assert.Empty(f.FolderNews);
    }

    [Fact]
    public async Task A_failed_item_takes_its_folder_with_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        Sql(f, "CREATE TRIGGER no_bad BEFORE INSERT ON folder_files WHEN (SELECT name FROM folders WHERE id=NEW.folder_id)='Bad' BEGIN SELECT RAISE(ABORT, 'no'); END");
        await File.WriteAllTextAsync(f.Src("a.txt"), "a", Ct);
        await File.WriteAllTextAsync(f.Src("b.txt"), "b", Ct);
        await File.WriteAllTextAsync(f.Src("c.txt"), "c", Ct);

        var all = await Task.WhenAll(Import(f, "a.txt", To("Good")), Import(f, "b.txt", To("Bad", "Deeper")), Import(f, "c.txt", To("Bad")));

        Assert.Equal([ImportOutcomeKind.Imported, ImportOutcomeKind.Imported, ImportOutcomeKind.Failed], all.Select(o => o.Kind));
        Assert.Equal([$"Bad:", $"Bad/Deeper:{all[1].FileId}", $"Good:{all[0].FileId}"], Folders(f));
    }

    [Fact]
    public async Task Held_files_remember_every_place()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);

        Assert.Equal(ImportOutcomeKind.HeldForReview, (await Import(f, "small.jpg", To("A"))).Kind);
        Assert.Equal([To("A")], Held(f).FolderTargets);
        foreach (var target in new[] { To("B", "C"), To("A"), null, To("B", "C") })
            Assert.Equal("already_held", (await Import(f, "small.jpg", target)).Reason);

        Assert.Equal([To("A"), To("B", "C")], Held(f).FolderTargets);
        Assert.Empty(Folders(f));
        Assert.Empty(f.FolderNews);
    }

    [Fact]
    public async Task A_hold_that_ends_while_the_same_bytes_arrive_still_places_them()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        await f.Import(f.Src("small.jpg"));
        var item = Held(f);

        // The writer is held while the import reads the hold; the same turn then ends it as Import anyway does.
        using var release = new ManualResetEventSlim();
        long id = 0;
        var anyway = f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            release.Wait(TimeSpan.FromSeconds(60), Ct);
            id = ImportPipeline.CommitNew(c, tx, item.File, item.ArrivalName, 1);
            ImportReviewRepository.Delete(c, tx, item.Id);
            return 0;
        }, Ct);
        var import = Import(f, "small.jpg", To("Late"));
        while (f.Pipeline.PendingCommits == 0 && !import.IsCompleted) await Task.Delay(5, Ct);
        release.Set();
        await anyway;

        var o = await import;
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, id), (o.Kind, o.FileId));
        Assert.Equal([$"Late:{id}"], Folders(f));
    }

    [Theory]
    [InlineData("near_match", false)]
    [InlineData("near_match", true)]
    [InlineData("in_trash", true)]
    public async Task The_original_stays_when_its_hold_ends_while_the_same_bytes_arrive(string kind, bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await HoldAsync(f, kind);
        Sql(f, "UPDATE import_review SET folder_target=NULL");
        var source = f.Src(kind == "near_match" ? "small.jpg" : "orig.png");
        var item = Held(f);
        var actions = new ImportReviewActions(f.Session, f.NearMatch);

        // The writer is held while the import reads the hold, with the end of the hold queued ahead of the import's commit.
        using var release = new ManualResetEventSlim();
        var blocker = f.Session.Db.Writer.RunAsync((_, _) => release.Wait(TimeSpan.FromSeconds(60), Ct), Ct);
        var end = discard ? actions.DiscardAsync(item.Id) : actions.SkipAsync(item.Id);
        var import = Import(f, Path.GetFileName(source), To("Late"), deleteOriginal: true);
        while (f.Pipeline.PendingCommits == 0 && !import.IsCompleted) await Task.Delay(5, Ct);
        release.Set();
        await blocker;
        await end;
        var o = await import;

        Assert.Empty(f.Bin.Recycled);
        Assert.True(File.Exists(source));
        Assert.Empty(Folders(f));
        Assert.Equal((ImportOutcomeKind.Skipped, "hold_gone"), (o.Kind, o.Reason));
        Assert.Equal(kind == "in_trash" ? OriginalAction.KeptLibraryCopyInTrash : OriginalAction.KeptLibraryCopyMissing, o.Original);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_hold_that_ends_before_the_original_would_go_keeps_it(bool repeat, bool discard)
    {
        PipelineFixture f = null!;
        string? source = null;
        var armed = false;
        var looks = 0;
        var endAt = 1;
        var files = new StatHookStore(path =>
        {
            if (path != source) return;
            looks++;
            if (!armed || looks < endAt) return;
            using (var c = f.Session.Db.OpenReader())
                if (ImportReviewRepository.List(c).Count == 0) return;
            armed = false;
            var actions = new ImportReviewActions(f.Session, f.NearMatch);
            var id = Held(f).Id;
            (discard ? actions.DiscardAsync(id) : actions.SkipAsync(id)).GetAwaiter().GetResult();
        });
        await using var fixture = f = await PipelineFixture.CreateAsync(files: files);
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        source = f.Src("small.jpg");
        if (repeat)
        {
            // A repeat's row is there from the start. It looks at its source once more when the original is to go.
            await f.Import(source);
            looks = 0;
            await f.Import(source);
            (looks, endAt) = (0, looks + 1);
        }

        armed = true;

        var o = await Import(f, "small.jpg", null, deleteOriginal: true);

        Assert.False(armed);   // the hold did end inside the window
        Assert.Empty(f.Bin.Recycled);
        Assert.True(File.Exists(source));
        Assert.Equal((ImportOutcomeKind.HeldForReview, OriginalAction.KeptLibraryCopyMissing), (o.Kind, o.Original));
    }

    [Theory]
    [InlineData("near_match")]
    [InlineData("previously_deleted")]
    [InlineData("in_trash")]
    public async Task Anyway_and_restore_apply_the_places(string kind)
    {
        foreach (var restore in kind == "in_trash" ? new[] { false, true } : [false])
        {
            await using var f = await PipelineFixture.CreateAsync();
            await HoldAsync(f, kind);
            var item = Held(f);
            Assert.Equal((kind, 2), (item.Kind, item.FolderTargets.Count));
            var told = new List<(bool Tree, long[] Folders)>();
            var actions = new ImportReviewActions(f.Session, f.NearMatch) { FoldersCommitted = (t, ids) => told.Add((t, [.. ids.Order()])) };

            var o = restore ? await actions.RestoreFromTrashAsync(item.Id) : await actions.ImportAnywayAsync(item.Id);

            Assert.Equal([$"A:{o.FileId}", "B:", $"B/C:{o.FileId}"], Folders(f));
            var (tree, folders) = Assert.Single(told);
            Assert.True(tree);
            Assert.Equal([1L, 3L], folders);
        }
    }

    [Fact]
    public async Task Anyway_of_bytes_stored_meanwhile_places_the_stored_file()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await HoldAsync(f, "near_match");
        var item = Held(f);
        var id = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, item.File, "other", 1), Ct);

        var o = await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, id), (o.Kind, o.FileId));
        Assert.Equal([$"A:{id}", "B:", $"B/C:{id}"], Folders(f));
    }

    [Theory]
    [InlineData("near_match", false)]
    [InlineData("previously_deleted", false)]
    [InlineData("in_trash", false)]
    [InlineData("in_trash", true)]
    public async Task Skip_and_discard_drop_them(string kind, bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await HoldAsync(f, kind);
        var actions = new ImportReviewActions(f.Session, f.NearMatch) { FoldersCommitted = (_, _) => Assert.Fail("nothing was placed") };

        if (discard) await actions.DiscardAsync(Held(f).Id);
        else await actions.SkipAsync(Held(f).Id);

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(Folders(f));
    }

    /// <summary>A hold of this kind, for folder A and, on a second arrival, B/C.</summary>
    private static async Task HoldAsync(PipelineFixture f, string kind)
    {
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        var name = "orig.png";
        if (kind == "near_match")
        {
            await f.Import(f.Src("orig.png"));
            using var half = img.Resize(0.5);
            half.Jpegsave(f.Src("small.jpg"), q: 75);
            name = "small.jpg";
        }
        else if (kind == "previously_deleted")
        {
            var sha = SHA256.HashData(await File.ReadAllBytesAsync(f.Src("orig.png"), Ct));
            await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha, KnownHashStatus.Deleted, null, null, null, true), 1);
                return 0;
            }, Ct);
        }
        else
        {
            var id = (await f.Import(f.Src("orig.png"))).FileId!.Value;
            await new TrashService(f.Session, f.NearMatch).TrashAsync(id);
        }

        var o = await Import(f, name, To("A"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, kind), (o.Kind, o.Reason));
        await Import(f, name, To("B", "C"));
    }

    [Fact]
    public async Task Unreadable_places_count_as_none()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await HoldAsync(f, "near_match");
        foreach (var bad in new[] { "{", """[{"ParentFolderId":null,"Path":[]}]""", """[{"ParentFolderId":1,"Path":[null]}]""", "[null]", "null" })
        {
            Sql(f, "UPDATE import_review SET folder_target=$t", ("$t", bad));
            Assert.Empty(Held(f).FolderTargets);
        }

        Sql(f, "UPDATE import_review SET folder_target='{'");
        await Import(f, "small.jpg", To("D"));
        Assert.Equal([To("D")], Held(f).FolderTargets);
    }

    [Fact]
    public async Task Deleted_parent_goes_to_the_top()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var parent = FolderSeed.Folder(f.Session.Db, "Gone");
        Sql(f, "DELETE FROM folders WHERE id=$id", ("$id", parent));

        var a = await Text(f, "a.txt", "a", new FolderTarget(parent, ["Cats"]));
        var b = await Text(f, "b.txt", "b", new FolderTarget(parent, []));

        Assert.Equal([$"Cats:{a}"], Folders(f));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={b}"));
        Assert.Single(f.FolderNews);
    }

    [Fact]
    public async Task News_comes_after_the_commit_and_is_coalesced()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var windows = new List<TaskCompletionSource>();
        f.Pipeline.FolderNewsDelay = (span, _) =>
        {
            Assert.Equal(TimeSpan.FromMilliseconds(250), span);
            lock (windows)
            {
                windows.Add(new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
                return windows[^1].Task;
            }
        };
        async Task Until(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(60);
            while (!done() && DateTime.UtcNow < until) await Task.Delay(5, Ct);
            Assert.True(done());
        }

        await Text(f, "a.txt", "a", To("A"));
        Assert.Single(f.FolderNews);                 // the first at once
        await Text(f, "b.txt", "b", To("B"));
        await Text(f, "c.txt", "c", To("A"));
        Assert.Single(f.FolderNews);                 // the next ones wait for the window

        windows[0].SetResult();
        await Until(() => f.FolderNews.Count == 2);
        Assert.Equal([1L, 2L], f.FolderNews[1].Folders);
        Assert.True(f.FolderNews[1].Tree);

        await Until(() => windows.Count == 2);
        await Text(f, "d.txt", "d", To("A"));
        Assert.Equal(2, f.FolderNews.Count);
        await f.CloseAsync();                        // the window never ends: closing tells the rest
        Assert.Equal(3, f.FolderNews.Count);
        Assert.False(f.FolderNews[2].Tree);
        Assert.Equal([1L], f.FolderNews[2].Folders);
    }

    [Fact]
    public async Task Ten_thousand_files_reuse_the_same_folders()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var files = SearchSeed.InsertMany(f.Session.Db, 10_000, (_, _) => { }).ToArray();
        var targets = new[] { To("Pictures", "2024"), To("pictures", "2025"), To("PICTURES", "2024") };

        var made = await f.Session.Db.Writer.RunAsync((c, tx) =>
            files.Select((id, i) => FolderPlacement.PlaceIn(c, tx, [targets[i % 3]], id, 1)).Count(p => p.Tree), Ct);

        Assert.Equal(2, made);
        Assert.Equal(3, f.Count("SELECT count(*) FROM folders"));
        Assert.Equal(10_000, f.Count("SELECT count(*) FROM folder_files"));
        Assert.Equal(6_667, f.Count("SELECT count(*) FROM folder_files j JOIN folders d ON d.id=j.folder_id WHERE d.name='2024'"));
    }

    [Fact]
    public async Task Files_taken_in_by_the_check_have_no_folder()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await Text(f, "a.txt", "a", To("Cats"));
        var stored = Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories).Single();
        Sql(f, "DELETE FROM known_hashes WHERE file_id=$id", ("$id", id));
        Sql(f, "DELETE FROM files WHERE id=$id", ("$id", id));
        f.FolderNews.Clear();

        var o = await f.Pipeline.AdoptStoredAsync(stored, Ct);

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(["Cats:"], Folders(f));
        Assert.Empty(f.FolderNews);
    }
}
