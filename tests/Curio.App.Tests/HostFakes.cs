using System.Collections.Concurrent;
using Microsoft.Data.Sqlite;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Core.Time;
using Curio.Data.Tests;
using Curio.Media.Files;
using Curio.Media.Platform;
using Curio.Media.Video;

namespace Curio.App.Tests;

/// <summary>A clock the test moves.</summary>
public sealed class FakeClock(long now) : IClock
{
    private long _now = now;

    public long NowMs => Interlocked.Read(ref _now);

    public void Advance(TimeSpan by) => Interlocked.Add(ref _now, (long)by.TotalMilliseconds);
}

/// <summary>Returns the configured hit for a path (compared as given) and records every path it was asked about.</summary>
public sealed class FakeSyncDetector : ISyncFolderDetector
{
    private readonly ConcurrentQueue<string> _asked = new();

    public Dictionary<string, SyncFolderHit> Hits { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> Asked => [.. _asked];

    public SyncFolderHit? Detect(string path)
    {
        _asked.Enqueue(path);
        return Hits.TryGetValue(path, out var hit) ? hit : null;
    }
}

/// <summary>An <see cref="IProgress{T}"/> that records on the reporting thread, at once (<see cref="Progress{T}"/> posts).</summary>
public sealed class RecordingProgress : IProgress<OpenStage>
{
    private readonly ConcurrentQueue<(OpenStage Stage, int Thread)> _reports = new();

    public IReadOnlyList<OpenStage> Stages => [.. _reports.Select(r => r.Stage)];

    public IReadOnlyList<int> Threads => [.. _reports.Select(r => r.Thread)];

    public void Report(OpenStage value) => _reports.Enqueue((value, Environment.CurrentManagedThreadId));
}

/// <summary>Collects the step names a host reports (<see cref="HostOptions.Step"/>) and can run a check or a fault at a step.</summary>
public sealed class StepLog
{
    private readonly ConcurrentQueue<string> _steps = new();
    private readonly ConcurrentDictionary<string, Action> _at = new();

    public IReadOnlyList<string> Steps => [.. _steps];

    /// <summary>Runs <paramref name="action"/> (it may throw) when the step <paramref name="name"/> is reported.</summary>
    public void At(string name, Action action) => _at[name] = action;

    public void Record(string name)
    {
        _steps.Enqueue(name);
        if (_at.TryGetValue(name, out var action)) action();
    }
}

/// <summary>A temp folder with one library path in it, and the fake platform a host opens it with.</summary>
internal sealed class HostFixture : IDisposable
{
    public HostFixture()
    {
        Tmp = new TempDir();
        Root = Path.Combine(Tmp.Path, "lib");
        AppFolder = Path.Combine(Tmp.Path, "app");
        Directory.CreateDirectory(AppFolder);
        EmptyFfmpegFolder = Path.Combine(Tmp.Path, "no-ffmpeg");
        Directory.CreateDirectory(EmptyFfmpegFolder);
    }

    public TempDir Tmp { get; }

    public string Root { get; }

    public string AppFolder { get; }

    public string EmptyFfmpegFolder { get; }

    public FakeClock Clock { get; } = new(1_700_000_000_000);

    public FakeSyncDetector Sync { get; } = new();

    public string FilesRoot => Path.Combine(Root, "files");

    public string DecodingDir => Path.Combine(Root, ".decoding");

    /// <summary>
    /// The platform services this fixture's hosts are built on. Built once and handed out again: a host's restore and reopen go
    /// through the very same file store, recycle bin and sync detector, so nothing in the folder is opened twice.
    /// </summary>
    private PlatformServices? _platform;

    public PlatformServices Platform(IFileStore? files = null) =>
        files is null ? _platform ??= new PlatformServices(Clock, new FileStore(), new UnsupportedRecycleBin(), Sync, new FreeSpace(), AppFolder)
            : new PlatformServices(Clock, files, new UnsupportedRecycleBin(), Sync, new FreeSpace(), AppFolder);

    /// <summary>ffmpeg that is not there (<see cref="FfmpegStatus.Missing"/>): no test depends on the machine's ffmpeg unless it asks.</summary>
    public FfmpegTools NoFfmpeg() => FfmpegTools.Locate(EmptyFfmpegFolder, null);

    public HostOptions Options(StepLog? steps = null) => new() { Ffmpeg = NoFfmpeg(), Step = steps is null ? null : steps.Record };

    public Task<LibraryHost> OpenAsync(bool create = false, HostOptions? options = null, IFileStore? files = null, IProgress<OpenStage>? progress = null) =>
        LibraryHost.OpenAsync(new HostOpenRequest(Root, create), Platform(files), progress ?? new RecordingProgress(),
            TestContext.Current.CancellationToken, options ?? Options());

    /// <summary>Creates the library and closes it again.</summary>
    public async Task CreateAndCloseAsync(HostOptions? options = null)
    {
        await using var host = await OpenAsync(create: true, options);
    }

    /// <summary>Opens the library without creating it; the caller disposes it.</summary>
    public Task<LibraryHost> Open(HostOpenRequest request, IProgress<OpenStage>? progress = null) =>
        LibraryHost.OpenAsync(request, Platform(), progress ?? new RecordingProgress(),
            TestContext.Current.CancellationToken, Options());

    /// <summary>Opens this fixture's library through a request the shell built.</summary>
    public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage>? progress = null) =>
        Open(request, progress);

    /// <summary>Runs <paramref name="sql"/> on the closed library's database (no pooling: nothing stays open).</summary>
    public void Sql(string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(Root, "library.db"), Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    /// <summary>The first column of every row of <paramref name="sql"/>, read from the database file read-only.</summary>
    public List<string> Rows(string sql)
    {
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(Root, "library.db"), Pooling = false, Mode = SqliteOpenMode.ReadOnly }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read()) rows.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture)!);
        return rows;
    }

    public void Dispose() => Tmp.Dispose();
}
