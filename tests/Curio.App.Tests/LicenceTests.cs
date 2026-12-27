using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Xunit;

namespace Curio.App.Tests;

/// <summary>What Curio ships goes with the full text of its licence (ts-ahp.46).</summary>
public partial class LicenceTests
{
    // Written by the build or taken from the package, next to the app: scripts/check-publish-notices.sh looks for them.
    private static readonly string[] FromTheBuild =
    [
        "libvips-THIRD-PARTY-NOTICES.md", "SkiaSharp-HarfBuzzSharp-THIRD-PARTY-NOTICES.txt", "ANGLE-LICENSE.txt",
        "ffmpeg-LICENSES.txt",
    ];

    [Fact]
    public void Every_licence_named_has_its_text()
    {
        var notices = File.ReadAllText(Path.Combine(RepoPaths.Root, "THIRD-PARTY.md"));
        var named = TextName().Matches(notices).Select(match => match.Groups[1].Value).ToHashSet();
        var folder = Path.Combine(RepoPaths.Root, "licenses");
        var kept = Directory.Exists(folder)
            ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(RepoPaths.Root, file).Replace('\\', '/'))
                .ToHashSet()
            : [];

        // A row of a component's table: what it is in the first cell, and a text in one of the others.
        var bare = notices.Split('\n')
            .SkipWhile(line => !line.StartsWith("| Component ", StringComparison.Ordinal))
            .TakeWhile(line => !line.StartsWith("## Where the texts come from", StringComparison.Ordinal))
            .Where(line => line.StartsWith("| ", StringComparison.Ordinal) && !line.StartsWith("| Component ", StringComparison.Ordinal))
            .Where(line => !TextName().IsMatch(line) && !FromTheBuild.Any(file => line.Contains($"`{file}`", StringComparison.Ordinal)))
            .ToList();

        Assert.NotEmpty(named);
        Assert.Empty(bare);
        Assert.Empty(named.Except(kept));
        Assert.Empty(kept.Except(named));
        Assert.All(kept, file => Assert.NotEqual(0, new FileInfo(Path.Combine(RepoPaths.Root, file)).Length));
    }

    // The hash of https://www.gnu.org/licenses/gpl-3.0.txt: an edited text is not recognised as the GPL, by GitHub either.
    [Fact]
    public void Curio_is_under_the_GPL_3() =>
        Assert.Equal("3972DC9744F6499F0F9B2DBF76696F2AE7AD8AF9B23DDE66D6AF86C9DFB36986",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(RepoPaths.Root, "LICENSE")))));

    // What the file's properties show on Windows.
    [Fact]
    public void The_program_names_who_holds_the_copyright() =>
        Assert.Equal("Copyright © 2026 RAZUMNO",
            typeof(App).Assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright);

    [GeneratedRegex("`(licenses/[^`]+)`")]
    private static partial Regex TextName();
}
