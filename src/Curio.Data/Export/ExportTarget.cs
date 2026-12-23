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

    public static ExportTargetProblem? Check(string target, LibraryLayout layout, IFinalPaths finals)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(layout);
        if (LibraryPaths.Normalize(target) is not { } full) return ExportTargetProblem.Missing;
        if (File.Exists(full)) return ExportTargetProblem.NotAFolder;
        if (!Directory.Exists(full)) return ExportTargetProblem.Missing;
        if (new ExportWalls(layout, finals).Block(RealPaths.Real(full))) return ExportTargetProblem.InsideLibrary;
        return ExportNames.MaxPath - full.AsSpan().TrimEnd("/\\").Length < MinRoom ? ExportTargetProblem.TooLong : null;
    }
}

/// <summary>
/// The folders that no export writes into: the library, its files folder, its backups, and anything that carries the marks
/// of a Curio library. Two ways, because a folder can be reached by an alias (subst, a mapped drive, <c>\\localhost\c$</c>,
/// an 8.3 name): the final paths of <see cref="IFinalPaths"/>, and the marks, which the file system shows through any alias.
/// <para>
/// What stays open: a network share rooted below the mark (the library folder, or a folder above the files folder, shared
/// from inside) shows neither the mark nor a path that can be compared, and neither does a share of this computer under a
/// name of its own for the backup folder, which has no mark.
/// </para>
/// </summary>
internal sealed class ExportWalls
{
    private readonly IFinalPaths _finals;
    private readonly string[] _real;
    private readonly string[] _final;

    public ExportWalls(LibraryLayout layout, IFinalPaths finals)
    {
        _finals = finals;
        _real =
        [
            .. new[] { layout.LibraryRoot, layout.FilesRoot, layout.BackupFolder }
                .Select(folder => LibraryPaths.Normalize(folder) is { } full ? RealPaths.Real(full) : folder),
        ];
        _final = [.. _real.Select(wall => Final(wall) ?? wall)];
    }

    /// <summary>
    /// Whether nothing may be written into <paramref name="realFolder"/>, a real path. Case is ignored on every system:
    /// refusing too much is the safe side.
    /// </summary>
    public bool Block(string realFolder)
    {
        if (IsInside(realFolder, _real) || IsMarked(realFolder)) return true;
        return Final(realFolder) is { } final && (IsInside(final, _final) || IsMarked(final));
    }

    private static bool IsInside(string path, string[] walls) => walls.Any(wall => LibraryPaths.IsSameOrInside(path, wall));

    // The final path of a folder that need not exist: that of the nearest folder above it that has one, and the rest as written.
    private string? Final(string path)
    {
        for (var at = path; at is not null; at = Path.GetDirectoryName(at))
        {
            if (!Directory.Exists(at) || _finals.Final(at) is not { } final) continue;
            var rest = path[at.Length..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return rest.Length == 0 ? final : Path.Join(final, rest);
        }

        return null;
    }

    // ".curio-library" (a files folder), or "library.db" with "thumbs.db" or a "files" folder beside it (a library folder;
    // "library.db" alone is a common name), in the folder or in one above it.
    private static bool IsMarked(string folder)
    {
        for (var at = folder; at is not null; at = Path.GetDirectoryName(at))
        {
            if (Look(Path.Combine(at, LibraryMarker.FileName)) is not null) return true;
            if (Look(Path.Combine(at, "library.db")) is not null
                && (Look(Path.Combine(at, "thumbs.db")) is not null
                    || Look(Path.Combine(at, "files")) is { } files && files.HasFlag(FileAttributes.Directory)))
                return true;
        }

        return false;
    }

    // The attributes of what is there, null when nothing is. One that may not be looked at counts as there, as a folder.
    private static FileAttributes? Look(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (UnauthorizedAccessException)
        {
            return FileAttributes.Directory;
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }
}
