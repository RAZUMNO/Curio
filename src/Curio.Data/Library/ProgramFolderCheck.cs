using Curio.Core.Files;

namespace Curio.Data.Library;

/// <summary>
/// Curio's program folder is deleted when Curio is uninstalled, so nothing of a library may go into it (MU spec §6).
/// </summary>
public static class ProgramFolderCheck
{
    /// <summary>
    /// Whether <paramref name="path"/> is the program folder or lies in it: as written, with links and junctions followed,
    /// or by the final paths, which see through other names of a folder (subst, <c>\\localhost\c$</c>, an 8.3 name). False
    /// without a program folder (a copy that was not installed). Looks at the disk.
    /// </summary>
    public static bool Holds(string? programFolder, string path, IFinalPaths finals)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(finals);
        if (LibraryPaths.Normalize(programFolder) is not { } wall || LibraryPaths.Normalize(path) is not { } full) return false;
        if (LibraryPaths.IsSameOrInside(full, wall)) return true;
        var (real, realWall) = (RealPaths.Real(full), RealPaths.Real(wall));
        return LibraryPaths.IsSameOrInside(real, realWall)
               || (Final(finals, real) is { } final && Final(finals, realWall) is { } finalWall && LibraryPaths.IsSameOrInside(final, finalWall));
    }

    // The final path of a folder that need not exist: that of the nearest folder above it that has one, and the rest as written.
    internal static string? Final(IFinalPaths finals, string path)
    {
        for (var at = path; at is not null; at = Path.GetDirectoryName(at))
        {
            if (!Directory.Exists(at) || finals.Final(at) is not { } final) continue;
            var rest = path[at.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return rest.Length == 0 ? final : Path.Join(final, rest);
        }

        return null;
    }
}
