namespace TagSystem.App.Tests;

/// <summary>Locates the repository root (the folder holding TagSystem.slnx) from the test binaries.</summary>
internal static class RepoPaths
{
    public static string Root { get; } = FindRoot();

    public static string Src => Path.Combine(Root, "src");

    public static string AppSource => Path.Combine(Src, "TagSystem.App");

    public static string Snapshots => Path.Combine(Root, "artifacts", "snapshots");

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "TagSystem.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException($"TagSystem.slnx not found above {AppContext.BaseDirectory}");
    }
}
