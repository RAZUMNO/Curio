using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Curio.Core.Files;

/// <summary>
/// What counts as a link: an entry that stands for another place (a symbolic link, a junction, a mount point). Windows also
/// puts the reparse point attribute on entries that are what they say they are, above all the files and folders of OneDrive and
/// other Cloud Files providers: those are not links.
/// </summary>
public static partial class Links
{
    /// <summary>The bit of a reparse tag that says the entry names another one (IsReparseTagNameSurrogate).</summary>
    private const uint NameSurrogate = 0x20000000;

    /// <summary>
    /// From an entry's attributes and its reparse tag: true for a link. A reparse point whose tag could not be read
    /// (<paramref name="tag"/> null) counts as one, so that nothing unknown is followed.
    /// </summary>
    public static bool IsLink(FileAttributes attributes, uint? tag) =>
        (attributes & FileAttributes.ReparsePoint) != 0 && (tag is not { } t || (t & NameSurrogate) != 0);

    /// <summary>
    /// The same for the entry at <paramref name="path"/> (itself, not what it points to), whose attributes are
    /// <paramref name="attributes"/>. Looking never downloads an online-only file.
    /// </summary>
    public static bool IsLink(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.ReparsePoint) == 0) return false;
        // Outside Windows only a symbolic link has the attribute.
        return !OperatingSystem.IsWindows() || IsLink(attributes, ReadTag(path));
    }

    // WIN32_FIND_DATAW: dwFileAttributes is the first field, dwReserved0 (the reparse tag) is at byte 36.
    private const int FindDataSize = 592, ReparseTagOffset = 36;

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindFirstFile(string path, [Out] byte[] data);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FindClose(nint find);

    private static uint? ReadTag(string path)
    {
        var full = Path.GetFullPath(path);
        if (!full.StartsWith(@"\\?\", StringComparison.Ordinal))
            full = full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
        var data = new byte[FindDataSize];
        var find = FindFirstFile(Path.TrimEndingDirectorySeparator(full), data);
        if (find == -1) return null;
        FindClose(find);
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(ReparseTagOffset));
    }
}
