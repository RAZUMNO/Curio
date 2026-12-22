using System.Diagnostics;
using Curio.Core.Import;
using Curio.Media.Video;

namespace Curio.Data.Tests;

/// <summary>M1a benchmark (docs/benchmarks/m1-library.md): import throughput. Reports numbers; asserts no budget.</summary>
[Collection(Performance.BenchmarkCollection.Name)]
public class ImportThroughputTests(ITestOutputHelper output)
{
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_import_throughput()
    {
        await using var f = await PipelineFixture.CreateAsync();
        for (var i = 0; i < 200; i++)
        {
            using var img = Distinct(i);
            img.WriteToFile(f.Src($"p{i:D3}.png"));
            await File.WriteAllTextAsync(f.Src($"t{i:D3}.txt"), $"text file {i}", TestContext.Current.CancellationToken);
        }

        var png = await FilesPerSecondAsync(f, "p*.png");
        var txt = await FilesPerSecondAsync(f, "t*.txt");
        var line = $"Import throughput: PNG 512x384 {png:F1} files/s; small text {txt:F1} files/s ({Environment.ProcessorCount} cores)";
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task Reports_video_import_throughput()
    {
        var tools = Curio.TestSupport.TestFfmpeg.Require();
        await using var f = await PipelineFixture.CreateAsync(video: new VideoProbe(tools, new ProcessRunner()));
        foreach (var (fixture, extension) in new[] { ("short.mp4", "mp4"), ("tiny.webm", "webm") })
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", fixture), TestContext.Current.CancellationToken);
            for (var i = 0; i < 100; i++)
            {
                // Trailing bytes make each copy a different file (an empty "free" box for MP4); the video is the same.
                byte[] tail = extension == "mp4" ? [0, 0, 0, 12, (byte)'f', (byte)'r', (byte)'e', (byte)'e', .. BitConverter.GetBytes(i)] : BitConverter.GetBytes(i);
                await File.WriteAllBytesAsync(f.Src($"v{i:D3}.{extension}"), [.. bytes, .. tail], TestContext.Current.CancellationToken);
            }

            var files = Directory.GetFiles(f.SrcDir, "v*." + extension);
            var sw = Stopwatch.StartNew();
            var outcomes = await Task.WhenAll(files.Select(p => f.Import(p)));
            var seconds = sw.Elapsed.TotalSeconds;
            // The copies show the same picture, so all but the first are held as near matches: analysed, staged, not renamed into
            // the store. (The bundled ffmpeg has no video encoder to make different videos with.)
            Assert.All(outcomes, o => Assert.True(o.Kind == ImportOutcomeKind.Imported || o is { Kind: ImportOutcomeKind.HeldForReview, Reason: "near_match" }, o.ToString()));
            var line = $"Import throughput: {fixture} ({bytes.Length:N0} bytes) {files.Length / seconds:F1} files/s ({Environment.ProcessorCount} cores, commit {Performance.Measure.Commit()})";
            output.WriteLine(line);
        }
    }

    /// <summary>
    /// A photo stand-in whose low frequencies differ per index: the photo-like noise alone gives some of 200 images a pHash
    /// within the near-match distance of another, and a held import would not be an import. A random 8x8 block pattern
    /// (fixed seed, so every run uses the same images) is blended over the noise.
    /// </summary>
    private static NetVips.Image Distinct(int i)
    {
        var rnd = new Random(1000 + i);
        var cells = new byte[64];
        for (var k = 0; k < cells.Length; k++) cells[k] = rnd.Next(2) == 0 ? (byte)40 : (byte)215;
        using var photo = PipelineFixture.Photoish(512, 384, i + 1);
        using var small = NetVips.Image.NewFromMemory(cells, 8, 8, 1, NetVips.Enums.BandFormat.Uchar);
        using var big = small.Resize(64.0, NetVips.Enums.Kernel.Nearest);
        using var rgb = big.Bandjoin(big, big);
        using var blended = photo.Linear([0.5], [0.0]).Add(rgb.Linear([0.5], [0.0]));
        using var uchar = blended.Cast(NetVips.Enums.BandFormat.Uchar);
        return uchar.Copy(interpretation: NetVips.Enums.Interpretation.Srgb);
    }

    private static async Task<double> FilesPerSecondAsync(PipelineFixture f, string pattern)
    {
        var files = Directory.GetFiles(f.SrcDir, pattern);
        var sw = Stopwatch.StartNew();
        var outcomes = await Task.WhenAll(files.Select(p => f.Import(p)));
        var seconds = sw.Elapsed.TotalSeconds;
        Assert.Equal(200, files.Length);
        Assert.All(outcomes, o => Assert.Equal(ImportOutcomeKind.Imported, o.Kind));   // all inputs are distinct: the number counts real imports
        return files.Length / seconds;
    }
}
