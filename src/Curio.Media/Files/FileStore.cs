using Curio.Core.Files;

namespace Curio.Media.Files;

/// <summary>Library file access with sharing-violation retries (frame ST-2).</summary>
public class FileStore(int retries = 5, int baseDelayMs = 50) : IFileStore
{
    private readonly int _retries = retries is >= 0 and <= 10 ? retries : throw new ArgumentOutOfRangeException(nameof(retries));
    private readonly int _baseDelayMs = baseDelayMs >= 0 ? baseDelayMs : throw new ArgumentOutOfRangeException(nameof(baseDelayMs));

    private const int SharingViolation = unchecked((int)0x80070020);
    private const int LockViolation = unchecked((int)0x80070021);

    public Stream OpenRead(string path) => Retry(() =>
        new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1 << 16, FileOptions.SequentialScan));

    public Stream CreateNew(string path) => Retry(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
    });

    public void Flush(Stream stream)
    {
        if (stream is not FileStream fs) throw new ArgumentException("Only file streams can be flushed to disk.", nameof(stream));
        fs.Flush(flushToDisk: true);
    }

    public void MoveAtomic(string from, string to)
    {
        var fullFrom = Path.GetFullPath(from);
        var fullTo = Path.GetFullPath(to);
        if (!File.Exists(fullFrom)) throw new FileNotFoundException($"Cannot move '{fullFrom}': source does not exist.", fullFrom);

        var targetDir = Path.GetDirectoryName(fullTo)!;
        var firstCreated = FirstMissingAncestor(targetDir);
        try
        {
            Retry(() =>
            {
                Directory.CreateDirectory(targetDir);
                MoveCore(fullFrom, fullTo);
                return 0;
            });
        }
        catch
        {
            RemoveEmptyDirectories(targetDir, firstCreated);
            throw;
        }
    }

    /// <summary>Same-volume rename that fails if the target exists; overridable for fault injection in tests.</summary>
    protected virtual void MoveCore(string from, string to) => NativeMove.Move(from, to);

    public void Delete(string path) => Retry(() => { File.Delete(path); return 0; });

    public bool Exists(string path) => File.Exists(path);

    public FileStat? Stat(string path)
    {
        var fi = new FileInfo(path);
        return fi.Exists ? new FileStat(path, fi.Length, ToUnixMs(fi)) : null;
    }

    public IEnumerable<FileStat> Enumerate(string directory)
    {
        if (!Directory.Exists(directory)) yield break;
        // IgnoreInaccessible would make a folder that cannot be read look empty.
        var options = new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = false, IgnoreInaccessible = false };
        foreach (var fi in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            if (Links.IsLink(fi.FullName, fi.Attributes)) continue;
            yield return new FileStat(fi.FullName, fi.Length, ToUnixMs(fi));
        }
    }

    public IEnumerable<string> EnumerateEntries(string directory)
    {
        if (!Directory.Exists(directory)) return [];
        var options = new EnumerationOptions { AttributesToSkip = 0, RecurseSubdirectories = false, IgnoreInaccessible = false };
        return Directory.EnumerateFileSystemEntries(directory, "*", options);
    }

    public bool IsLink(string path)
    {
        var attributes = new FileInfo(path).Attributes;   // the entry's own (a link is not followed); −1 when nothing is there
        return (int)attributes != -1 && Links.IsLink(path, attributes);
    }

    public void EnsureDirectory(string directory) => Directory.CreateDirectory(directory);

    private static long ToUnixMs(FileInfo fi) => new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();

    private static string? FirstMissingAncestor(string dir)
    {
        string? missing = null;
        for (var d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)) missing = d;
        return missing;
    }

    // Removes only directories this call created, and only while they are empty.
    private static void RemoveEmptyDirectories(string leaf, string? firstCreated)
    {
        if (firstCreated is null) return;
        try
        {
            for (var d = leaf; d is not null && d.Length >= firstCreated.Length; d = Path.GetDirectoryName(d))
            {
                Directory.Delete(d, recursive: false);
                if (d == firstCreated) break;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private T Retry<T>(Func<T> op)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return op();
            }
            // Only Windows reports these HRESULTs; no Linux errno maps to them, so retries are a Windows behaviour.
            catch (IOException e) when ((e.HResult == SharingViolation || e.HResult == LockViolation) && attempt < _retries)
            {
                var delay = Math.Min((long)_baseDelayMs << attempt, 30_000);
                Thread.Sleep((int)delay + Random.Shared.Next(0, _baseDelayMs / 2 + 1)); // small bounded jitter
            }
        }
    }
}
