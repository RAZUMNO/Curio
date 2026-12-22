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
