namespace TagSystem.Data.Library;

public sealed class LibraryInUseException(string root) : Exception($"The library at {root} is already open.");

/// <summary>
/// Exclusive handle on library.lock (spec §3). It is an OS-level share-none open (Windows) / flock (Linux), so the OS
/// releases it when the process dies and a stale file left by a crash never blocks opening.
/// </summary>
public sealed class LibraryLock : IDisposable
{
    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;
    private const int PosixWouldBlock = 11;   // EAGAIN on Linux (flock contention surfaces as the raw errno); macOS uses 35 but is not a target

    private readonly FileStream _stream;
    private LibraryLock(FileStream s) => _stream = s;

    public static LibraryLock Acquire(string lockPath)
    {
        try
        {
            return new LibraryLock(new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None));
        }
        catch (IOException e) when (IsContention(e))
        {
            throw new LibraryInUseException(Path.GetDirectoryName(lockPath)!);
        }
    }

    private static bool IsContention(IOException e) => OperatingSystem.IsWindows()
        ? (e.HResult & 0xFFFF) is ErrorSharingViolation or ErrorLockViolation
        : e.HResult == PosixWouldBlock;

    public void Dispose() => _stream.Dispose();
}
