using System.Diagnostics;
using System.Runtime.Versioning;

namespace Curio.App.Services;

/// <summary>Opens the file manager at a file or folder of the library ("Show in folder").</summary>
public static partial class RevealInFolder
{
    /// <summary>
    /// Shows <paramref name="path"/>: a file is selected in its folder, a folder is opened, and for a path that is gone its
    /// nearest existing folder is opened. Looks at the disk and may wait up to 10 seconds for the Windows shell, so call it
    /// off the UI thread. On Windows a file is selected through the shell (Explorer's command line opens a folder that was
    /// not open yet without selecting the file); the command line opens folders, and stands in when the shell fails. On
    /// Linux (development) the folder is opened with <c>xdg-open</c>, best effort.
    /// </summary>
    /// <exception cref="ArgumentException">Not a full path, or it holds a quote character.</exception>
    /// <exception cref="DirectoryNotFoundException">Neither the path nor any folder above it exists (a drive that is gone).</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">The file manager could not be started.</exception>
    public static void Show(string path)
    {
        var (target, select) = Target(path);
        if (OperatingSystem.IsWindows())
        {
            ShowOnWindows(target, select);
            return;
        }

        var start = new ProcessStartInfo("/usr/bin/xdg-open");
        start.ArgumentList.Add(select ? Path.GetDirectoryName(target)! : target);
        Start(start);
    }

    /// <summary>How asking the Windows shell to show and select a file ended.</summary>
    internal enum ShellSelect { Shown, Failed, TimedOut }

    /// <summary>
    /// Runs <paramref name="command"/> unless <paramref name="select"/> (null: there is no native step) shows the file, or
    /// is still at it: its window may yet come.
    /// </summary>
    internal static void Reveal(Func<ShellSelect>? select, Action command)
    {
        if (select is null || select() == ShellSelect.Failed) command();
    }

    [SupportedOSPlatform("windows")]
    private static void ShowOnWindows(string target, bool select)
    {
        var arguments = ExplorerArguments(target, select);   // first: it refuses a path with a quote
        Reveal(select ? () => SelectInShell(target) : null, () => StartExplorer(arguments));
    }

    private static void StartExplorer(string arguments)
    {
        // By its full path in the Windows folder: a name alone would also be looked for in the app folder and on PATH.
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (windows.Length == 0) throw new DirectoryNotFoundException("The Windows folder is not known.");
        Start(new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { Arguments = arguments });
    }

    private static void Start(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        using var process = Process.Start(start);   // not waited for: Explorer's exit code says nothing
    }

    /// <summary>
    /// Explorer's command line, written by hand. Explorer does not split it by the usual argument rules: it reads
    /// <c>/select,</c> and then the path, and cuts an unquoted path at a comma. <see cref="ProcessStartInfo.ArgumentList"/>
    /// quotes only items with white space (and would quote <c>/select,</c> together with the path, which Explorer does not
    /// read), so <c>a,b.png</c> would break. The path is therefore always quoted here; a Windows path cannot hold a quote, and
    /// one that does is refused rather than let it end the quoting. A folder's trailing backslash is dropped, and a drive
    /// root (<c>C:\</c>, which holds no space or comma) is passed bare.
    /// </summary>
    internal static string ExplorerArguments(string path, bool select)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('"')) throw new ArgumentException("A path with a quote character cannot be shown.", nameof(path));
        if (select) return "/select,\"" + path + "\"";
        var folder = path.TrimEnd('\\');
        return folder.EndsWith(':') ? folder + "\\" : "\"" + folder + "\"";
    }

    /// <summary>What to show for <paramref name="path"/>: the file (to select), or the nearest folder that exists (to open).</summary>
    internal static (string Path, bool Select) Target(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!System.IO.Path.IsPathFullyQualified(path)) throw new ArgumentException("Not a full path.", nameof(path));
        var trimmed = System.IO.Path.TrimEndingDirectorySeparator(path);
        if (File.Exists(trimmed)) return (trimmed, true);
        for (var folder = trimmed; folder is not null; folder = System.IO.Path.GetDirectoryName(folder))
        {
            if (Directory.Exists(folder)) return (folder, false);
        }

        throw new DirectoryNotFoundException($"'{path}' and the folders above it do not exist.");
    }
}
