using System.Text.RegularExpressions;
using TagSystem.App.Resources;
using Xunit;

namespace TagSystem.App.Tests;

public partial class LocalizationTests
{
    [Fact]
    public void Generated_strings_class_resolves_values()
    {
        Assert.Equal("Tag-System", Strings.AppTitle);
        Assert.Equal("1,234 files", string.Format(System.Globalization.CultureInfo.InvariantCulture, Strings.StatusItemCount, 1234));
    }

    // User-visible attributes must come from Strings.resx ({x:Static res:Strings.X}) or a binding.
    [GeneratedRegex("""(?<![\w:])(Text|Title|Content|Header|PlaceholderText|Watermark|ToolTip\.Tip)="(?!\{)[^"]*[A-Za-z][^"]*(?=")""")]
    private static partial Regex LiteralAttribute();

    // Scans root for .axaml files, skipping bin/obj folders below root (the path ABOVE root is irrelevant).
    private static List<string> ScannedAxamlFiles(string root) =>
        Directory.EnumerateFiles(root, "*.axaml", SearchOption.AllDirectories)
            .Where(f => Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar)[..^1].All(d => d is not ("bin" or "obj")))
            .ToList();

    [Theory]
    [InlineData("<TextBlock Text=\"Hello\" />")]
    [InlineData("<TextBlock Text=\"Hello\"/>")]
    [InlineData("<TextBlock Text=\"Hello\"")]
    [InlineData("<Button Content=\"OK\">")]
    [InlineData("Title=\"Tag-System\">")]
    [InlineData("<TextBox Watermark=\"Search\"/>")]
    [InlineData("<TextBox PlaceholderText=\"Search\" />")]
    [InlineData("<MenuItem Header=\"_File\">")]
    [InlineData("<Border ToolTip.Tip=\"Tip\"/>")]
    [InlineData("<TextBlock FontSize=\"12\" Text=\"Hello\"/>")]
    public void Lint_flags_literal_user_visible_attributes(string line) =>
        Assert.True(LiteralAttribute().IsMatch(line), line);

    [Theory]
    [InlineData("Title=\"{x:Static res:Strings.AppTitle}\"")]
    [InlineData("<TextBlock Text=\"{x:Static res:Strings.AppTitle}\"/>")]
    [InlineData("<TextBlock Text=\"{Binding StatusText}\" />")]
    [InlineData("PlaceholderText=\"{x:Static res:Strings.SearchPlaceholder}\" />")]
    [InlineData("<TextBlock TextWrapping=\"Wrap\"/>")]
    [InlineData("<TextBlock TextAlignment=\"Center\" />")]
    [InlineData("<ContentControl ContentTemplate=\"Foo\">")]
    [InlineData("ColumnDefinitions=\"220,1,*,1,300\"")]
    [InlineData("Padding=\"8,12\"")]
    [InlineData("Height=\"28\"")]
    [InlineData("FontSize=\"12\"")]
    [InlineData("<TextBlock Text=\"42\"/>")]
    [InlineData("<TextBlock Text=\"\" />")]
    [InlineData("<TextBlock d:Text=\"Sample\" />")]
    [InlineData("<TextBlock d:Text=\"Sample\"/>")]
    public void Lint_allows_localized_bound_or_non_text_attributes(string line) =>
        Assert.False(LiteralAttribute().IsMatch(line), line);

    [Fact]
    public void Scan_does_not_exclude_files_because_an_ancestor_folder_is_named_bin()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "bin", "checkout");
        Directory.CreateDirectory(Path.Combine(root, "Views"));
        Directory.CreateDirectory(Path.Combine(root, "obj"));
        File.WriteAllText(Path.Combine(root, "Views", "A.axaml"), "<A/>");
        File.WriteAllText(Path.Combine(root, "obj", "B.axaml"), "<B/>");
        try
        {
            var files = ScannedAxamlFiles(root);
            Assert.Equal(["A.axaml"], files.Select(Path.GetFileName));
        }
        finally { Directory.Delete(Directory.GetParent(root)!.Parent!.FullName, true); }
    }

    [Fact]
    public void Axaml_files_contain_no_hard_coded_user_visible_text()
    {
        var files = ScannedAxamlFiles(RepoPaths.AppSource);
        Assert.NotEmpty(files); // guard against a vacuous pass

        var violations = files
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => LiteralAttribute().IsMatch(x.line))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(violations.Count == 0, "Hard-coded UI text (move it to Strings.resx):\n" + string.Join('\n', violations));
    }
}
