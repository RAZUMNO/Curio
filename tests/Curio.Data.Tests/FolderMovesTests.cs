using System.Text.Json;
using Curio.Core.Folders;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Core.Undo;
using Curio.Data.Folders;
using Curio.Data.Import;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Data.Tags;

namespace Curio.Data.Tests;

/// <summary>Imports follow a folder that is renamed or moved while they run (ts-uee.51): migration 0006.</summary>
public class FolderMovesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A real pipeline with a <see cref="FolderService"/> on its library. Imports are job payloads, as the app queues them.</summary>
    private sealed class Lib : IAsyncDisposable
    {
        private int _files;

        public PipelineFixture F { get; private set; } = null!;
        public FolderService Folders { get; private set; } = null!;

        public static async Task<Lib> NewAsync()
        {
            var lib = new Lib { F = await PipelineFixture.CreateAsync() };
            await lib.OpenFoldersAsync();
            return lib;
        }

        private async Task OpenFoldersAsync() => Folders = await FolderService.OpenAsync(F.Session.Db, new TagIndex(F.Session.Db), F.Clock);

        public async Task ReopenAsync()
        {
            await Folders.DisposeAsync();
            await F.ReopenAndRepairAsync();
            await OpenFoldersAsync();
        }

        /// <summary>The payload of an import asked for now; its source is written unless it is to fail at first.</summary>
        public string Ask(FolderTarget target, out string source, bool write = true)
        {
            var name = $"f{++_files}.txt";
            source = F.Src(name);
            if (write) File.WriteAllText(source, name);
            return JsonSerializer.Serialize(
                new ImportJobPayload(source, name, false, target with { Since = Folders.Tree.Moves }), JobJson.Default.ImportJobPayload);
        }

        public string Ask(params string[] path) => Ask(new FolderTarget(null, path), out _);

        public async Task<string> Run(string payload) => (await F.Pipeline.AsJobHandler()(
            new JobRecord(1, ImportPipeline.JobType, payload, JobState.Running, null, 0, 1, null, null), null!, Ct))!;

        public async Task RunAll(IEnumerable<string> payloads)
        {
            foreach (var payload in payloads) Assert.Contains("Imported", await Run(payload), StringComparison.Ordinal);
            await Folders.Reloading;
        }

        public long Id(params string[] path)
        {
            using var c = F.Session.Db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            return FolderRows.Load(c, tx).Find(path)!.Id;
        }

        /// <summary>Every folder as "a/b:n" with the number of files in it.</summary>
        public string[] Shown()
        {
            using var c = F.Session.Db.OpenReader();
            using var tx = c.BeginTransaction(deferred: true);
            var tree = FolderRows.Load(c, tx);
            var open = new Stack<long?>([null]);
            var lines = new List<string>();
            while (open.TryPop(out var parent))
            {
                foreach (var folder in tree.Children(parent))
                {
                    lines.Add($"{string.Join('/', tree.PathOf(folder.Id))}:{FolderRows.Order(c, tx, folder.Id).Count}");
                    open.Push(folder.Id);
                }
            }

            return [.. lines.OrderBy(l => l[..l.LastIndexOf(':')], StringComparer.Ordinal)];
        }

        public async Task<IUndoStep> Rename(string name, params string[] path)
        {
            var change = await Folders.RenameAsync(Id(path), name, Ct);
            Assert.Null(change.Refusal);
            return change.Undo!;
        }

        public async Task<IUndoStep> Move(string[] path, params string[] to)
        {
            var change = await Folders.MoveAsync(Id(path), to.Length == 0 ? null : Id(to), 0, Ct);
            Assert.Null(change.Refusal);
            return change.Undo!;
        }

        public async Task<long> Create(string name, long? parent = null)
        {
            var change = await Folders.CreateAsync(parent, name, Ct);
            Assert.Null(change.Refusal);
            return change.Folder!.Value;
        }

        public async ValueTask DisposeAsync()
        {
            await Folders.DisposeAsync();
            await F.DisposeAsync();
        }
    }

    private static async Task Undo(IUndoStep step) => await step.UndoAsync(null, Ct);

    [Theory]
    [InlineData("rename parent", new[] { "Other:0", "X:0", "X/Saber:3" })]
    [InlineData("rename folder", new[] { "Fate:0", "Fate/X:3", "Other:0" })]
    [InlineData("move parent", new[] { "Other:0", "Other/Fate:0", "Other/Fate/Saber:3" })]
    [InlineData("move folder", new[] { "Fate:0", "Other:0", "Other/Saber:3" })]
    public async Task A_queue_of_imports_follows_the_folder(string what, string[] expected)
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("Other");
        var queue = Enumerable.Range(0, 3).Select(_ => lib.Ask("Fate", "Saber")).ToArray();
        await lib.RunAll(queue[..1]);

        if (what == "rename parent") await lib.Rename("X", "Fate");
        else if (what == "rename folder") await lib.Rename("X", "Fate", "Saber");
        else if (what == "move parent") await lib.Move(["Fate"], "Other");
        else await lib.Move(["Fate", "Saber"], "Other");
        await lib.RunAll(queue[1..]);

        Assert.Equal(expected, lib.Shown());
    }

    [Fact]
    public async Task A_folder_that_had_received_nothing_yet_is_followed()
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("Saber", await lib.Create("Fate"));
        var queue = new[] { lib.Ask("Fate", "Saber"), lib.Ask("fate", "SABER") };

        await lib.Rename("X", "Fate");
        await lib.RunAll(queue);

        Assert.Equal(["X:0", "X/Saber:2"], lib.Shown());
    }

    [Fact]
    public async Task A_path_below_the_folder_put_into_is_followed()
    {
        await using var lib = await Lib.NewAsync();
        var into = await lib.Create("Art");
        var queue = Enumerable.Range(0, 2).Select(_ => lib.Ask(new FolderTarget(into, ["Fate", "Saber"]), out string _)).ToArray();
        await lib.RunAll(queue[..1]);

        await lib.Rename("Pictures", "Art");
        await lib.Rename("X", "Pictures", "Fate");
        await lib.RunAll(queue[1..]);

        Assert.Equal(["Pictures:0", "Pictures/X:0", "Pictures/X/Saber:2"], lib.Shown());
    }

    [Fact]
    public async Task It_is_followed_after_the_library_was_closed_and_by_a_retried_job()
    {
        await using var lib = await Lib.NewAsync();
        var first = lib.Ask("Fate");
        var queued = lib.Ask("Fate");
        var failing = lib.Ask(new FolderTarget(null, ["Fate"]), out var source, write: false);
        await lib.RunAll([first]);
        Assert.Contains("Failed", await lib.Run(failing), StringComparison.Ordinal);

        await lib.Rename("X", "Fate");
        await lib.ReopenAsync();
        await File.WriteAllTextAsync(source, "late", Ct);
        await lib.RunAll([queued, failing]);

        Assert.Equal(["X:3"], lib.Shown());
    }

    [Theory]
    [InlineData(false, "near_match")]
    [InlineData(false, "in_trash")]
    [InlineData(true, "near_match")]
    [InlineData(true, "in_trash")]
    public async Task A_held_file_goes_to_the_renamed_folder(bool heldAfter, string kind)
    {
        await using var lib = await Lib.NewAsync();
        var f = lib.F;
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        var id = (await f.Import(f.Src("orig.png"))).FileId!.Value;
        var source = f.Src("orig.png");
        if (kind == "near_match")
        {
            using var half = img.Resize(0.5);
            half.Jpegsave(source = f.Src("small.jpg"), q: 75);
        }
        else
        {
            await new Maintenance.TrashService(f.Session, f.NearMatch).TrashAsync(id);
        }

        await lib.Create("Saber", await lib.Create("Fate"));
        var payload = JsonSerializer.Serialize(
            new ImportJobPayload(source, Path.GetFileName(source), false, new FolderTarget(null, ["Fate", "Saber"], lib.Folders.Tree.Moves)),
            JobJson.Default.ImportJobPayload);
        if (!heldAfter) await lib.Run(payload);
        await lib.Rename("X", "Fate");
        if (heldAfter) await lib.Run(payload);

        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        var shown = Assert.Single(item.FolderTargets);
        Assert.Equal((lib.Id("X"), "Saber"), (shown.ParentFolderId, string.Join('/', shown.Path)));
        using (var c = f.Session.Db.OpenReader()) Assert.Equal([shown], ImportReviewRepository.Get(c, null, item.Id)!.FolderTargets);

        var actions = new ImportReviewActions(f.Session, f.NearMatch);
        if (kind == "in_trash") await actions.RestoreFromTrashAsync(item.Id);
        else await actions.ImportAnywayAsync(item.Id);

        Assert.Equal(["X:0", "X/Saber:1"], lib.Shown());
    }

    [Fact]
    public async Task A_new_folder_of_the_old_name_is_only_for_imports_asked_from_then_on()
    {
        await using var lib = await Lib.NewAsync();
        var queue = new[] { lib.Ask("Fate"), lib.Ask("Fate") };
        await lib.RunAll(queue[..1]);
        await lib.Rename("X", "Fate");

        var made = await lib.Create("Fate");

        Assert.Equal(made, lib.Id("Fate"));   // a folder made by hand follows nothing
        await lib.RunAll([queue[1], lib.Ask("Fate")]);
        Assert.Equal(["Fate:1", "X:2"], lib.Shown());
    }

    [Theory]
    [InlineData("two renames", new[] { "Y:0", "Y/Saber:2" })]
    [InlineData("rename undone", new[] { "Fate:0", "Fate/Saber:2" })]
    [InlineData("parent renamed after the child moved", new[] { "Saber:2", "X:0" })]
    public async Task It_stays_the_one_folder(string what, string[] expected)
    {
        await using var lib = await Lib.NewAsync();
        var queue = new[] { lib.Ask("Fate", "Saber"), lib.Ask("Fate", "Saber") };
        await lib.RunAll(queue[..1]);

        if (what == "two renames")
        {
            await lib.Rename("X", "Fate");
            await lib.Rename("Y", "X");
        }
        else if (what == "rename undone")
        {
            await Undo(await lib.Rename("X", "Fate"));
        }
        else
        {
            await lib.Move(["Fate", "Saber"]);
            await lib.Rename("X", "Fate");
        }

        await lib.RunAll(queue[1..]);
        Assert.Equal(expected, lib.Shown());
    }

    [Fact]
    public async Task An_undone_move_is_followed_too()
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("Other");
        await lib.Create("Fate");
        var before = lib.Ask("Fate");
        var move = await lib.Move(["Fate"], "Other");
        var between = lib.Ask("Other", "Fate");
        await Undo(move);

        await lib.RunAll([before, between]);

        Assert.Equal(["Fate:2", "Other:0"], lib.Shown());
    }

    [Fact]
    public async Task A_change_of_letter_case_or_of_the_place_among_siblings_is_not_written_down()
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("A");
        await lib.Create("B");
        await lib.Rename("a", "A");
        Assert.Null((await lib.Folders.MoveAsync(lib.Id("B"), null, 0, Ct)).Refusal);
        Assert.Equal(0, lib.Folders.Tree.Moves);
        Assert.Equal(0, lib.F.Count("SELECT count(*) FROM folder_moves"));

        await lib.Rename("C", "B");
        Assert.Equal(1, lib.Folders.Tree.Moves);
    }

    [Fact]
    public async Task A_deleted_folder_is_made_by_its_names_until_the_delete_is_undone()
    {
        await using var lib = await Lib.NewAsync();
        var queue = Enumerable.Range(0, 3).Select(_ => lib.Ask("Fate")).ToArray();
        await lib.RunAll(queue[..1]);
        await lib.Rename("X", "Fate");
        var deleted = (await lib.Folders.DeleteAsync(lib.Id("X"), Ct)).Undo!;

        await lib.RunAll(queue[1..2]);
        Assert.Equal(["Fate:1"], lib.Shown());

        await Undo(deleted);
        await lib.RunAll(queue[2..]);
        Assert.Equal(["Fate:1", "X:2"], lib.Shown());
    }

    [Fact]
    public async Task A_deleted_folder_that_comes_back_at_the_top_is_written_down()
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("Saber", await lib.Create("Fate"));
        var queued = lib.Ask("Fate", "Saber");
        var deleted = (await lib.Folders.DeleteAsync(lib.Id("Fate", "Saber"), Ct)).Undo!;
        var fate = lib.Id("Fate");
        var parent = (await lib.Folders.DeleteAsync(fate, Ct)).Undo!;

        await Undo(deleted);

        Assert.Equal([$"{fate}|saber"], Rows(lib, "SELECT parent_id || '|' || name_key FROM folder_moves"));
        await Undo(parent);
        await lib.RunAll([queued]);
        Assert.Equal(["Fate:0", "Saber:1"], lib.Shown());   // asked before it left: the folder is followed to the top

        await lib.RunAll([lib.Ask("Fate", "Saber")]);
        Assert.Equal(["Fate:0", "Fate/Saber:1", "Saber:1"], lib.Shown());   // asked after it: by names
    }

    [Theory]
    [InlineData("an unrelated rename", 1)]
    [InlineData("the folder renamed", 2)]
    public async Task A_held_file_remembers_a_place_once_but_two_folders_of_one_name_both(string what, int places)
    {
        await using var lib = await Lib.NewAsync();
        await lib.Create("Fate");
        await lib.Create("Other");
        var sha = new byte[32];
        await lib.F.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("""
            INSERT INTO import_review(kind, staged_name, sha256, md5, size, mime, ext, arrival_name, created_at)
            VALUES ('in_trash', 'held.png', zeroblob(32), zeroblob(16), 8, 'image/png', 'png', 'held.png', 19)
            """, tx).RunNonQuery(), Ct);
        async Task Add() => Assert.True(await lib.F.Session.Db.Writer.RunAsync((c, tx) => ImportReviewRepository.AddFolderTarget(
            c, tx, sha, new FolderTarget(null, ["Fate"], lib.Folders.Tree.Moves)), Ct));

        await Add();
        await lib.Rename("X", what == "the folder renamed" ? "Fate" : "Other");
        await Add();

        using var reader = lib.F.Session.Db.OpenReader();
        Assert.Equal(places, Assert.Single(ImportReviewRepository.List(reader)).FolderTargets.Count);
    }

    private static string[] Rows(Lib lib, string sql)
    {
        using var c = lib.F.Session.Db.OpenReader();
        using var cmd = c.Cmd(sql);
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(r.GetString(0));
        return [.. rows];
    }

    [Fact]
    public void Since_is_part_of_a_target_and_of_its_text()
    {
        var target = new FolderTarget(null, ["A"], 3);
        Assert.NotEqual(new FolderTarget(null, ["A"]), target);
        var payload = new ImportJobPayload("x", "a", false, target);
        var json = JsonSerializer.Serialize(payload, JobJson.Default.ImportJobPayload);
        Assert.Equal(3, JsonSerializer.Deserialize(json, JobJson.Default.ImportJobPayload)!.Folder!.Since);
        var old = JsonSerializer.Deserialize("""{"ParentFolderId":null,"Path":["A"]}""", JobJson.Default.FolderTarget)!;
        Assert.Equal(0, old.Since);
    }

    [Fact]
    public async Task A_version_5_library_upgrades_and_its_waiting_imports_follow_everything()
    {
        const string prefix = "Curio.Data.Migrations.Library.";
        using var tmp = new TempDir();
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={tmp.File("library.db")};Pooling=False"))
        {
            c.Open();
            var assembly = typeof(Migrations.Migrator).Assembly;
            foreach (var script in assembly.GetManifestResourceNames().Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
                         .OrderBy(n => n, StringComparer.Ordinal).Take(5))
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
                c.Cmd(reader.ReadToEnd()).RunNonQuery();
            }

            c.Cmd("PRAGMA user_version = 5").RunNonQuery();
            c.Cmd("""
                INSERT INTO folders(id, kind, name, name_key, position, created_at) VALUES (1, 'manual', 'Fate', 'fate', 0, 0);
                INSERT INTO import_review(id, kind, staged_name, sha256, md5, size, mime, ext, arrival_name, created_at, folder_target)
                VALUES (5, 'in_trash', 'held.png', randomblob(32), randomblob(16), 8, 'image/png', 'png', 'held.png', 19,
                        '[{"ParentFolderId":null,"Path":["Fate"]}]');
                """).RunNonQuery();
        }

        await using var s = await Library.LibrarySession.OpenAsync(tmp.Path, new FakeClock(1_000), new Media.Files.FileStore());
        await using var folders = await FolderService.OpenAsync(s.Db, new TagIndex(s.Db), new FakeClock(1_000));

        Assert.Equal(7, s.Db.UserVersion);
        Assert.Equal(0, folders.Tree.Moves);
        Assert.Null((await folders.RenameAsync(1, "X", Ct)).Refusal);
        using (var c = s.Db.OpenReader())
        {
            var target = Assert.Single(Assert.Single(ImportReviewRepository.List(c)).FolderTargets);
            Assert.Equal((1L, 0, 0L), (target.ParentFolderId, target.Path.Count, target.Since));
        }

        var old = JsonSerializer.Deserialize("""{"ParentFolderId":null,"Path":["Fate"]}""", JobJson.Default.FolderTarget)!;
        Assert.Equal(1, await s.Db.Writer.RunAsync((c, tx) => FolderRows.Ensure(c, tx, old, 1, out _), Ct));
    }
}
