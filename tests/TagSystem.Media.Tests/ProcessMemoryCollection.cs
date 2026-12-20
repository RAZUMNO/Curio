namespace TagSystem.Media.Tests;

/// <summary>
/// Tests that assert on process-wide memory (the GC heap of the whole test process) run here, alone: xunit starts a
/// collection with parallelization disabled only after every parallel collection has finished, and runs nothing beside it.
/// Run in parallel, such a test also measures the buffers of whatever other tests are running at that moment (fix round 5:
/// the SVG pre-scan tests' multi-megabyte inputs pushed the 256 MiB guard of the long-animation pixel hash over its limit).
/// Running alone is not enough on its own: what earlier tests leave alive still counts, so large test inputs are built with
/// <see cref="TestText"/>, which keeps them out of the shared array pool.
/// </summary>
[CollectionDefinition(nameof(ProcessMemoryCollection), DisableParallelization = true)]
public sealed class ProcessMemoryCollection;
