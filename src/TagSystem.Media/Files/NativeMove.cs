using System.Runtime.InteropServices;

namespace TagSystem.Media.Files;

/// <summary>
/// Atomic, same-volume, no-overwrite rename. File.Move(overwrite: false) is neither atomic against a
/// concurrent creator on every filesystem nor volume-bound (it copies across volumes), so call the OS directly.
/// </summary>
internal static partial class NativeMove
{
    private const int AtFdCwd = -100;
    private const uint RenameNoReplace = 1;
    private const int Enoent = 2, Eexist = 17, Exdev = 18, Einval = 22, Enosys = 38;

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string from, string to, uint flags);

    [LibraryImport("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int RenameAt2(int oldDir, string from, int newDir, string to, uint flags);

    [LibraryImport("libc", EntryPoint = "link", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Link(string from, string to);

    [LibraryImport("libc", EntryPoint = "unlink", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int Unlink(string path);

    public static void Move(string from, string to)
    {
        if (OperatingSystem.IsWindows())
        {
            // Flags 0: no MOVEFILE_REPLACE_EXISTING, no MOVEFILE_COPY_ALLOWED.
            if (!MoveFileEx(from, to, 0))
            {
                var err = Marshal.GetLastPInvokeError();
                throw new IOException($"Cannot move '{from}' to '{to}': {Marshal.GetPInvokeErrorMessage(err)}", unchecked((int)(0x80070000u | (uint)err)));
            }

            return;
        }

        if (TryRenameNoReplace(from, to, out var errno)) return;
        if (errno is Enosys or Einval)
        {
            LinkThenUnlink(from, to);
            return;
        }

        Throw(from, to, errno);
    }

    private static bool TryRenameNoReplace(string from, string to, out int errno)
    {
        try
        {
            if (RenameAt2(AtFdCwd, from, AtFdCwd, to, RenameNoReplace) == 0) { errno = 0; return true; }
            errno = Marshal.GetLastPInvokeError();
        }
        catch (EntryPointNotFoundException)
        {
            errno = Enosys;
        }

        return false;
    }

    // Fallback for kernels/filesystems without RENAME_NOREPLACE: link() fails with EEXIST instead of replacing.
    private static void LinkThenUnlink(string from, string to)
    {
        if (Link(from, to) != 0) Throw(from, to, Marshal.GetLastPInvokeError());
        if (Unlink(from) != 0)
        {
            var err = Marshal.GetLastPInvokeError();
            _ = Unlink(to);
            Throw(from, to, err);
        }
    }

    private static void Throw(string from, string to, int errno)
    {
        var message = $"Cannot move '{from}' to '{to}': {Marshal.GetPInvokeErrorMessage(errno)}";
        throw errno switch
        {
            Enoent => new FileNotFoundException(message, from),
            Eexist => new IOException(message),
            Exdev => new IOException(message),
            _ => new IOException(message, errno),
        };
    }
}
