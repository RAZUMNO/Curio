using NetVips;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Sql;
using Curio.Media.Files;
using Curio.Media.Imaging;

namespace Curio.Data.Tests;

public sealed class FakeMotw : IMarkOfTheWeb
{
    public void WriteZone(string path, int zone) { }

    public int? Zone { get; set; }
    public int? ReadZone(string path) => Zone;
}

/// <summary>
/// Records every request; "recycles" by deleting the file only when <see cref="Result"/> is Recycled (or
/// DeletedPermanently, which deletes it without recording it as recycled). Throws <see cref="Throws"/> when it is set.
/// </summary>
public sealed class FakeRecycleBin : IRecycleBin
{
    private readonly List<string> _requests = [];
    private readonly List<string> _recycled = [];

    public RecycleResult Result { get; set; } = RecycleResult.Recycled;

    public Exception? Throws { get; set; }

    public IReadOnlyList<string> Requests { get { lock (_requests) return [.. _requests]; } }
    public IReadOnlyList<string> Recycled { get { lock (_requests) return [.. _recycled]; } }

    public RecycleResult TryRecycle(string path)
    {
        lock (_requests)
        {
            _requests.Add(path);
            if (Throws is { } e) throw e;
            if (Result is not (RecycleResult.Recycled or RecycleResult.DeletedPermanently)) return Result;
            if (Result == RecycleResult.Recycled) _recycled.Add(path);
            File.Delete(path);
            return Result;
        }
    }

    /// <summary>The volume state that goes with <see cref="Result"/>.</summary>
    public RecycleVolumeState ProbeVolume(string path) => Result switch
    {
        RecycleResult.NoRecycleBin => RecycleVolumeState.NoRecycleBin,
        RecycleResult.RecycleBinOff => RecycleVolumeState.TurnedOff,
        _ => RecycleVolumeState.Available,
    };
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

    /// <summary>Replaces the inner analyzer's <see cref="Capability"/> while set.</summary>
    public string? CapabilityOverride { get; set; }

    public string Capability => CapabilityOverride ?? inner.Capability;

    public async Task<ImageAnalysis> AnalyzeImageAsync(string path, string sniffedExt, AnalysisLimits limits, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        var a = await inner.AnalyzeImageAsync(path, sniffedExt, limits, ct);
        return After is { } after ? await after(path, a, ct) : a;
    }

    public async Task<ImageAnalysis> AnalyzeVideoAsync(string path, AnalysisLimits limits, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        var a = await inner.AnalyzeVideoAsync(path, limits, ct);
        return After is { } after ? await after(path, a, ct) : a;
    }

    public async Task<ImageAnalysis> AnalyzeVectorAsync(string path, AnalysisLimits limits, CancellationToken ct)
    {
        Interlocked.Increment(ref _calls);
        var a = await inner.AnalyzeVectorAsync(path, limits, ct);
        return After is { } after ? await after(path, a, ct) : a;
    }
}

public sealed class PipelineFixture : IAsyncDisposable
{
    private readonly TempDir _tmp = new();
    private ImportServices _services = null!;
    private bool _closed;

    public FakeClock Clock { get; } = new(1_000);
    public FakeFreeSpace Space { get; } = new();
    public FakeRecycleBin Bin { get; } = new();
    public FakeMotw Motw { get; } = new();
    public HashSet<string> Quarantined { get; } = [];
    /// <summary>What <see cref="ImportServices.FoldersCommitted"/> was told, in order.</summary>
    public List<(bool Tree, long[] Folders)> FolderNews { get; } = [];
    public HookedAnalyzer Analyzer { get; private set; } = null!;
    public LibrarySession Session { get; private set; } = null!;
    public ImportPipeline Pipeline { get; private set; } = null!;
    public NearMatchIndex NearMatch { get; private set; } = null!;
    public string SrcDir => Path.Combine(_tmp.Path, "src");

    /// <param name="nearLoader">Replaces the near-match index's DB loader (to hold a load open in a test).</param>
    /// <param name="files">The session's file store (default: the real one).</param>
    /// <param name="video">The analyzer's video probe. The default, none, is what a missing ffmpeg gives: every video is
    /// stored unsupported (plan Task 6b re-analyses those once ffmpeg works).</param>
    /// <param name="fallback">The analyzer's ffmpeg image decode fallback (none: BMP, JPEG XL and HEIC are stored unsupported).</param>
    public static async Task<PipelineFixture> CreateAsync(IStagingCopier? copier = null, Func<HammingIndex>? nearLoader = null, IFileStore? files = null,
        IVideoProbe? video = null, FfmpegImageDecoder? fallback = null)
    {
        var f = new PipelineFixture();
        Directory.CreateDirectory(f.SrcDir);
        f.Session = await LibrarySession.CreateAsync(Path.Combine(f._tmp.Path, "lib"), f.Clock, files ?? new FileStore());
        f.Analyzer = new HookedAnalyzer(new MediaAnalyzer(new DecodeMemoryGate(), new QuarantineMarkers(f.Session.Layout, f.Session.Files), video, fallback));
        f._services = new ImportServices(copier ?? new StagingCopier(f.Session.Files), new FileTypeSniffer(), f.Analyzer, f.Motw, f.Bin, f.Space)
        {
            FoldersCommitted = (tree, folders) => { lock (f.FolderNews) f.FolderNews.Add((tree, [.. folders.Order()])); },
        };
        f.NearMatch = nearLoader is null ? new NearMatchIndex(f.Session.Db, f.Session.Clock) : new NearMatchIndex(nearLoader, f.Session.Clock, 300_000);
        f.Pipeline = new ImportPipeline(f.Session, f._services, f.NearMatch, f.Quarantined);
        return f;
    }

    /// <summary>
    /// A restart after a crash (spec §9.2): the pipeline, near-match index and in-flight claims are abandoned (disposing the
    /// pipeline only flushes its commit batcher, which no crash test leaves holding work, and releases its gates; disposing
    /// the index only waits for a load in flight; neither touches a file), the session lets go of the library lock as a dead
    /// process would, and the library is opened again with the same file store and services. Then start-up repair and the
    /// start-up check run, as the app does before jobs resume.
    /// </summary>
    /// <param name="whileClosed">Runs while the library is closed (a backup restore), with its folder.</param>
    /// <param name="beforeRepair">Runs on the reopened library before start-up repair (an unfinished files-root move resumes there).</param>
    public async Task ReopenAndRepairAsync(Func<PipelineFixture, Task>? beforeRepair = null, Func<string, Task>? whileClosed = null)
    {
        var root = Session.Layout.LibraryRoot;
        var files = Session.Files;
        if (!_closed) await CloseAsync();
        if (whileClosed is not null) await whileClosed(root);
        Session = await LibrarySession.OpenAsync(root, Clock, files);
        NearMatch = new NearMatchIndex(Session.Db, Session.Clock);
        Pipeline = new ImportPipeline(Session, _services, NearMatch, Quarantined);
        _closed = false;
        if (beforeRepair is not null) await beforeRepair(this);
        var check = new LibraryCheck(Session, Pipeline);
        await check.RepairStagingAsync();
        await check.RunStartupSlicesAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Points the files root at <paramref name="root"/> without moving any file, as a files-root move's switch writes it
    /// (settings saves keep the files root), and opens the library again (no repair) so the session uses it.
    /// </summary>
    public async Task PointFilesRootAsync(string root)
    {
        await LibrarySessionTests.SetFilesRootRowAsync(Session, root);
        var libraryRoot = Session.Layout.LibraryRoot;
        var files = Session.Files;
        await CloseAsync();
        Session = await LibrarySession.OpenAsync(libraryRoot, Clock, files);
        NearMatch = new NearMatchIndex(Session.Db, Session.Clock);
        Pipeline = new ImportPipeline(Session, _services, NearMatch, Quarantined);
        _closed = false;
    }

    /// <summary>
    /// Every row's file is where its status says and holds the row's bytes (SHA-256), and the row's SHA-256 is known as
    /// <c>in_library</c> for it; every <c>in_library</c> SHA-256 names a row with those bytes (so purged bytes are not); no
    /// stored or trashed file lacks a row; staging holds exactly the Import review items' files, each with the item's bytes;
    /// every <c>in_trash</c> item names its match (the file, or the hash once purged); there are no findings.
    /// </summary>
    public void AssertConsistent()
    {
        var layout = Session.Layout;
        var expected = new HashSet<string>(StringComparer.Ordinal);
        var review = new HashSet<string>(StringComparer.Ordinal);
        using var c = Session.Db.OpenReader();
        using (var cmd = c.Cmd("""
                   SELECT f.id, f.sha256, f.ext, f.status, k.status, k.file_id FROM files f
                     LEFT JOIN known_hashes k ON k.algo='sha256' AND k.hash=f.sha256
                    WHERE f.storage='store'
                   """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var id = r.GetInt64(0);
                var sha = Hash256.FromBytes((byte[])r[1]);
                var path = r.GetString(3) == "trashed" ? layout.TrashPath(sha, r.GetString(2)) : layout.StoredPath(sha, r.GetString(2));
                Assert.True(File.Exists(path), $"missing {path}");
                Assert.Equal(sha, HashFile(path));
                Assert.Equal(("in_library", (long?)id), (r.GetStringOrNull(4), r.GetInt64OrNull(5)));
                expected.Add(Path.GetFullPath(path));
            }
        }

        using (var cmd = c.Cmd("""
                   SELECT k.file_id, f.id FROM known_hashes k LEFT JOIN files f ON f.sha256=k.hash
                    WHERE k.algo='sha256' AND k.status='in_library'
                   """))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                Assert.NotNull(r.GetInt64OrNull(1));   // purged bytes are no longer in_library
                Assert.Equal(r.GetInt64OrNull(1), r.GetInt64OrNull(0));
            }
        }

        // An in_trash hold names the trashed file it matched or, once that is purged, the purged bytes' SHA-256.
        Assert.Equal(0L, (long)c.Cmd("SELECT count(*) FROM import_review WHERE kind='in_trash' AND match_file_id IS NULL AND match_hash IS NULL").RunScalar()!);
        using (var cmd = c.Cmd("SELECT staged_name, sha256 FROM import_review"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                review.Add(r.GetString(0));
                var held = Path.Combine(layout.StagingDir, r.GetString(0));
                Assert.True(File.Exists(held), $"held file missing: {r.GetString(0)}");
                Assert.Equal(Hash256.FromBytes((byte[])r[1]), HashFile(held));
            }
        }

        var staging = Path.GetFullPath(layout.StagingDir);
        foreach (var file in Directory.EnumerateFiles(layout.FilesRoot, "*", SearchOption.AllDirectories).Select(Path.GetFullPath))
        {
            if (file == Path.GetFullPath(Path.Combine(layout.FilesRoot, ".curio-library"))) continue;   // the folder's mark, not a file of the library
            if (Path.GetDirectoryName(file) == staging) Assert.Contains(Path.GetFileName(file), review);
            else Assert.Contains(file, expected);
        }

        var findings = new List<string>();
        using (var cmd = c.Cmd("SELECT kind, path, detail FROM findings"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) findings.Add($"{r.GetString(0)} {r.GetStringOrNull(1)} {r.GetStringOrNull(2)}");
        }

        Assert.Empty(findings);
    }

    private static Hash256 HashFile(string path)
    {
        using var s = File.OpenRead(path);
        return Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(s));
    }

    /// <summary>The files folder as an older library (or a user's clean-up) leaves it: without its mark.</summary>
    public void ForgetMarker() => File.Delete(Path.Combine(Session.Layout.FilesRoot, ".curio-library"));

    public string Src(string name) => Path.Combine(SrcDir, name);

    public string[] Staging() => Directory.GetFiles(Session.Layout.StagingDir);

    public long Count(string sql)
    {
        using var c = Session.Db.OpenReader();
        return (long)c.Cmd(sql).RunScalar()!;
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

    /// <summary>
    /// Closes the library in the order the app does: the pipeline (its imports have finished), the near-match index (it
    /// waits for a load that an import's lease started), then the session. <see cref="DisposeAsync"/> closes it if this did not.
    /// </summary>
    public async Task CloseAsync()
    {
        _closed = true;
        await Pipeline.DisposeAsync();
        await NearMatch.DisposeAsync();
        await Session.DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (!_closed) await CloseAsync();
        _tmp.Dispose();
    }
}
