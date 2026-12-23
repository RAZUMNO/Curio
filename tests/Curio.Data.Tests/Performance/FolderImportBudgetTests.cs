using System.Diagnostics;
using Curio.Core.Folders;
using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Sql;

namespace Curio.Data.Tests.Performance;

/// <summary>
/// An import with and without a folder target: small text files, so that the commit is as large a part of an import as it can
/// be, into a fresh library each time (docs/benchmarks/m2-tags.md).
/// </summary>
[Collection(BenchmarkCollection.Name)]
[Trait("Category", "Performance")]
public class FolderImportBudgetTests(ITestOutputHelper output)
{
    private const int Files = 2_000;
    private const int Runs = 15;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_folder_target_costs_an_import_at_most_a_tenth()
    {
        await Once(null);   // warm
        var plain = new double[Runs];
        var into = new double[Runs];
        for (var i = 0; i < Runs; i++)
        {
            // In turns, and the other first every second time, so that a slow spell of the machine falls on both.
            if (i % 2 == 0) plain[i] = await Once(null);
            into[i] = await Once(new FolderTarget(null, ["Pictures", "2026"]));
            if (i % 2 != 0) plain[i] = await Once(null);
        }

        var (without, _) = Measure.Summary(plain);
        var (with, _) = Measure.Summary(into);
        output.WriteLine($"commit {Measure.Commit()}: {Files:N0} text files imported: median {without:F0} ms without a folder " +
                         $"({string.Join(", ", plain.Select(t => t.ToString("F0")))}), {with:F0} ms into one " +
                         $"({string.Join(", ", into.Select(t => t.ToString("F0")))}); {(with / without - 1) * 100:F1} % slower, budget 10 %");
        Assert.True(with < without * 1.10, $"{(with / without - 1) * 100:F1} % slower");
    }

    private static async Task<double> Once(FolderTarget? folder)
    {
        await using var f = await PipelineFixture.CreateAsync();
        for (var i = 0; i < Files; i++) await File.WriteAllTextAsync(f.Src($"t{i:D4}.txt"), $"text file {i}", Ct);
        var paths = Directory.GetFiles(f.SrcDir);
        var sw = Stopwatch.StartNew();
        var outcomes = await Task.WhenAll(paths.Select(p =>
            f.Pipeline.ImportAsync(new ImportRequest(p, Path.GetFileName(p), false, Folder: folder), Ct)));
        var ms = sw.Elapsed.TotalMilliseconds;
        Assert.All(outcomes, o => Assert.Equal(ImportOutcomeKind.Imported, o.Kind));
        Assert.Equal(folder is null ? 0 : Files, f.Count("SELECT count(*) FROM folder_files"));
        return ms;
    }
}
