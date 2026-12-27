using System.ComponentModel;
using System.Diagnostics;

namespace Curio.App.Services;

/// <summary>A process as far as it matters here. <see cref="Path"/> is null when Windows does not let us read it.</summary>
public sealed record RunningProcess(int Id, string Name, string? Path);

/// <summary>Which processes of a program folder run, because an update stops every one of them (MU spec §7.3).</summary>
/// <param name="named">The running processes of a name.</param>
public sealed class CurioProcesses(Func<string, IEnumerable<RunningProcess>> named, int ownId, string ownName)
{
    private const string UpdateName = "Update";

    /// <summary>Those of this computer. Only Windows has an installed Curio, so elsewhere there are none.</summary>
    public static CurioProcesses OfThisPc()
    {
        using var self = Process.GetCurrentProcess();
        return new CurioProcesses(Named, self.Id, self.ProcessName);
    }

    public bool OtherCopyRuns(string programFolder)
    {
        var inside = Full(programFolder) + Path.DirectorySeparatorChar;
        // One whose path cannot be read counts: stopping it in the middle of its work would be worse than waiting.
        return named(ownName).Any(p => p.Id != ownId && Same(p.Name, ownName)
            && (p.Path is null || Path.GetFullPath(p.Path).StartsWith(inside, StringComparison.OrdinalIgnoreCase)));
    }

    public bool UpdateRuns(string programFolder)
    {
        var program = Path.Combine(Full(programFolder), UpdateName + ".exe");
        // Other programs have an Update.exe too, so one whose path cannot be read is not taken for ours.
        return named(UpdateName).Any(p =>
            Same(p.Name, UpdateName) && p.Path is not null && Same(Path.GetFullPath(p.Path), program));
    }

    private static string Full(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static List<RunningProcess> Named(string name)
    {
        var found = new List<RunningProcess>();
        if (!OperatingSystem.IsWindows()) return found;

        foreach (var process in Process.GetProcessesByName(name))
        {
            using (process)
            {
                try
                {
                    found.Add(new RunningProcess(process.Id, process.ProcessName, process.MainModule?.FileName));
                }
                catch (InvalidOperationException)
                {
                    // It has ended meanwhile.
                }
                catch (Win32Exception)
                {
                    // Somebody else's, or one that runs as administrator.
                    found.Add(new RunningProcess(process.Id, name, null));
                }
            }
        }

        return found;
    }
}
