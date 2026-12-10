namespace TagSystem.Core.Jobs;

/// <summary>Shared throttles for job handlers: two disk slots and one CPU slot per core. One instance per pipeline, never global.</summary>
public sealed class ResourceGates : IDisposable
{
    public SemaphoreSlim Io { get; } = new(2, 2);

    public SemaphoreSlim Cpu { get; } = new(Environment.ProcessorCount, Environment.ProcessorCount);

    public void Dispose()
    {
        Io.Dispose();
        Cpu.Dispose();
    }
}
