using System.Runtime.InteropServices;
using Curio.Core.Files;
using Microsoft.Win32.SafeHandles;

namespace Curio.Media.Files;

/// <summary>
/// On Windows the name the system gives an open handle to the folder, with the volume as its GUID: it sees through subst,
/// junctions, 8.3 names, and mapped drives (which come out as their share). Elsewhere the real path.
/// </summary>
public sealed partial class FinalPaths : IFinalPaths
{
    public string? Final(string directory)
    {
        ArgumentNullException.ThrowIfNull(directory);
        try
        {
            if (!OperatingSystem.IsWindows()) return RealPaths.Real(directory);
            if (Open(Path.GetFullPath(directory), VolumeGuid) is { } final) return final;
            // A network share has no volume GUID. An administrative share of this computer is its drive again.
            if (Open(Path.GetFullPath(directory), VolumeDos) is not { } dos) return null;
            return LocalDrivePath(dos, Environment.MachineName) is { } local ? Open(local, VolumeGuid) ?? dos : dos;
        }
        catch (Exception e) when (e is ArgumentException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>\\?\UNC\localhost\c$\x</c> (or this computer's name) as <c>c:\x</c>; null for every other path.</summary>
    internal static string? LocalDrivePath(string final, string machine)
    {
        const string Unc = @"\\?\UNC\";
        if (!final.StartsWith(Unc, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = final[Unc.Length..].Split('\\', 3);
        if (parts.Length < 2 || parts[1] is not [var drive, '$'] || !char.IsAsciiLetter(drive)) return null;
        var here = parts[0] is "127.0.0.1" || parts[0].Equals("localhost", StringComparison.OrdinalIgnoreCase)
                                           || parts[0].Equals(machine, StringComparison.OrdinalIgnoreCase);
        return here ? $@"{drive}:\{(parts.Length == 3 ? parts[2] : "")}" : null;
    }

    // dwShareMode: read, write and delete, so that looking never stands in anyone's way.
    private const uint ShareAll = 0x1 | 0x2 | 0x4;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;   // FILE_FLAG_BACKUP_SEMANTICS: needed to open a folder
    private const uint VolumeDos = 0x0, VolumeGuid = 0x1;   // both with FILE_NAME_NORMALIZED (0)

    // Null when the folder cannot be opened or has no name of that kind.
    private static string? Open(string fullPath, uint kind)
    {
        // Access 0: only the name is asked for.
        using var handle = CreateFile(NativeMove.ToExtendedLength(fullPath), 0, ShareAll, 0, OpenExisting, BackupSemantics, 0);
        if (handle.IsInvalid) return null;
        var buffer = new char[512];
        while (true)
        {
            // The length without the final null; when the buffer is too small, the size needed with it; 0 on failure.
            var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, kind);
            if (length == 0) return null;
            if (length < buffer.Length) return new string(buffer, 0, (int)length);
            buffer = new char[length];
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(
        string name, uint access, uint share, nint securityAttributes, uint creation, uint flagsAndAttributes, nint templateFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);
}
