namespace Curio.Core.Files;

public static class RealPaths
{
    /// <summary>
    /// <paramref name="path"/> (normalised) with every link along it replaced by what it points to. A part that cannot be
    /// resolved stays as written.
    /// </summary>
    public static string Real(string path) => Real(path, 0);

    private static string Real(string path, int depth)
    {
        ArgumentNullException.ThrowIfNull(path);
        var parent = Path.GetDirectoryName(path);
        if (parent is null || depth > 40) return path;
        var here = Path.Combine(Real(parent, depth), Path.GetFileName(path));
        try
        {
            var info = new DirectoryInfo(here);
            if (info.LinkTarget is null) return here;
            return info.ResolveLinkTarget(returnFinalTarget: true) is { } target
                ? Real(Path.TrimEndingDirectorySeparator(target.FullName), depth + 1)
                : here;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return here;
        }
    }
}
