using System.Diagnostics;
using System.Text;
using TagSystem.Core.Files;
using TagSystem.Core.Import;
using TagSystem.Core.Library;

namespace TagSystem.Data.Maintenance;

/// <summary>Poison-file markers (spec §9.3): a process crash leaves the file behind; no fsync needed.</summary>
public sealed class QuarantineMarkers(LibraryLayout layout, IFileStore files) : IDecodeMarker
{
    private const string Extension = ".marker";

    public IDisposable Enter(string key)
    {
        files.EnsureDirectory(layout.DecodingDir);
        var path = Path.Combine(layout.DecodingDir, $"{Environment.CurrentManagedThreadId}-{Guid.NewGuid():N}{Extension}");
        using (var stream = files.CreateNew(path))
        {
            stream.Write(Encoding.UTF8.GetBytes(key));
        }

        return new Marker(files, path);
    }

    /// <summary>
    /// Keys of markers left by a crashed process; deletes nothing, so a crash right after this call loses no evidence.
    /// An unreadable marker is skipped with a trace warning. Start-up order, before any decode worker starts:
    /// <see cref="ReadLeftovers"/>, record the files as quarantined in the database and commit, then
    /// <see cref="ClearLeftovers"/>. Both must run before decode workers start, or live markers would be taken for leftovers.
    /// </summary>
    public IReadOnlyList<string> ReadLeftovers()
    {
        var keys = new List<string>();
        foreach (var f in Markers())
        {
            try
            {
                using var reader = new StreamReader(files.OpenRead(f.Path), Encoding.UTF8);
                var text = reader.ReadToEnd();
                if (text.Length > 0) keys.Add(text);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"Unreadable decode marker '{f.Path}' skipped: {e.Message}");
            }
        }

        return keys;
    }

    /// <summary>Deletes every marker file. Call after the keys from <see cref="ReadLeftovers"/> are safely recorded.</summary>
    public void ClearLeftovers()
    {
        foreach (var f in Markers()) files.Delete(f.Path);
    }

    private List<FileStat> Markers() =>
        files.Enumerate(layout.DecodingDir).Where(f => f.Path.EndsWith(Extension, StringComparison.Ordinal)).ToList();

    private sealed class Marker(IFileStore files, string path) : IDisposable
    {
        public void Dispose() => files.Delete(path);   // IFileStore.Delete promises no missing-file tolerance; FileStore.Delete (File.Delete) tolerates it
    }
}
