using System.Diagnostics;
using Curio.Core.Folders;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Time;
using Curio.Data.Export;
using Curio.Data.Folders;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Data.Sql;
using Curio.Data.Tags;
using Curio.Media.Files;

namespace Curio.Data.Tests.Performance;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class FolderBenchmarkCollection : ICollectionFixture<FolderBenchmarkLibrary>
{
    public const string Name = "Folder benchmarks";
}

/// <summary>The tag benchmarks' library with the folders of <see cref="SyntheticFolders"/> too.</summary>
public sealed class FolderBenchmarkLibrary : IAsyncLifetime
{
    public const int Files = 500_000;

    private readonly string _folder = Directory.CreateTempSubdirectory("curio-bench-folders-").FullName;

    public string Root => Path.Combine(_folder, "lib");

    public double GeneratedSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var sw = Stopwatch.StartNew();
        await SyntheticLibrary.CreateAsync(Root, Files, seed: 25, storedFiles: false, tags: true, folders: true);
        GeneratedSeconds = sw.Elapsed.TotalSeconds;
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// M2b budgets on 500,000 files with 2,000 folders and 600,000 memberships (docs/benchmarks/m2-tags.md). Budgets are on the
/// median with the database pages warm. Everything a benchmark changes it undoes.
/// </summary>
[Collection(FolderBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class FolderBudgetTests(FolderBenchmarkLibrary library, ITestOutputHelper output)
{
    private const int Runs = 9;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Db => Path.Combine(library.Root, "library.db");

    [Fact]
    public async Task First_page_of_a_folder_with_20_000_files_below_it()
    {
        await using var open = await OpenAsync();
        Assert.Equal(SyntheticFolders.Folders, open.Folders.Tree.Count);
        Assert.Equal(SyntheticFolders.Memberships, open.Count("SELECT count(*) FROM folder_files"));
        var scope = new FolderScope(open.Folder("below"), true);
        var misses = new List<string>();
        foreach (var query in new[] { "", "common1 common2" })
        foreach (var key in Enum.GetValues<SortKey>().Where(k => k != SortKey.FolderOrder))
        foreach (var descending in new[] { true, false })
        {
            var (median, worst, rows) = await FirstPage(open.Engine, Request(query, new SortOrder(key, descending), scope));
            var line = $"below {query,-16} {key,-10} {(descending ? "desc" : "asc "),-4} median {Measure.Format(median),6} ms  worst {Measure.Format(worst),6} ms  rows {rows}  budget 30";
            output.WriteLine(line);
            Assert.True(rows > 0);
            if (median >= 30) misses.Add(line);
        }

        Assert.True(misses.Count == 0, "Over budget:\n" + string.Join('\n', misses));
    }

    // Reported, no budget: nothing of the sets or the database is in memory.
    [Fact]
    public async Task First_page_of_that_folder_cold()
    {
        Header();
        foreach (var query in new[] { "", "common1 common2" })
        {
            var times = new double[5];
            for (var i = 0; i < times.Length; i++)
            {
                await using var open = await OpenAsync();
                var request = Request(query, SortOrder.Default, new FolderScope(open.Folder("below"), true));
                Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
                Measure.DropFromCache(Db, Db + "-wal");
                times[i] = (await Page(open.Engine, request)).Ms;
            }

            Report($"cold, below {query}", times);
        }
    }

    [Fact]
    public async Task First_page_in_my_order_of_a_folder_with_100_000_files()
    {
        Header();
        await using var open = await OpenAsync();
        var big = open.Folder("big");
        Assert.Equal(SyntheticFolders.Big, open.Count($"SELECT count(*) FROM folder_files WHERE folder_id = {big}"));
        var order = new SortOrder(SortKey.FolderOrder, false);
        var misses = new List<string>();
        foreach (var (query, budget) in new (string, double?)[] { ("", 30), ("common1 common2", null) })
        {
            var (median, worst, rows) = await FirstPage(open.Engine, Request(query, order, new FolderScope(big, false)));
            var line = $"my order {query,-16} median {Measure.Format(median),6} ms  worst {Measure.Format(worst),6} ms  rows {rows}" +
                       (budget is null ? "" : $"  budget {budget}");
            output.WriteLine(line);
            Assert.True(rows > 0);
            if (median >= budget) misses.Add(line);
        }

        Assert.True(misses.Count == 0, "Over budget:\n" + string.Join('\n', misses));
    }

    [Fact]
    public async Task Ten_thousand_files_added_to_a_folder()
    {
        Header();
        await using var open = await OpenAsync();
        var empty = open.Folder("empty");
        long[] files = [.. Enumerable.Range(0, 10_000).Select(i => 1L + i * 50L)];
        var add = new double[Runs];
        var undo = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            var result = await open.Folders.AddFilesAsync(empty, files, null, Ct);
            add[i] = sw.Elapsed.TotalMilliseconds;
            Assert.Equal(10_000, result.Changed);
            sw.Restart();
            await result.Undo!.UndoAsync(null, Ct);
            undo[i] = sw.Elapsed.TotalMilliseconds;
            Assert.Equal(0, open.Count($"SELECT count(*) FROM folder_files WHERE folder_id = {empty}"));
        }

        Report("add 10,000 files to a folder", add);
        Report("undo", undo);
        Assert.True(Measure.Summary(add).Median < 1_000, "adding takes 1 s or more");
    }

    [Fact]
    public async Task Renaming_a_tag_that_200_smart_folders_name()
    {
        Header();
        await using var open = await OpenAsync();
        var smart = Enumerable.Range(0, 200)
            .Select(i => FolderSeed.Smart(open.Session.Db, $"saved {i:D3}", $"common1 medium width:>{100 + i} -rare")).ToList();
        try
        {
            var medium = open.Count("SELECT id FROM tags WHERE name = 'medium'");
            var rename = new double[Runs];
            var undo = new double[Runs];
            for (var i = 0; i < Runs; i++)
            {
                var sw = Stopwatch.StartNew();
                var done = await open.Tags.RenameAsync(medium, new TagRequest(new TagRef("", "middling"), "middling"), keepSynonym: false, Ct);
                rename[i] = sw.Elapsed.TotalMilliseconds;
                Assert.Null(done.Refusal);
                Assert.Equal(200, open.Count("SELECT count(*) FROM folders WHERE kind = 'smart' AND query LIKE '% middling %'"));
                sw.Restart();
                await done.Undo!.UndoAsync(null, Ct);
                undo[i] = sw.Elapsed.TotalMilliseconds;
                Assert.Equal(200, open.Count("SELECT count(*) FROM folders WHERE kind = 'smart' AND query LIKE '% medium %'"));
            }

            Report("rename a tag (20,000 files) with 200 smart folders", rename);
            Report("undo", undo);
            Assert.True(Measure.Summary(rename).Median < 200, "renaming takes 200 ms or more");
        }
        finally
        {
            await open.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.Cmd("DELETE FROM folders WHERE kind = 'smart'", tx);
                return cmd.ExecuteNonQuery();
            }, CancellationToken.None);
            Assert.NotEmpty(smart);
        }
    }

    [Fact]
    public async Task A_folder_with_50_000_memberships_deleted_and_put_back()
    {
        Header();
        await using var open = await OpenAsync();
        var removed = open.Folder("removed");
        var delete = new double[Runs];
        var undo = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            var done = await open.Folders.DeleteAsync(removed, Ct);
            delete[i] = sw.Elapsed.TotalMilliseconds;
            Assert.Null(done.Refusal);
            Assert.Equal(SyntheticFolders.Memberships - SyntheticFolders.Removed, open.Count("SELECT count(*) FROM folder_files"));
            sw.Restart();
            await done.Undo!.UndoAsync(null, Ct);
            undo[i] = sw.Elapsed.TotalMilliseconds;
            Assert.Equal(SyntheticFolders.Memberships, open.Count("SELECT count(*) FROM folder_files"));
        }

        Report("delete a folder with 50 folders and 50,000 memberships", delete);
        Report("undo", undo);
        Assert.True(Measure.Summary(delete).Median < 2_000, "deleting takes 2 s or more");
        Assert.True(Measure.Summary(undo).Median < 2_000, "undoing takes 2 s or more");
    }

    [Fact]
    public async Task Planning_the_export_of_100_000_files()
    {
        Header();
        await using var open = await OpenAsync();
        var target = Directory.CreateTempSubdirectory("curio-bench-out-").FullName;
        var planner = new ExportPlanner(open.Session.Db, open.Tags, open.Folders, TimeZoneInfo.Local);
        var misses = new List<string>();
        try
        {
            foreach (var (pattern, texts) in new[] { ("{name}", false), ("{artist}/{series}/[{character} ]{number} {date} {name}", true) })
            {
                var times = new double[3];
                for (var i = 0; i < times.Length; i++)
                {
                    var job = await open.Session.Db.Writer.RunAsync((c, tx) =>
                    {
                        using var cmd = c.Cmd("INSERT INTO jobs(type, payload, state, created_at, updated_at) VALUES ('export', '{}', 'done', 0, 0) RETURNING id", tx);
                        return (long)cmd.ExecuteScalar()!;
                    }, Ct);
                    var request = new ExportRequest(target, null, open.Folder("big"), false, pattern, texts);
                    var sw = Stopwatch.StartNew();
                    await planner.PlanAsync(job, request, Ct);
                    times[i] = sw.Elapsed.TotalMilliseconds;
                    var rows = open.Count($"SELECT count(*) FROM export_items WHERE job_id = {job}");
                    Assert.InRange(rows, SyntheticFolders.Big * 9 / 10, SyntheticFolders.Big);   // those in the Trash are left out
                    await open.Session.Db.Writer.RunAsync((c, tx) =>
                    {
                        using var cmd = c.Cmd("DELETE FROM jobs WHERE id = $id", tx).P("$id", job);
                        return cmd.ExecuteNonQuery();
                    }, Ct);
                }

                Report($"plan the export of {SyntheticFolders.Big:N0} files, \"{pattern}\"{(texts ? " with text files" : "")}", times);
                if (Measure.Summary(times).Median >= 10_000) misses.Add(pattern);
            }
        }
        finally
        {
            Directory.Delete(target, recursive: true);
        }

        Assert.True(misses.Count == 0, "Over 10 s: " + string.Join(", ", misses));
    }

    // What the folder tree keeps in memory (the app's idle memory is measured on the built app).
    [Fact]
    public async Task Memory_of_the_folder_tree()
    {
        Header();
        await using var open = await OpenAsync();
        List<FolderNode> nodes = [];
        using (var c = open.Session.Db.OpenReader())
        {
            using var cmd = c.Cmd("SELECT id, parent_id, name, name_key, position FROM folders WHERE kind = 'manual'");
            using var r = cmd.ExecuteReader();
            while (r.Read()) nodes.Add(new FolderNode(r.GetInt64(0), r.GetInt64OrNull(1), r.GetString(2), r.GetString(3), r.GetInt32(4)));
        }

        const int Copies = 20;
        var trees = new FolderTree[Copies];
        var before = GC.GetTotalMemory(forceFullCollection: true);
        for (var i = 0; i < Copies; i++)
            trees[i] = new FolderTree(nodes.Select(n => n with { Name = new string(n.Name.AsSpan()), Key = new string(n.Key.AsSpan()) }));
        var bytes = (GC.GetTotalMemory(forceFullCollection: true) - before) / Copies;
        GC.KeepAlive(trees);
        output.WriteLine($"tree of {trees[0].Count:N0} folders: {bytes / 1024.0:F0} KB, budget 5 MB");
        Assert.True(bytes < 5 << 20, $"{bytes} bytes");
    }

    private sealed class Opened(LibrarySession session, TagService tags, FolderService folders, SearchEngine engine) : IAsyncDisposable
    {
        public LibrarySession Session => session;
        public TagService Tags => tags;
        public FolderService Folders => folders;
        public SearchEngine Engine => engine;

        public long Folder(string name) => folders.Tree.Find([name])!.Id;

        public long Count(string sql)
        {
            using var c = session.Db.OpenReader();
            using var cmd = c.Cmd(sql);
            return (long)cmd.ExecuteScalar()!;
        }

        public async ValueTask DisposeAsync()
        {
            await folders.DisposeAsync();
            await session.DisposeAsync();
        }
    }

    // As LibraryHost wires them.
    private async Task<Opened> OpenAsync()
    {
        var session = await LibrarySession.OpenAsync(library.Root, SystemClock.Instance, new FileStore());
        var index = new TagIndex(session.Db);
        var tags = await TagService.OpenAsync(session.Db, index, SystemClock.Instance);
        var folders = await FolderService.OpenAsync(session.Db, index, SystemClock.Instance);
        tags.SmartFoldersRewritten = smart => folders.Committed(tree: false, smart, []);
        return new Opened(session, tags, folders, new SearchEngine(session.Db, index));
    }

    private void Header() => output.WriteLine(
        $"commit {Measure.Commit()}, {Environment.ProcessorCount} cores, {FolderBenchmarkLibrary.Files:N0} files generated in {library.GeneratedSeconds:F1} s");

    private void Report(string what, double[] ms)
    {
        var (median, worst) = Measure.Summary(ms);
        output.WriteLine($"{what}: median {Measure.Format(median)} ms, worst {Measure.Format(worst)} ms of {ms.Length}");
    }

    private static SearchRequest Request(string query, SortOrder sort, FolderScope scope) =>
        new(query.Length == 0 ? null : SearchParser.Parse(query, DateTimeOffset.Now, TimeZoneInfo.Local).Query, LibraryView.All, sort, scope);

    private static async Task<(double Ms, int Rows)> Page(SearchEngine engine, SearchRequest request)
    {
        var sw = Stopwatch.StartNew();
        var rows = 0;
        await foreach (var chunk in engine.StreamIdsAsync(request, Ct))
        {
            rows = chunk.Length;
            break;
        }

        return (sw.Elapsed.TotalMilliseconds, rows);
    }

    // One run first, which loads the sets and the pages; then the median of 9.
    private static async Task<(double Median, double Worst, int Rows)> FirstPage(SearchEngine engine, SearchRequest request)
    {
        var (_, rows) = await Page(engine, request);
        var times = new double[Runs];
        for (var i = 0; i < Runs; i++) times[i] = (await Page(engine, request)).Ms;
        var (median, worst) = Measure.Summary(times);
        return (median, worst, rows);
    }
}
