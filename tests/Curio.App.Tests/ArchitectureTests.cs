using System.Xml.Linq;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Enforces spec §4: App → {Online, Media, AI, Data} → Core; Core references nothing.</summary>
public class ArchitectureTests
{
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Curio.Core"] = [],
        ["Curio.Data"] = ["Curio.Core"],
        ["Curio.Media"] = ["Curio.Core"],
        ["Curio.Online"] = ["Curio.Core"],
        ["Curio.AI"] = ["Curio.Core"],
        ["Curio.App"] = ["Curio.Core", "Curio.Data", "Curio.Media", "Curio.Online", "Curio.AI"],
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

    /// <summary>The tools sign releases; nothing of them may end up in the app.</summary>
    [Fact]
    public void Nothing_in_src_refers_to_the_tools()
    {
        var projects = Directory.EnumerateFiles(RepoPaths.Src, "*.csproj", SearchOption.AllDirectories).ToArray();
        Assert.NotEmpty(projects);
        foreach (var csproj in projects)
        {
            var named = XDocument.Load(csproj).Descendants().Attributes()
                .Select(a => a.Value.Replace('\\', '/'))
                .Where(v => v.Contains("tools/", StringComparison.OrdinalIgnoreCase)
                    || v.Contains("Curio.Release", StringComparison.OrdinalIgnoreCase));
            Assert.Empty(named);
        }
    }

    [Fact]
    public void Every_source_project_is_covered()
    {
        var onDisk = Directory.EnumerateDirectories(RepoPaths.Src).Select(Path.GetFileName).Order().ToArray();
        Assert.Equal(Allowed.Keys.Order().ToArray(), onDisk);
    }
}
