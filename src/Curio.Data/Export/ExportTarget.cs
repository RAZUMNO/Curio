using Curio.Core.Export;
using Curio.Core.Files;
using Curio.Core.Library;
using Curio.Data.Library;

namespace Curio.Data.Export;

public enum ExportTargetProblem { Missing, NotAFolder, InsideLibrary, TooLong }

/// <summary>Where an export may write (spec §8.2): never into the library, its files folder or its backups.</summary>
public static class ExportTarget
{
    // Below the target: a separator, a name cut to 8 characters and an extension.
    private const int MinRoom = 1 + 8 + 4;

    public static ExportTargetProblem? Check(string target, LibraryLayout layout)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(layout);
        if (LibraryPaths.Normalize(target) is not { } full) return ExportTargetProblem.Missing;
        if (File.Exists(full)) return ExportTargetProblem.NotAFolder;
        if (!Directory.Exists(full)) return ExportTargetProblem.Missing;
        if (IsInLibrary(RealPaths.Real(full), Walls(layout))) return ExportTargetProblem.InsideLibrary;
        return ExportNames.MaxPath - full.AsSpan().TrimEnd("/\\").Length < MinRoom ? ExportTargetProblem.TooLong : null;
    }

    /// <summary>The real paths of the folders that no export writes into.</summary>
    internal static string[] Walls(LibraryLayout layout) =>
    [
        .. new[] { layout.LibraryRoot, layout.FilesRoot, layout.BackupFolder }
            .Select(folder => LibraryPaths.Normalize(folder) is { } full ? RealPaths.Real(full) : folder),
    ];

    /// <summary>Case is ignored on every system: refusing too much is the safe side.</summary>
    internal static bool IsInLibrary(string realPath, string[] walls) => walls.Any(wall => LibraryPaths.IsSameOrInside(realPath, wall));
}
