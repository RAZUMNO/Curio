using System.Diagnostics;
using Curio.Core.Search;
using Curio.Data.Library;
using Curio.Data.Search;
using Curio.Media.Files;
using Curio.Core.Time;

namespace Curio.Data.Tests.Performance;

/// <summary>One 500,000-file library for every search benchmark.</summary>
public sealed class SearchBenchmarkLibrary : IAsyncLifetime
{
    public const int Files = 500_000;

    private readonly string _folder = Directory.CreateTempSubdirectory("curio-bench-").FullName;

    public string Root => Path.Combine(_folder, "lib");

    public double GeneratedSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var sw = Stopwatch.StartNew();
        await SyntheticLibrary.CreateAsync(Root, Files, seed: 25);
        GeneratedSeconds = sw.Elapsed.TotalSeconds;
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// M1b search budgets on 500,000 files (spec §12, docs/benchmarks/m1-library.md). <b>Cold</b>: a freshly opened database,
/// its pages dropped from the OS cache. <b>Warm</b>: the same statement again on the open database, median and worst of 7.
/// The budgets are asserted on the warm median; every number is printed.
/// </summary>
[Collection(SearchBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class SearchBudgetTests(SearchBenchmarkLibrary library, ITestOutputHelper output)
{
    private const int Runs = 7;
    private const double FirstPageBudgetMs = 30;
    private const double AllIdsBudgetMs = 200;
    private const string PredicateQuery = "type:image width:>1000";

    private static readonly (SortKey Key, bool Descending)[] Sorts =
        [.. from key in Enum.GetValues<SortKey>().Where(k => k != SortKey.FolderOrder) from down in new[] { true, false } select (key, down)];

    [Fact]
    public async Task First_page_of_a_predicate_query()
    {
        Header();
        var misses = new List<string>();
        foreach (var view in Enum.GetValues<LibraryView>())
        foreach (var (key, descending) in Sorts)
        {
            var t = await TimeAsync(PredicateQuery, view, key, descending, all: false);
            Line(PredicateQuery, view, key, descending, t, FirstPageBudgetMs, misses);
        }

        Assert.True(misses.Count == 0, "Over the 30 ms first-page budget:\n" + string.Join('\n', misses));
    }

    [Fact]
    public async Task Full_id_list()
    {
        Header();
        var misses = new List<string>();
        foreach (var view in Enum.GetValues<LibraryView>())
        foreach (var (key, descending) in Sorts)
        {
            var t = await TimeAsync("", view, key, descending, all: true);
            // The budget is the All view's; the others are reported.
            Line("", view, key, descending, t, view == LibraryView.All ? AllIdsBudgetMs : null, misses);
        }

        Assert.True(misses.Count == 0, "Over the 200 ms full-list budget:\n" + string.Join('\n', misses));
    }

    // No budget in the spec: the searches that have to look at the most for the least.
    [Fact]
    public async Task Queries_that_find_little_or_nothing()
    {
        Header();
        var ignored = new List<string>();
        string[] queries =
        [
            "width:>100000", "type:video width:>100000", "name:zzzqqqxx", "name:qz", "name:q", "name:holiday", "name:IMG", "name:be",
            "name:123456", "-name:IMG", "hello", "md5:00000000000000000000000000000000",
            "size:>1mb", "size:>19mb type:jpg", "type:video duration:<10s",
        ];
        foreach (var query in queries)
        {
            foreach (var (key, descending) in new[] { (SortKey.Imported, true), (SortKey.Size, false), (SortKey.Duration, true) })
            {
                Line(query, LibraryView.All, key, descending, await TimeAsync(query, LibraryView.All, key, descending, all: false), null, ignored, "first");
                Line(query, LibraryView.All, key, descending, await TimeAsync(query, LibraryView.All, key, descending, all: true), null, ignored, "all");
            }
        }
    }

    private void Header() => output.WriteLine(
        $"commit {Measure.Commit()}, {Environment.ProcessorCount} cores, {SearchBenchmarkLibrary.Files:N0} files generated in {library.GeneratedSeconds:F1} s");

    private void Line(string query, LibraryView view, SortKey key, bool descending, Timing t, double? budget, List<string> misses, string what = "")
    {
        var line = $"{(query.Length == 0 ? "(all)" : query),-24} {view,-5} {key,-10} {(descending ? "desc" : "asc "),-4} {what,-5} " +
                   $"cold {Measure.Format(t.Cold),7} ms  warm median {Measure.Format(t.Median),7} ms  worst {Measure.Format(t.Worst),7} ms  rows {t.Rows:N0}";
        output.WriteLine(line);
        if (budget is { } limit && t.Median >= limit) misses.Add(line);
    }

    private async Task<Timing> TimeAsync(string query, LibraryView view, SortKey key, bool descending, bool all)
    {
        var parsed = SearchParser.Parse(query, DateTimeOffset.Now, TimeZoneInfo.Local);
        var request = new SearchRequest(parsed.Query, view, new SortOrder(key, descending));
        var db = Path.Combine(library.Root, "library.db");
        Measure.DropFromCache(db, db + "-wal");
        await using var session = await LibrarySession.OpenAsync(library.Root, SystemClock.Instance, new FileStore());
        // Opening read some pages: drop them again. The connections are new, so SQLite holds nothing of them.
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Measure.DropFromCache(db, db + "-wal");
        var engine = new SearchEngine(session.Db);
        var (cold, rows) = await RunAsync(engine, request, all);
        var warm = new double[Runs];
        for (var i = 0; i < Runs; i++) warm[i] = (await RunAsync(engine, request, all)).Ms;
        var (median, worst) = Measure.Summary(warm);
        return new Timing(cold, median, worst, rows);
    }

    // The first chunk, or every chunk, as the grid reads them.
    private static async Task<(double Ms, int Rows)> RunAsync(SearchEngine engine, SearchRequest request, bool all)
    {
        var rows = 0;
        var sw = Stopwatch.StartNew();
        await foreach (var chunk in engine.StreamIdsAsync(request, CancellationToken.None))
        {
            rows += chunk.Length;
            if (!all) break;
        }

        return (sw.Elapsed.TotalMilliseconds, rows);
    }

    private readonly record struct Timing(double Cold, double Median, double Worst, int Rows);
}

/// <summary>
/// What opening a 500,000-file library costs beyond the migrations check (docs/benchmarks/m1-library.md): the files-folder
/// probe (at open, before the first paint), <c>quick_check</c> (maintenance, 5 s after the first paint; the start-up
/// library check runs it once more at its end) and the daily backup (maintenance, after <c>quick_check</c>). Cold: the
/// database's pages dropped from the OS cache. No budgets.
/// </summary>
[Collection(SearchBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class OpenCostTests(SearchBenchmarkLibrary library, ITestOutputHelper output)
{
    [Fact]
    public async Task Probe_quick_check_and_backup()
    {
        var files = new FileStore();
        await using var session = await LibrarySession.OpenAsync(library.Root, SystemClock.Instance, files);
        var db = Path.Combine(library.Root, "library.db");
        output.WriteLine($"commit {Measure.Commit()}, library.db {new FileInfo(db).Length / 1e6:F0} MB");
        Time("files-folder probe", db, 5, () => Assert.True(FilesRootProbe.IsUsable(files, session.Db, session.Layout)));
        Time("quick_check", db, 3, () =>
        {
            using var c = session.Db.OpenReader();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA quick_check(10)";
            Assert.Equal("ok", cmd.ExecuteScalar());
        });
        Time("daily backup", db, 3, () => File.Delete(session.Backups.Create("daily")));
    }

    private void Time(string what, string db, int runs, Action action)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Measure.DropFromCache(db, db + "-wal");
        var sw = Stopwatch.StartNew();
        action();
        var cold = sw.Elapsed.TotalMilliseconds;
        var warm = new double[runs];
        for (var i = 0; i < runs; i++)
        {
            sw.Restart();
            action();
            warm[i] = sw.Elapsed.TotalMilliseconds;
        }

        var (median, worst) = Measure.Summary(warm);
        output.WriteLine($"{what,-20} cold {Measure.Format(cold),8} ms  warm median {Measure.Format(median),8} ms  worst {Measure.Format(worst),8} ms");
    }
}
