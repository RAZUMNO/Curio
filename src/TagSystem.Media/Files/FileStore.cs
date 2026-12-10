using TagSystem.Core.Files;

namespace TagSystem.Media.Files;

/// <summary>Library file access with sharing-violation retries (frame ST-2).</summary>
public class FileStore(int retries = 5, int baseDelayMs = 50) : IFileStore
{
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
        if (stream is FileStream fs) fs.Flush(flushToDisk: true);
        else stream.Flush();
    }

    public void MoveAtomic(string from, string to) => Retry(() =>
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        MoveCore(from, to);
        return 0;
    });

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
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = false };
        foreach (var fi in new DirectoryInfo(directory).EnumerateFiles("*", options))
        {
            yield return new FileStat(fi.FullName, fi.Length, ToUnixMs(fi));
        }
    }

    public void EnsureDirectory(string directory) => Directory.CreateDirectory(directory);

    private static long ToUnixMs(FileInfo fi) => new DateTimeOffset(fi.LastWriteTimeUtc).ToUnixTimeMilliseconds();

    private T Retry<T>(Func<T> op)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return op();
            }
            catch (IOException e) when ((e.HResult == SharingViolation || e.HResult == LockViolation) && attempt < retries)
            {
                Thread.Sleep(baseDelayMs << attempt);
            }
        }
    }
}
