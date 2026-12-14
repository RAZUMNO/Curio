using System.Collections.Concurrent;
using System.Diagnostics;

namespace TagSystem.TestSupport;

/// <summary>
/// Collects trace output. Trace listeners are global, so tests running in parallel see each other's lines: filter by
/// something unique to the test (a path, a marker string). <see cref="Attach"/> adds it to <see cref="Trace.Listeners"/>;
/// disposing removes it (a no-op when it was never added).
/// </summary>
public sealed class CapturingTraceListener : TraceListener
{
    public ConcurrentQueue<string> Lines { get; } = new();

    /// <summary>A new listener, already added to <see cref="Trace.Listeners"/> until it is disposed.</summary>
    public static CapturingTraceListener Attach()
    {
        var listener = new CapturingTraceListener();
        Trace.Listeners.Add(listener);
        return listener;
    }

    public override void Write(string? message) => Lines.Enqueue(message ?? "");

    public override void WriteLine(string? message) => Lines.Enqueue(message ?? "");

    protected override void Dispose(bool disposing)
    {
        Trace.Listeners.Remove(this);
        base.Dispose(disposing);
    }
}
