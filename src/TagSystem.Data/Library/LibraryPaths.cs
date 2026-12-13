using TagSystem.Core.Files;
using TagSystem.Core.Library;

namespace TagSystem.Data.Library;

/// <summary>
/// Location rules shared by the settings and the files-root move. Library locations are stored and compared as normalised
/// full paths, because findings record paths and are matched by prefix (spec §8). Comparisons follow Windows path rules on
/// every OS (frame ST-2): case is ignored.
/// </summary>
internal static class LibraryPaths
{
    /// <summary>The folder names <see cref="LibraryLayout.StagingDir"/> and <see cref="LibraryLayout.TrashDir"/> use under a files root.</summary>
    public const string StagingFolder = ".staging";

    /// <inheritdoc cref="StagingFolder"/>
    public const string TrashFolder = ".trash";

    /// <summary>The default locations of the library in <paramref name="root"/> (normalised): <c>files</c> and <c>backups</c> inside it (spec §3).</summary>
    public static LibraryLayout DefaultLayout(string root) => new(root, Path.Combine(root, "files"), Path.Combine(root, "backups"));

    /// <summary>
    /// A fully qualified path as <see cref="Path.GetFullPath(string)"/> gives it, without a trailing separator (a volume root
    /// keeps its own); null when empty, relative or not a valid path.
    /// </summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return null;
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>True when both name the same place (both normalised).</summary>
    public static bool SamePath(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it (both normalised).</summary>
    public static bool IsSameOrInside(string path, string folder) =>
        SamePath(path, folder) || path.StartsWith(WithSeparator(folder), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when either path is the other or lies inside it (both normalised).</summary>
    public static bool AreNested(string a, string b) => IsSameOrInside(a, b) || IsSameOrInside(b, a);

    /// <summary>The folder with one trailing separator: the prefix of every path inside it.</summary>
    public static string WithSeparator(string folder) => Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;

    /// <summary>
    /// True when <paramref name="filesRoot"/> lists <c>.staging</c> or <c>.trash</c>. Opening a library creates both (and a
    /// files-root move's cleanup removes them from an old root only once it is done with it), so a files root without
    /// either cannot be reached now: a drive unplugged, a share dropped, the folder renamed away. Its folders then look
    /// missing (<see cref="IFileStore.Enumerate"/> lists nothing), which must not pass for empty.
    /// </summary>
    /// <exception cref="IOException">Or <see cref="UnauthorizedAccessException"/>: the folder exists but cannot be listed.</exception>
    public static bool CanReachFilesRoot(IFileStore files, string filesRoot)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.EnumerateEntries(filesRoot).Any(e => Path.GetFileName(e) is var name
            && (string.Equals(name, StagingFolder, StringComparison.OrdinalIgnoreCase) || string.Equals(name, TrashFolder, StringComparison.OrdinalIgnoreCase)));
    }
}
