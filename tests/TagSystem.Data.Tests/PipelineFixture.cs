using NetVips;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Sql;
using TagSystem.Media.Files;
using TagSystem.Media.Imaging;

namespace TagSystem.Data.Tests;

public sealed class FakeMotw : IMarkOfTheWeb
{
    public int? Zone { get; set; }
    public int? ReadZone(string path) => Zone;
}

/// <summary>
/// Records every request; "recycles" by deleting the file only when <see cref="Result"/> is Recycled (or
/// DeletedPermanently, which deletes it without recording it as recycled).
/// </summary>
public sealed class FakeRecycleBin : IRecycleBin
{
    private readonly List<string> _requests = [];
    private readonly List<string> _recycled = [];

    public RecycleResult Result { get; set; } = RecycleResult.Recycled;

    public IReadOnlyList<string> Requests { get { lock (_requests) return [.. _requests]; } }
    public IReadOnlyList<string> Recycled { get { lock (_requests) return [.. _recycled]; } }

    public RecycleResult TryRecycle(string path)
    {
        lock (_requests)
        {
            _requests.Add(path);
            if (Result is not (RecycleResult.Recycled or RecycleResult.DeletedPermanently)) return Result;
            if (Result == RecycleResult.Recycled) _recycled.Add(path);
            File.Delete(path);
            return Result;
        }
    }

    public bool CanRecycleVolume(string path) => Result == RecycleResult.Recycled;
}

/// <summary>Reports <see cref="Bytes"/> for every directory unless <see cref="ByDirectory"/> names it.</summary>
public sealed class FakeFreeSpace : IFreeSpace
{
    public long Bytes { get; set; } = long.MaxValue;
    public Dictionary<string, long> ByDirectory { get; } = [];
    public long AvailableBytes(string directory) => ByDirectory.TryGetValue(directory, out var b) ? b : Bytes;
}

/// <summary>Leaves a partial temp file behind and then fails as a full disk does (ERROR_DISK_FULL).</summary>
public sealed class FullDiskCopier : IStagingCopier
{
    public Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(tempPath)!);
        File.WriteAllBytes(tempPath, [1, 2, 3]);
        return Task.FromException<StagedCopy>(new IOException("There is not enough space on the disk.", unchecked((int)0x80070070)));
    }
}

/// <summary>A real copier with an optional hook that runs after each copy (to order concurrent imports in tests).</summary>
public sealed class HookedCopier(IStagingCopier inner) : IStagingCopier
{
    public Func<string, Task>? AfterCopy { get; set; }

    public async Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct)
    {
        var copy = await inner.CopyAndHashAsync(sourcePath, tempPath, ct);
        if (AfterCopy is { } after) await after(sourcePath);
        return copy;
    }
}

/// <summary>The real analyzer with a call counter and an optional hook that runs after it (to gate or change the result).</summary>
public sealed class HookedAnalyzer(IMediaAnalyzer inner) : IMediaAnalyzer
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public Func<string, ImageAnalysis, CancellationToken, Task<ImageAnalysis>>? After { get; set; }

    public async Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        var a = await inner.AnalyzeImageAsync(path, sniffedExt, limits, ct);
        return After is { } after ? await after(path, a, ct) : a;
    }
}

/// <summary>Collects trace output; add it to <see cref="System.Diagnostics.Trace.Listeners"/> and filter by a unique path.</summary>
public sealed class CapturingTraceListener : System.Diagnostics.TraceListener
{
    public System.Collections.Concurrent.ConcurrentQueue<string> Lines { get; } = new();

    public override void Write(string? message) => Lines.Enqueue(message ?? "");

    public override void WriteLine(string? message) => Lines.Enqueue(message ?? "");
}

public sealed class PipelineFixture : IAsyncDisposable
{
    private readonly TempDir _tmp = new();

    public FakeClock Clock { get; } = new(1_000);
    public FakeFreeSpace Space { get; } = new();
    public FakeRecycleBin Bin { get; } = new();
    public FakeMotw Motw { get; } = new();
    public HashSet<string> Quarantined { get; } = [];
    public HookedAnalyzer Analyzer { get; private set; } = null!;
    public LibrarySession Session { get; private set; } = null!;
    public ImportPipeline Pipeline { get; private set; } = null!;
    public NearMatchIndex NearMatch { get; private set; } = null!;
    public string SrcDir => Path.Combine(_tmp.Path, "src");

    /// <param name="nearLoader">Replaces the near-match index's DB loader (to hold a load open in a test).</param>
    /// <param name="files">The session's file store (default: the real one).</param>
    public static async Task<PipelineFixture> CreateAsync(IStagingCopier? copier = null, Func<HammingIndex>? nearLoader = null, IFileStore? files = null)
    {
        var f = new PipelineFixture();
        Directory.CreateDirectory(f.SrcDir);
        f.Session = await LibrarySession.CreateAsync(Path.Combine(f._tmp.Path, "lib"), f.Clock, files ?? new FileStore());
        f.Analyzer = new HookedAnalyzer(new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(f.Session.Layout, f.Session.Files)));
        var services = new ImportServices(copier ?? new StagingCopier(f.Session.Files), new FileTypeSniffer(), f.Analyzer, f.Motw, f.Bin, f.Space);
        f.NearMatch = nearLoader is null ? new NearMatchIndex(f.Session.Db, f.Session.Clock) : new NearMatchIndex(nearLoader, f.Session.Clock, 300_000);
        f.Pipeline = new ImportPipeline(f.Session, services, f.NearMatch, f.Quarantined);
        return f;
    }

    public string Src(string name) => Path.Combine(SrcDir, name);

    public string[] Staging() => Directory.GetFiles(Session.Layout.StagingDir);

    public long Count(string sql)
    {
        using var c = Session.Db.OpenReader();
        return (long)c.Cmd(sql).ExecuteScalar()!;
    }

    public Task<ImportOutcome> Import(string path, bool deleteOriginal = false) =>
        ImportWith(path, TestContext.Current.CancellationToken, deleteOriginal);

    public Task<ImportOutcome> ImportWith(string path, CancellationToken ct, bool deleteOriginal = false) =>
        Pipeline.ImportAsync(new ImportRequest(path, Path.GetFileName(path), deleteOriginal), ct);

    /// <summary>
    /// Deterministic photo-like RGB image, the 1/f-like generator of Task 10's pHash tests (PHashImages.Photo): blurred
    /// noise at sigma 2, 6, 18 and 50 with rising amplitude, mean 128, standard deviation 40. Its strong low frequencies keep
    /// the pHash of a half-size JPEG within 0-4 bits for every seed and size these tests use (a single-blur image is not
    /// stable enough: 6-12 bits).
    /// </summary>
    public static Image Photoish(int w, int h, int seed)
    {
        VipsSetup.EnsureInitialized();
        Image? sum = null;
        double[] sigmas = [2, 6, 18, 50];
        for (var i = 0; i < sigmas.Length; i++)
        {
            using var noise = Image.Gaussnoise(w, h, sigma: 50, mean: 128, seed: seed * 10 + i);
            using var blurred = noise.Gaussblur(sigmas[i]);
            using var octave = Normalised(blurred, 1 + i);   // amplitude 1, 2, 3, 4
            var next = sum is null ? octave.Copy() : sum.Add(octave);
            sum?.Dispose();
            sum = next;
        }

        using var total = sum!;
        using var scaled = Normalised(total, 40);
        using var shifted = scaled.Linear([1.0], [128.0]);
        using var grey = shifted.Cast(Enums.BandFormat.Uchar);
        using var rgb = grey.Bandjoin(grey, grey);
        return rgb.Copy(interpretation: Enums.Interpretation.Srgb);
    }

    /// <summary>Zero mean, the given standard deviation (float).</summary>
    private static Image Normalised(Image img, double std)
    {
        var scale = std / img.Deviate();
        return img.Linear([scale], [-img.Avg() * scale]);
    }

    public static Image Flat(int w, int h, double level)
    {
        VipsSetup.EnsureInitialized();
        using var black = Image.Black(w, h, bands: 3);
        using var lit = black.Linear([1.0], [level]);
        using var u = lit.Cast(Enums.BandFormat.Uchar);
        return u.Copy(interpretation: Enums.Interpretation.Srgb);
    }

    public async ValueTask DisposeAsync()
    {
        await Pipeline.DisposeAsync();
        await Session.DisposeAsync();
        _tmp.Dispose();
    }
}
