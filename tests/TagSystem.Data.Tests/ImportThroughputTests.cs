using System.Diagnostics;
using TagSystem.Core.Import;

namespace TagSystem.Data.Tests;

/// <summary>M1a benchmark (docs/benchmarks/m1-library.md): import throughput. Reports numbers; asserts no budget.</summary>
public class ImportThroughputTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_import_throughput()
    {
        await using var f = await PipelineFixture.CreateAsync();
        for (var i = 0; i < 200; i++)
        {
            using var img = PipelineFixture.Photoish(512, 384, i + 1);
            img.WriteToFile(f.Src($"p{i:D3}.png"));
            await File.WriteAllTextAsync(f.Src($"t{i:D3}.txt"), $"text file {i}", TestContext.Current.CancellationToken);
        }

        var png = await FilesPerSecondAsync(f, "p*.png");
        var txt = await FilesPerSecondAsync(f, "t*.txt");
        var line = $"Import throughput: PNG 512x384 {png:F1} files/s; small text {txt:F1} files/s ({Environment.ProcessorCount} cores)";
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
    }

    private static async Task<double> FilesPerSecondAsync(PipelineFixture f, string pattern)
    {
        var files = Directory.GetFiles(f.SrcDir, pattern);
        var sw = Stopwatch.StartNew();
        var outcomes = await Task.WhenAll(files.Select(p => f.Import(p)));
        var seconds = sw.Elapsed.TotalSeconds;
        Assert.Equal(200, files.Length);
        Assert.All(outcomes, o => Assert.NotEqual(ImportOutcomeKind.Failed, o.Kind));   // the number measures imports, not failures
        return files.Length / seconds;
    }
}
