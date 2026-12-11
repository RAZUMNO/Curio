namespace TagSystem.Data.Library;

/// <summary>
/// Location rules shared by the settings and the files-root move. Library locations are stored and compared as normalised
/// full paths, because findings record paths and are matched by prefix (spec §8). Comparisons follow Windows path rules on
/// every OS (frame ST-2): case is ignored.
/// </summary>
internal static class LibraryPaths
{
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

    /// <summary>True when <paramref name="path"/> is <paramref name="folder"/> or lies inside it (both normalised).</summary>
    public static bool IsSameOrInside(string path, string folder)
    {
        if (string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) return true;
        return path.StartsWith(WithSeparator(folder), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The folder with one trailing separator: the prefix of every path inside it.</summary>
    public static string WithSeparator(string folder) => Path.EndsInDirectorySeparator(folder) ? folder : folder + Path.DirectorySeparatorChar;
}
