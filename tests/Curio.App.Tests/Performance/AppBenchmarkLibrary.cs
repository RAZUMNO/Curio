using System.Diagnostics;
using Curio.App.Services;
using Curio.Data.Library;
using Curio.Data.Tests.Performance;

namespace Curio.App.Tests.Performance;

/// <summary>The benchmarks of this assembly share one library and run one at a time.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AppBenchmarkCollection : ICollectionFixture<AppBenchmarkLibrary>
{
    public const string Name = "App benchmarks";
}

/// <summary>
/// A 500,000-file library with every stored file on disk (sparse), so that the start-up check finds nothing missing. Its
/// only backup is two days old: a daily one is due. With <c>CURIO_BENCH_TAGS=1</c> it has the tags of
/// <see cref="SyntheticTags"/> too, and with <c>CURIO_BENCH_FOLDERS=1</c> the folders of <see cref="SyntheticFolders"/>
/// (docs/benchmarks/m2-tags.md).
/// </summary>
public sealed class AppBenchmarkLibrary : IAsyncLifetime
{
    public const int Files = 500_000;

    private readonly string _folder = Directory.CreateTempSubdirectory("curio-bench-app-").FullName;

    public string Root => Path.Combine(_folder, "lib");

    public string Folder => _folder;

    public double GeneratedSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var sw = Stopwatch.StartNew();
        await SyntheticLibrary.CreateAsync(Root, Files, seed: 25, storedFiles: true,
            tags: Environment.GetEnvironmentVariable("CURIO_BENCH_TAGS") == "1",
            folders: Environment.GetEnvironmentVariable("CURIO_BENCH_FOLDERS") == "1");
        GeneratedSeconds = sw.Elapsed.TotalSeconds;
        // Opened by this version once: what is measured is an ordinary start, not the first one after an update, which
        // backs the library up first.
        var platform = PlatformFactory.CreateDefault();
        await using (await LibrarySession.OpenAsync(Root, platform.Clock, platform.Files, () => { }, AppVersion.Text)) { }
        _oldBackups = Backups();
    }

    private string[] _oldBackups = [];

    public string[] Backups() => Directory.GetFiles(Path.Combine(Root, "backups"));

    /// <summary>Removes the backups made since the library was generated: a daily one is due again.</summary>
    public void MakeBackupDue()
    {
        foreach (var path in Backups().Except(_oldBackups)) File.Delete(path);
    }

    /// <summary>Drops the databases from the OS cache.</summary>
    public void DropFromCache() => Measure.DropFromCache(
        [.. new[] { "library.db", "library.db-wal", "thumbs.db", "thumbs.db-wal" }.Select(n => Path.Combine(Root, n))]);

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }
}
