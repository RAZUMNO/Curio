using System.Xml.Linq;
using Xunit;

namespace TagSystem.App.Tests;

/// <summary>Enforces spec §4: App → {Online, Media, AI, Data} → Core; Core references nothing.</summary>
public class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["TagSystem.Core"] = [],
        ["TagSystem.Data"] = ["TagSystem.Core"],
        ["TagSystem.Media"] = ["TagSystem.Core"],
        ["TagSystem.Online"] = ["TagSystem.Core"],
        ["TagSystem.AI"] = ["TagSystem.Core"],
        ["TagSystem.App"] = ["TagSystem.Core", "TagSystem.Data", "TagSystem.Media", "TagSystem.Online", "TagSystem.AI"],
    };

    public static TheoryData<string> Projects => new(Allowed.Keys);

    [Theory]
    [MemberData(nameof(Projects))]
    public void Project_references_follow_the_dependency_direction(string project)
    {
        var csproj = Path.Combine(RepoPaths.Src, project, project + ".csproj");
        var references = XDocument.Load(csproj).Descendants("ProjectReference")
            .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
            .ToArray();

        Assert.Empty(references.Except(Allowed[project]));
    }

    [Fact]
    public void Every_source_project_is_covered()
    {
        var onDisk = Directory.EnumerateDirectories(RepoPaths.Src).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(Allowed.Keys.Order().ToArray(), onDisk);
    }
}
