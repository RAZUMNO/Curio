using TagSystem.Core.Import;
using TagSystem.Core.Library;

namespace TagSystem.Data.Maintenance;

/// <summary>Poison-file markers (spec §9.3): a process crash leaves the file behind; no fsync needed.</summary>
public sealed class QuarantineMarkers(LibraryLayout layout) : IDecodeMarker
{
    public IDisposable Enter(string key)
    {
        Directory.CreateDirectory(layout.DecodingDir);
        var path = Path.Combine(layout.DecodingDir, $"{Environment.CurrentManagedThreadId}-{Guid.NewGuid():N}.marker");
        File.WriteAllText(path, key);
        return new Marker(path);
    }

    /// <summary>Returns the keys of markers left by a crashed process and deletes them. Call once at start-up.</summary>
    public IReadOnlyList<string> CollectLeftovers()
    {
        if (!Directory.Exists(layout.DecodingDir)) return [];
        var keys = new List<string>();
        foreach (var f in Directory.GetFiles(layout.DecodingDir, "*.marker"))
        {
            var text = File.ReadAllText(f);
            if (text.Length > 0) keys.Add(text);
            File.Delete(f);
        }

        return keys;
    }

    private sealed class Marker(string path) : IDisposable
    {
        public void Dispose() => File.Delete(path);   // File.Delete does not throw when the file is already gone
    }
}
