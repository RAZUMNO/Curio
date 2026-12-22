namespace Curio.Data.Tests.Performance;

/// <summary>The benchmarks of this assembly run one at a time: a timing with another one running beside it says nothing.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class BenchmarkCollection
{
    public const string Name = "Benchmarks";
}

/// <summary>As <see cref="BenchmarkCollection"/>, for the benchmarks that share one 500,000-file library.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class SearchBenchmarkCollection : ICollectionFixture<SearchBenchmarkLibrary>
{
    public const string Name = "Search benchmarks";
}

/// <summary>As <see cref="BenchmarkCollection"/>, for the benchmarks that share one library with tags.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class TagBenchmarkCollection : ICollectionFixture<TagBenchmarkLibrary>
{
    public const string Name = "Tag benchmarks";
}

/// <summary>One 500,000-file library with 15 million tag rows for every tag benchmark. Each benchmark undoes what it changes.</summary>
public sealed class TagBenchmarkLibrary : IAsyncLifetime
{
    public const int Files = 500_000;

    private readonly string _folder = Directory.CreateTempSubdirectory("curio-bench-tags-").FullName;

    public string Root => Path.Combine(_folder, "lib");

    public double GeneratedSeconds { get; private set; }

    public async ValueTask InitializeAsync()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await SyntheticLibrary.CreateAsync(Root, Files, seed: 25, storedFiles: false, tags: true);
        GeneratedSeconds = sw.Elapsed.TotalSeconds;
    }

    public ValueTask DisposeAsync()
    {
        Directory.Delete(_folder, recursive: true);
        return ValueTask.CompletedTask;
    }
}
