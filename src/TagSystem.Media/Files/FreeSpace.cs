using System.Runtime.InteropServices;
using TagSystem.Core.Files;

namespace TagSystem.Media.Files;

/// <summary>
/// Free bytes available to the user on the volume holding a directory (spec §9.1), measured at the directory itself (or
/// its nearest existing parent), so a library on a mounted volume is measured there and not at the root. Returns
/// <see cref="long.MaxValue"/> when the volume cannot be queried: the check only pauses imports early, and a real
/// disk-full error still pauses them.
/// </summary>
public sealed partial class FreeSpace : IFreeSpace
{
    public long AvailableBytes(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        var dir = NearestExisting(Path.GetFullPath(directory));
        if (dir is null) return long.MaxValue;
        if (OperatingSystem.IsWindows())
        {
            // Works for drive letters and UNC paths; a UNC path needs the trailing backslash.
            var query = Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar;
            return GetDiskFreeSpaceExW(query, out var free, out _, out _) ? (long)Math.Min(free, long.MaxValue) : long.MaxValue;
        }

        try
        {
            return new DriveInfo(dir).AvailableFreeSpace;   // on Unix this is statvfs of the given path, i.e. of its mount
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return long.MaxValue;
        }
    }

    private static string? NearestExisting(string fullPath)
    {
        for (var d = fullPath; !string.IsNullOrEmpty(d); d = Path.GetDirectoryName(d))
        {
            if (Directory.Exists(d)) return d;
        }

        return null;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceExW(string directory, out ulong freeBytesAvailableToCaller, out ulong totalBytes, out ulong totalFreeBytes);
}
