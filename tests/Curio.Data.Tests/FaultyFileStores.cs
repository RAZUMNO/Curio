using Curio.Core.Files;
using Curio.Media.Files;

namespace Curio.Data.Tests;

/// <summary>Injects failures into <see cref="FileStore.MoveAtomic"/> through its overridable core.</summary>
public sealed class MoveFaultStore(Func<string, string, Exception?> fault) : FileStore(retries: 0, baseDelayMs: 0)
{
    protected override void MoveCore(string from, string to)
    {
        if (fault(from, to) is { } e) throw e;
        base.MoveCore(from, to);
    }
}

/// <summary>Delegates to a real store but throws from <see cref="EnsureDirectory"/> for matching directories.</summary>
public sealed class EnsureDirectoryFaultStore(Func<string, bool> fails) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);

    public void EnsureDirectory(string directory)
    {
        if (fails(directory)) throw new IOException("injected EnsureDirectory failure");
        _inner.EnsureDirectory(directory);
    }
}

/// <summary>Delegates to a real store and runs <c>beforeDelete</c> with the path before every <see cref="Delete"/>.</summary>
public sealed class DeleteHookStore(Action<string> beforeDelete) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public void Delete(string path)
    {
        beforeDelete(path);
        _inner.Delete(path);
    }
}

/// <summary>Delegates to a real store and runs <c>beforeExists</c> with the path before every <see cref="Exists"/>.</summary>
public sealed class ExistsHookStore(Action<string> beforeExists) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public bool Exists(string path)
    {
        beforeExists(path);
        return _inner.Exists(path);
    }
}

/// <summary>Delegates to a real store and runs <c>beforeOpenRead</c> with the path before every <see cref="OpenRead"/> (it may throw).</summary>
public sealed class OpenReadHookStore(Action<string> beforeOpenRead) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public Stream OpenRead(string path)
    {
        beforeOpenRead(path);
        return _inner.OpenRead(path);
    }
}

/// <summary>Delegates to a real store and runs <c>beforeEnumerate</c> with the directory before every <see cref="Enumerate"/>.</summary>
public sealed class EnumerateHookStore(Action<string> beforeEnumerate) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public IEnumerable<FileStat> Enumerate(string directory)
    {
        beforeEnumerate(directory);
        return _inner.Enumerate(directory);
    }
}

/// <summary>Delegates to a real store and runs <c>beforeStat</c> with the path before every <see cref="Stat"/>.</summary>
public sealed class StatHookStore(Action<string> beforeStat) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public FileStat? Stat(string path)
    {
        beforeStat(path);
        return _inner.Stat(path);
    }
}

/// <summary>
/// Delegates to a real store, but <see cref="OpenRead"/> of a path for which <c>corrupt</c> returns true gives the file's bytes
/// with the first byte flipped, as a disk that does not read back what was written.
/// </summary>
public sealed class ReadCorruptingStore(Func<string, bool> corrupt) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public Stream OpenRead(string path)
    {
        if (!corrupt(path)) return _inner.OpenRead(path);
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length > 0) bytes[0] ^= 0xff;
        return new MemoryStream(bytes, writable: false);
    }
}

/// <summary>
/// Makes a real folder unlistable (Unix mode 000) until disposed, so the real <see cref="FileStore"/> meets a folder that
/// exists but cannot be read. Skips the test on Windows, and where this process lists such a folder anyway (root).
/// </summary>
public static class UnlistableFolder
{
    public static IDisposable Lock(string folder)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "needs Unix file modes");
        if (OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();   // never taken; the platform analyzer (CA1416) needs this form
        var restore = new Restore(folder, File.GetUnixFileMode(folder));
        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            _ = Directory.EnumerateFileSystemEntries(folder).Any();
        }
        catch (UnauthorizedAccessException)
        {
            return restore;
        }

        restore.Dispose();
        Assert.Skip("this process lists a folder of mode 000 (it runs as root)");
        return restore;
    }

    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    private sealed class Restore(string folder, UnixFileMode mode) : IDisposable
    {
        public void Dispose() => File.SetUnixFileMode(folder, mode);
    }
}

/// <summary>Delegates to a real store but throws from <see cref="Enumerate"/> for matching directories.</summary>
public sealed class EnumerateFaultStore(Func<string, bool> fails) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public Stream CreateNew(string path) => _inner.CreateNew(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public IEnumerable<FileStat> Enumerate(string directory) =>
        fails(directory) ? throw new IOException("injected Enumerate failure") : _inner.Enumerate(directory);
}

/// <summary>Delegates to a real store and runs <c>beforeCreate</c> with the path before every <see cref="CreateNew"/>.</summary>
public sealed class CreateHookStore(Action<string> beforeCreate) : IFileStore
{
    private readonly FileStore _inner = new();

    public Stream OpenRead(string path) => _inner.OpenRead(path);
    public void Flush(Stream stream) => _inner.Flush(stream);
    public void MoveAtomic(string from, string to) => _inner.MoveAtomic(from, to);
    public void Delete(string path) => _inner.Delete(path);
    public bool Exists(string path) => _inner.Exists(path);
    public FileStat? Stat(string path) => _inner.Stat(path);
    public IEnumerable<FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
    public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
    public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
    public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);

    public Stream CreateNew(string path)
    {
        beforeCreate(path);
        return _inner.CreateNew(path);
    }
}
