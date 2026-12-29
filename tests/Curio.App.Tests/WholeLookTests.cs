using System.Text.RegularExpressions;
using Avalonia.Headless.XUnit;
using Curio.App.Themes;
using Curio.Core.Tags;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Every screen at every size (<see cref="WholeLook"/>), and what the source files must not say.</summary>
public sealed partial class WholeLookTests
{
    [AvaloniaTheory]
    [MemberData(nameof(WholeLook.ScreensAndSizes), MemberType = typeof(WholeLook))]
    public async Task Nothing_leaves_the_window_or_overlaps(string theme, string screen, string size) =>
        None(await WholeLook.FindingsAsync(theme, screen), f => f.Kind == Look.Layout && f.Size == size);

    [AvaloniaTheory]
    [MemberData(nameof(WholeLook.Screens), MemberType = typeof(WholeLook))]
    public async Task No_control_has_a_stock_look(string theme, string screen) =>
        None(await WholeLook.FindingsAsync(theme, screen), f => f.Kind == Look.Stock);

    [AvaloniaTheory]
    [MemberData(nameof(WholeLook.Screens), MemberType = typeof(WholeLook))]
    public async Task Icon_buttons_have_a_name_and_a_tooltip(string theme, string screen) =>
        None(await WholeLook.FindingsAsync(theme, screen), f => f.Kind == Look.Unnamed);

    [AvaloniaTheory]
    [MemberData(nameof(WholeLook.Screens), MemberType = typeof(WholeLook))]
    public async Task Links_are_underlined(string theme, string screen) =>
        None(await WholeLook.FindingsAsync(theme, screen), f => f.Kind == Look.Link);

    // Yellow on light grey is 1.1 : 1: in the light mode yellow is only a surface.
    [AvaloniaTheory]
    [MemberData(nameof(WholeLook.LightScreens), MemberType = typeof(WholeLook))]
    public async Task No_yellow_word_or_mark_on_light(string theme, string screen) =>
        None(await WholeLook.FindingsAsync(theme, screen), f => f.Kind == Look.Yellow);

    private static void None(IReadOnlyList<LookFinding> findings, Func<LookFinding, bool> about)
    {
        var bad = findings.Where(about).Select(f => f.ToString()).Distinct().ToList();
        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad));
    }

    // ---- the sources

    private static string App => Path.Combine(RepoPaths.Root, "src", "Curio.App");

    private static IEnumerable<string> Sources(string folder, string pattern) =>
        Directory.EnumerateFiles(Path.Combine(App, folder), pattern, SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    [Fact]
    public void Views_name_no_colour_font_or_theme()
    {
        var bad = new List<string>();
        foreach (var file in new[] { "Views", "Controls", "ViewModels" }.SelectMany(d => Sources(d, "*.axaml").Concat(Sources(d, "*.cs"))))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (Named().IsMatch(lines[i])) bad.Add($"{Path.GetFileName(file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(bad.Count == 0, string.Join(Environment.NewLine, bad));
    }

    // A colour as digits or by name, a font, or a theme ("Curio" alone is the app's own name).
    [GeneratedRegex("""
        "\#[0-9A-Fa-f]{3,8}"
        | (?<![A-Za-z])(Background|Foreground|BorderBrush|Fill|Stroke|Color)="(?!Transparent|\{)[A-Za-z]
        | (?<![\w.])(Colors|Brushes)\.(?!Transparent)[A-Z]\w*(?![\w(])
        | Color\.(Parse|FromRgb|FromArgb) | SolidColorBrush\( | Color="
        | FontFamily\b | Typeface\("
        | Themes\.Curio | SilverPalace | Endfield | BlueArchive | "curio"
        """, RegexOptions.IgnorePatternWhitespace)]
    private static partial Regex Named();

    [Fact]
    public void Every_token_is_used()
    {
        var files = Sources("", "*.axaml").Concat(Sources("", "*.cs")).Where(p => !p.EndsWith("TokenKeys.cs", StringComparison.Ordinal)).ToList();
        var text = Definition().Replace(Comment().Replace(string.Join('\n', files.Select(File.ReadAllText)), ""), "");
        var words = Word().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        // The tag colours' keys are put together from the colour's name.
        words.UnionWith(TagPalette.Names.Select(n => $"Tag{char.ToUpperInvariant(n[0])}{n[1..]}Brush"));
        // Put together from the kind of file.
        words.UnionWith(TokenKeys.Icons.Where(k => k.StartsWith("Placeholder", StringComparison.Ordinal)));
        var unused = Sources("Themes", "*.axaml").SelectMany(f => Definition().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value))
            .Where(k => !words.Contains(k)).Distinct().Order().ToList();
        Assert.True(unused.Count == 0, string.Join(Environment.NewLine, unused));
    }

    [GeneratedRegex("x:Key=\"([A-Za-z0-9_]+)\"")]
    private static partial Regex Definition();

    [GeneratedRegex("<!--.*?-->", RegexOptions.Singleline)]
    private static partial Regex Comment();

    [GeneratedRegex("[A-Za-z0-9_]+")]
    private static partial Regex Word();
}
