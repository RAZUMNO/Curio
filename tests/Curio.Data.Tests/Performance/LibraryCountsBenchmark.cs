using System.Diagnostics;
using System.Globalization;
using Curio.Core.Folders;
using Curio.Data.Folders;
using Curio.Data.Queries;
using Curio.Data.Sql;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// The sidebar's numbers (docs/benchmarks/md-look.md) on the folder benchmarks' library, which has twice the folders the
/// budget names: 500,000 files, 2,000 folders, 600,000 memberships. Medians with the database pages warm.
/// </summary>
[Collection(FolderBenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class LibraryCountsBenchmark(FolderBenchmarkLibrary library, ITestOutputHelper output)
{
    private const int Runs = 9;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Places_and_folders_stay_within_budget()
    {
        await using var db = new SqliteDatabase(Path.Combine(library.Root, "library.db"));
        FolderTree tree;
        using (var c = db.OpenReader())
        using (var tx = c.BeginTransaction(deferred: true))
            tree = FolderRows.Load(c, tx);
        // What a screen full of sidebar rows asks for: the first 30 folders from the top, which are among the largest.
        var rows = tree.Children(null).SelectMany(f => tree.WithDescendants(f.Id)).Take(30).ToList();

        var places = await Median("the four places", () => LibraryCounts.PlacesAsync(db, Ct));
        var with = await Median("all folders, with subfolders", () => LibraryCounts.FoldersAsync(db, tree, true, Ct));
        var without = await Median("all folders, without", () => LibraryCounts.FoldersAsync(db, tree, false, Ct));
        await Median("30 covers, with subfolders", () => LibraryCounts.CoversAsync(db, tree, rows, true, Ct));
        await Median("30 covers, without", () => LibraryCounts.CoversAsync(db, tree, rows, false, Ct));
        output.WriteLine($"commit {Measure.Commit()}, {Environment.ProcessorCount} cores, generated in {library.GeneratedSeconds:F1} s");

        Assert.True(places <= 50, $"places took {places:F0} ms");
        Assert.True(with <= 200, $"folders with subfolders took {with:F0} ms");
        Assert.True(without <= 200, $"folders without subfolders took {without:F0} ms");
    }

    private async Task<double> Median<T>(string what, Func<Task<T>> read)
    {
        await read();   // warm
        var ms = new List<double>();
        for (var i = 0; i < Runs; i++)
        {
            var sw = Stopwatch.StartNew();
            await read();
            ms.Add(sw.Elapsed.TotalMilliseconds);
        }

        var (median, worst) = Measure.Summary(ms);
        output.WriteLine(string.Format(CultureInfo.InvariantCulture, "{0}: median {1} ms, worst {2} ms", what,
            Measure.Format(median), Measure.Format(worst)));
        return median;
    }
}
