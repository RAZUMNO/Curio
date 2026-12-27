using System.Reflection;
using System.Xml.Linq;
using Curio.App.Services;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The program is <c>Curio</c>, and its version number stands in one place (MU spec §6.1).</summary>
public class ProgramNameTests
{
    [Fact]
    public void The_program_is_called_Curio()
    {
        var program = typeof(App).Assembly;

        Assert.Equal("Curio", program.GetName().Name);
        Assert.Equal("Curio", program.GetCustomAttribute<AssemblyProductAttribute>()?.Product);
        Assert.Equal("Curio", program.GetCustomAttribute<AssemblyTitleAttribute>()?.Title);
    }

    [Fact]
    public void The_version_has_one_place()
    {
        var shared = Assert.Single(Versions(Path.Combine(RepoPaths.Root, "Directory.Build.props")));

        Assert.Equal(shared, AppVersion.Text);
        var projects = new[] { RepoPaths.Src, Path.Combine(RepoPaths.Root, "tools") }
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories));
        Assert.All(projects, project => Assert.Empty(Versions(project)));
    }

    // What the file's properties show: without this the SDK puts the commit behind it.
    [Fact]
    public void The_file_tells_the_bare_version() =>
        Assert.Equal(AppVersion.Text,
            typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    [Fact]
    public void The_old_name_is_gone()
    {
        // Put together, so that a search for the old name finds nothing here either.
        const string old = "Curio.App";
        string[] gone = [$"avares://{old}/", $"{old}.exe"];
        var files = new[] { "src", "tests", "scripts", ".github", Path.Combine("docs", "windows-smoke") }
            .SelectMany(folder => Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, folder), "*", SearchOption.AllDirectories))
            .Select(file => Path.GetRelativePath(RepoPaths.Root, file))
            .Where(file => !file.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"))
            .Append("THIRD-PARTY.md");

        var found = files.Where(file =>
        {
            var text = File.ReadAllText(Path.Combine(RepoPaths.Root, file));
            return gone.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase));
        });

        Assert.Empty(found);
    }

    private static IEnumerable<string> Versions(string project) =>
        XDocument.Load(project).Descendants("Version").Select(e => e.Value);
}
