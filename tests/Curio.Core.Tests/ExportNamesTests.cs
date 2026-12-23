using System.Globalization;
using System.Text;
using Curio.Core.Export;
using Curio.Core.Files;

namespace Curio.Core.Tests;

public class ExportNamesTests
{
    private static readonly string[] Hostile =
    [
        "..", ".", "\\", "/", ":", "CON", "con", "NUL", "COM1", "COM\u00B9", "LPT0", "CONIN$", "aux", "\u202E", "\u200B", "\u200D",
        "\uFEFF", "\u2028", "\u3164", "\U000E0041", "\U0001F408", "\uD800", "\uDC00", "\uFFFF", " ", "   ", "\t", "\n", "\0",
        "\u007F", "\u0085", "\u00A0", "<", ">", "\"", "|", "?", "*", "_", "a", "x.", " .", "C:", ".tar", new string('a', 300),
        new string('.', 130), new string(' ', 118), "\uFE0F", "\u2800", "\u034F", ".{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
    ];

    private static string Random(System.Random random)
    {
        var text = new StringBuilder();
        for (var i = random.Next(0, 7); i > 0; i--) text.Append(Hostile[random.Next(Hostile.Length)]);
        return text.ToString();
    }

    private static void AssertSafe(string part, int max = ExportNames.MaxPart)
    {
        Assert.True(WindowsPathRules.IsValidFileName(part), Escape(part));
        Assert.True(part is not ("." or ".."), Escape(part));
        Assert.True(part.Length <= max, Escape(part));
        Assert.False(System.Text.RegularExpressions.Regex.IsMatch(part, @"\.\{[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}\z"), Escape(part));
        Assert.True(IsWellFormed(part), Escape(part));
        foreach (var rune in part.EnumerateRunes())
        {
            var category = Rune.GetUnicodeCategory(rune);
            Assert.False(
                category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator
                    or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate || rune.Value == 0x3164,
                Escape(part));
        }
    }

    private static bool IsWellFormed(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i++;
            else if (char.IsSurrogate(text[i])) return false;
        }

        return true;
    }

    private static string Escape(string text) =>
        string.Concat(text.Select(c => c is >= ' ' and < '\u007F' ? c.ToString() : $"\\u{(int)c:X4}"));

    [Fact]
    public void Parts_are_valid_on_windows()
    {
        var random = new System.Random(10);
        for (var i = 0; i < 20_000; i++)
        {
            var raw = Random(random);
            var part = ExportNames.Part(raw);
            AssertSafe(part);
            Assert.Equal(part, ExportNames.Part(part));
        }
    }

    [Theory]
    [InlineData("", "_")]
    [InlineData(".", "_")]
    [InlineData("..", "_")]
    [InlineData(" . . ", "_")]
    [InlineData("\u202E\u200B", "_")]
    [InlineData(".\u200B.", "_")]
    [InlineData("a<b>c:d\"e/f\\g|h?i*j", "a_b_c_d_e_f_g_h_i_j")]
    [InlineData("a\tb\0c\u0085d", "a_b_c_d")]
    [InlineData("name. . .", "name")]
    [InlineData("gpj\u202E.exe", "gpj.exe")]
    [InlineData(".hidden", ".hidden")]
    [InlineData("\u30BB\u30A4\u30D0\u30FC \U0001F408", "\u30BB\u30A4\u30D0\u30FC \U0001F408")]
    public void Part_cleans(string raw, string expected) => Assert.Equal(expected, ExportNames.Part(raw));

    [Fact]
    public void Half_a_surrogate_pair_is_replaced_and_a_replacement_character_is_kept()
    {
        // Built here: an attribute cannot hold half a pair.
        Assert.Equal("a_b_", ExportNames.Part("a" + (char)0xD800 + "b" + (char)0xDC00));
        Assert.Equal("a\uFFFDb", ExportNames.Part("a\uFFFDb"));
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("con.tar", "_con.tar")]
    [InlineData("Nul .txt", "_Nul .txt")]
    [InlineData("COM\u00B9", "_COM\u00B9")]
    [InlineData("lpt9", "_lpt9")]
    [InlineData("CON\u200B", "_CON")]
    [InlineData("CON...", "_CON")]
    [InlineData("CONSOLE", "CONSOLE")]
    [InlineData("COM10", "COM10")]
    public void Reserved_names(string raw, string expected) => Assert.Equal(expected, ExportNames.Part(raw));

    [Fact]
    public void A_cut_that_leaves_a_reserved_name_is_prefixed() =>
        Assert.Equal("_CON", ExportNames.Part("CON" + new string(' ', 130) + "x"));

    [Theory]
    [InlineData(119, 119)]
    [InlineData(120, 120)]
    [InlineData(121, 120)]
    public void Long_folder_parts(int length, int expected) =>
        Assert.Equal(new string('a', expected) + "/x.jpg", ExportNames.Join("/t", [new string('a', length)], ["x"], "jpg"));

    [Theory]
    [InlineData(115, 115)]
    [InlineData(116, 116)]
    [InlineData(117, 116)]
    public void Long_file_names_count_the_extension(int length, int expected) =>
        Assert.Equal(new string('a', expected) + ".jpg", ExportNames.Join("/t", [], [new string('a', length)], "jpg"));

    [Theory]
    [InlineData(239, 100)]
    [InlineData(240, 100)]
    [InlineData(241, 99)]
    public void Long_names_and_paths(int total, int stem)
    {
        // target + "/" + 100 characters + ".jpg" is total.
        var target = "/" + new string('t', total - 1 - 1 - 100 - 4);
        var joined = ExportNames.Join(target, [], [new string('a', 100)], "jpg");
        Assert.Equal(new string('a', stem) + ".jpg", joined);
        Assert.Equal(Math.Min(total, 240), target.Length + 1 + joined!.Length);
    }

    [Theory]
    [InlineData(227, "aaaaaaaa.jpg")] // 227 + 1 + 8 + 4 = 240
    [InlineData(228, null)]
    public void The_name_is_shortened_down_to_8_characters(int targetLength, string? expected) =>
        Assert.Equal(expected, ExportNames.Join(new string('t', targetLength), [], [new string('a', 50)], "jpg"));

    [Fact]
    public void A_short_name_that_does_not_fit_is_not_cut() =>
        Assert.Null(ExportNames.Join(new string('t', 236), [], ["ab"], "jpg"));

    [Theory]
    [InlineData(@"D:\", 2)]
    [InlineData("/x/", 2)]
    [InlineData("/x", 2)]
    public void A_trailing_separator_of_the_target_is_not_counted_twice(string target, int trimmed)
    {
        var joined = ExportNames.Join(target, [new string('f', 120)], [new string('a', 120)], "jpg")!;
        Assert.Equal(240, trimmed + 1 + joined.Length);
    }

    [Fact]
    public void Cuts_keep_pairs_whole_and_leave_no_trailing_dot_or_space()
    {
        Assert.Equal(new string('a', 119), ExportNames.Part(new string('a', 119) + "\U0001F408"));
        Assert.Equal(new string('a', 117), ExportNames.Part(new string('a', 117) + " . b"));
        Assert.Equal("_.jpg", ExportNames.Join(new string('t', 227), [], [new string('.', 20) + "a"], "jpg"));
    }

    [Fact]
    public void Join_cleans_folders_and_parts_and_keeps_the_extension() =>
        Assert.Equal(
            "_/_CON/a_b/_.bin",
            ExportNames.Join("/t", [".."], ["CON", "a\\b", ".."], "bin"));

    [Theory]
    [InlineData("../x")]
    [InlineData("a/b")]
    [InlineData("jpg.")]
    [InlineData("JPG")]
    [InlineData("a\u202Eb")]
    public void An_extension_that_was_never_stored_is_refused(string ext) =>
        Assert.Null(ExportNames.Join("/t", [], ["x"], ext));

    [Fact]
    public void Joined_paths_are_safe()
    {
        var random = new System.Random(11);
        var joinedCount = 0;
        for (var i = 0; i < 20_000; i++)
        {
            var target = "/" + new string('t', random.Next(0, 230));
            var folders = Enumerable.Range(0, random.Next(0, 3)).Select(_ => Random(random)).ToList();
            var parts = Enumerable.Range(0, random.Next(1, 3)).Select(_ => Random(random)).ToList();
            var joined = ExportNames.Join(target, folders, parts, "webp");
            if (joined is null) continue;
            joinedCount++;
            var total = target.TrimEnd('/').Length + 1;
            Assert.True(total + joined.Length <= 240);
            var segments = joined.Split('/');
            Assert.Equal(folders.Count + parts.Count, segments.Length);
            foreach (var segment in segments) AssertSafe(segment);

            var n = random.Next(2, 1000);
            var numbered = ExportNames.Numbered(target, joined, n);
            if (numbered is null) continue;
            Assert.True(total + numbered.Length <= 240, Escape(numbered));
            Assert.EndsWith($" ({n}).webp", numbered);
            foreach (var segment in numbered.Split('/')) AssertSafe(segment);
        }

        Assert.True(joinedCount > 5_000);
    }

    [Theory]
    [InlineData("a/b.jpg", 2, "a/b (2).jpg")]
    [InlineData("b.jpg", 10, "b (10).jpg")]
    [InlineData("a.b/c.d.e.jpg", 3, "a.b/c.d.e (3).jpg")]
    [InlineData("a.b/c", 2, "a.b/c (2)")]
    [InlineData(".hidden", 2, ".hidden (2)")]
    public void Numbered_names(string path, int n, string expected) =>
        Assert.Equal(expected, ExportNames.Numbered("/t", path, n));

    [Fact]
    public void Numbered_names_keep_the_limits()
    {
        var full = new string('a', 116) + ".jpg";
        Assert.Equal(new string('a', 112) + " (2).jpg", ExportNames.Numbered("/", full, 2));
        Assert.Equal(new string('a', 111) + " (2).jpg", ExportNames.Numbered("/", new string('a', 111) + "\U0001F408bbb.jpg", 2));

        var deep = new string('f', 120) + "/" + new string('a', 114) + ".jpg"; // 239, the room below "/"
        Assert.Equal(new string('f', 120) + "/" + new string('a', 110) + " (2).jpg", ExportNames.Numbered("/", deep, 2));
    }

    [Fact]
    public void Numbered_names_keep_the_full_path_limit()
    {
        var target = new string('t', 200);
        var joined = ExportNames.Join(target, [], [new string('a', 100)], "jpg")!;
        var numbered = ExportNames.Numbered(target, joined, 2);
        Assert.Equal(new string('a', 31) + " (2).jpg", numbered);
        Assert.Null(ExportNames.Numbered(new string('t', 227), "aaaaaaaa.jpg", 2));
    }

    [Fact]
    public void Numbered_names_in_deep_folders_never_pass_the_limit()
    {
        // 226 units of folders and an 8 character name fit; " (2)" would make 242 and must be refused.
        var deepest = new string('f', 120) + "/" + new string('g', 105) + "/aaaaaaaa.jpg";
        Assert.Null(ExportNames.Numbered("/", deepest, 2));

        var random = new System.Random(12);
        var (kept, refused) = (0, 0);
        for (var i = 0; i < 20_000; i++)
        {
            var target = "/" + new string('t', random.Next(0, 20));
            var folders = new[] { new string('f', random.Next(60, 121)), new string('g', random.Next(60, 121)) };
            var joined = ExportNames.Join(target, folders, [new string('a', random.Next(1, 30))], "jpg");
            if (joined is null) continue;
            var numbered = ExportNames.Numbered(target, joined, random.Next(2, 100_000));
            if (numbered is null)
            {
                refused++;
                continue;
            }

            kept++;
            Assert.True(target.TrimEnd('/').Length + 1 + numbered.Length <= 240, numbered);
        }

        Assert.True(kept > 1_000 && refused > 100, $"{kept} {refused}");
    }

    private const string Clsid = "{20D04FE0-3AEA-1069-A2D8-08002B30309D}";

    [Theory]
    [InlineData("x." + Clsid, "x_" + Clsid)]
    [InlineData("." + Clsid, "_" + Clsid)]
    [InlineData("a.b.{20d04fe0-3aea-1069-a2d8-08002b30309d}", "a.b_{20d04fe0-3aea-1069-a2d8-08002b30309d}")]
    [InlineData("x." + Clsid + ". ", "x_" + Clsid)]
    [InlineData("x." + Clsid + "y", "x." + Clsid + "y")]
    [InlineData("x.{not-a-clsid}", "x.{not-a-clsid}")]
    public void A_part_never_ends_in_a_class_id(string raw, string expected) => Assert.Equal(expected, ExportNames.Part(raw));

    [Fact]
    public void Folders_and_file_names_lose_the_class_id_also_after_a_cut()
    {
        Assert.Equal("d_" + Clsid + "/f_" + Clsid, ExportNames.Join("/t", ["d." + Clsid], ["f." + Clsid], ""));
        var head = new string('a', 120 - 39);
        Assert.Equal(head + "_" + Clsid, ExportNames.Part(head + "." + Clsid + "tail"));
        Assert.Equal(head + "_" + Clsid + "/x.jpg", ExportNames.Join("/t", [head + "." + Clsid + "tail"], ["x"], "jpg"));
    }

    [Theory]
    [InlineData("\uFE00\uFE0F")]
    [InlineData("\U000E0100\U000E01EF")]
    [InlineData("\u034F")]
    [InlineData("\u180B\u180C\u180D")]
    [InlineData("\u2800 \u2800")]
    [InlineData("\u3164\u115F\u1160\uFFA0")]
    public void A_part_with_nothing_to_see_becomes_an_underscore(string raw)
    {
        Assert.Equal("_", ExportNames.Part(raw));
        Assert.Equal("_/_.jpg", ExportNames.Join("/t", [raw], [raw], "jpg"));
    }

    [Fact]
    public void A_variation_selector_in_a_visible_name_stays() =>
        Assert.Equal("I \u2764\uFE0F cats", ExportNames.Part("I \u2764\uFE0F cats"));
}
