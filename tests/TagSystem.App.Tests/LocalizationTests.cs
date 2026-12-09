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
    [GeneratedRegex("""\b(Text|Title|Content|Header|PlaceholderText|Watermark|ToolTip\.Tip)="(?!\{)([^"]*[A-Za-z][^"]*)" """)]
    private static partial Regex LiteralAttribute();

    [Fact]
    public void Axaml_files_contain_no_hard_coded_user_visible_text()
    {
        var violations = Directory.EnumerateFiles(RepoPaths.AppSource, "*.axaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
            .Where(x => LiteralAttribute().IsMatch(x.line + " "))
            .Select(x => $"{Path.GetFileName(x.f)}:{x.i + 1}: {x.line.Trim()}")
            .ToList();

        Assert.True(violations.Count == 0, "Hard-coded UI text (move it to Strings.resx):\n" + string.Join('\n', violations));
    }
}
