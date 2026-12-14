using TagSystem.Core.Import;

namespace TagSystem.Media.Tests;

/// <summary>
/// A decode marker that logs "enter" and "exit" in order and can run a callback with the key on either; shared by the
/// analysis and thumbnail tests.
/// </summary>
internal sealed class RecordingMarker(Action<string>? onEnter = null, Action<string>? onExit = null) : IDecodeMarker
{
    public List<string> Log { get; } = [];

    /// <summary>Markers entered and not yet left.</summary>
    public int Open => Log.Count(l => l == "enter") - Log.Count(l => l == "exit");

    public IDisposable Enter(string key)
    {
        Log.Add("enter");
        onEnter?.Invoke(key);
        return new Exit(this, key, onExit);
    }

    private sealed class Exit(RecordingMarker owner, string key, Action<string>? onExit) : IDisposable
    {
        public void Dispose()
        {
            owner.Log.Add("exit");
            onExit?.Invoke(key);
        }
    }
}
