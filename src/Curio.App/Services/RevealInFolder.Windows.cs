using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Curio.App.Services;

public static partial class RevealInFolder
{
    private const uint CoinitApartmentThreaded = 0x2;   // objbase.h
    private static readonly TimeSpan ShellWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Opens the folder of <paramref name="path"/> with that file selected (<c>SHOpenFolderAndSelectItems</c>), on a
    /// short-lived STA thread of its own, as the shell needs COM. Never throws for a shell error: it is traced and answers
    /// <see cref="ShellSelect.Failed"/>.
    /// </summary>
    [SupportedOSPlatform("windows")]
    internal static ShellSelect SelectInShell(string path)
    {
        var result = ShellSelect.Failed;
        var thread = new Thread(() => result = SelectOnSta(path)) { IsBackground = true, Name = "Show in folder" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (thread.Join(ShellWait)) return result;
        Trace.TraceWarning($"Show in folder: the shell has not answered for '{path}'.");
        return ShellSelect.TimedOut;
    }

    // The thread's whole body: nothing may escape it (an unhandled exception on a thread ends the process).
    private static ShellSelect SelectOnSta(string path)
    {
        try
        {
            // S_FALSE when the runtime has already made this an STA thread; either way it is balanced by CoUninitialize.
            var hr = CoInitializeEx(0, CoinitApartmentThreaded);
            if (hr < 0) return Fail(hr, "CoInitializeEx", path);
            try
            {
                hr = SHParseDisplayName(path, 0, out var item, 0, out _);
                if (hr < 0) return Fail(hr, "SHParseDisplayName", path);
                try
                {
                    // With no child items, the item itself is selected in its parent folder.
                    hr = SHOpenFolderAndSelectItems(item, 0, 0, 0);
                    return hr < 0 ? Fail(hr, "SHOpenFolderAndSelectItems", path) : ShellSelect.Shown;
                }
                finally
                {
                    Marshal.FreeCoTaskMem(item);
                }
            }
            finally
            {
                CoUninitialize();
            }
        }
        catch (Exception e)
        {
            Trace.TraceWarning($"Show in folder: the shell could not show '{path}': {e}");
            return ShellSelect.Failed;
        }
    }

    private static ShellSelect Fail(int hr, string call, string path)
    {
        Trace.TraceWarning($"Show in folder: {call} failed with 0x{hr:X8} for '{path}'.");
        return ShellSelect.Failed;
    }

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string pszName, nint pbc, out nint ppidl, uint sfgaoIn, out uint psfgaoOut);

    [LibraryImport("shell32.dll")]
    private static partial int SHOpenFolderAndSelectItems(nint pidlFolder, uint cidl, nint apidl, uint dwFlags);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
}
