using Curio.Core.Tags;
using Curio.TestSupport;

namespace Curio.Core.Tests;

public class TagNameTests
{
    private static readonly IReadOnlySet<string> Groups = new HashSet<string>(StringComparer.Ordinal) { "artist", "series" };

    [Theory]
    [InlineData("Blue Eyes", "blue_eyes")]
    [InlineData("blue \t _  eyes", "blue_eyes")]
    [InlineData("\uFF21\uFF22\uFF23", "abc")]                    // full-width ABC
    [InlineData("\u30BB\u30A4\u30D0\u30FC", "\u30BB\u30A4\u30D0\u30FC")]   // katakana is unchanged
    [InlineData("\uFF7E\uFF72\uFF8A\uFF9E\uFF70", "\u30BB\u30A4\u30D0\u30FC")]   // half-width katakana
    [InlineData("a \u202E b", "a_b")]
    [InlineData("a\u061Cb\u2066c\u0001", "abc")]
    [InlineData("__x__", "x")]
    [InlineData("  x  ", "x")]
    [InlineData("___", "___")]
    [InlineData(" ^_^ ", "^_^")]
    [InlineData(" __ ", "__")]
    [InlineData(":)", ":)")]
    [InlineData("Cat \U0001F408", "cat_\U0001F408")]
    [InlineData("a, b", "a,_b")]
    [InlineData("J\u030C", "\u01F0")]                             // only composes once lowercased
    [InlineData("e\u0001\u0301", "\u00E9")]                       // only composes once the control is gone
    public void Canonical_form(string typed, string expected) => Assert.Equal(expected, TagName.Canonical(typed));

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("\u202E\u0001")]
    [InlineData("_ _")]
    public void Nothing_left_is_no_name(string typed) => Assert.Null(TagName.Canonical(typed));

    [Fact]
    public void A_name_has_at_most_200_characters_after_the_steps()
    {
        Assert.Equal(TagName.MaxLength, TagName.Canonical(new string('a', 200))!.Length);
        Assert.Null(TagName.Canonical(new string('a', 201)));
        Assert.Equal(new string('a', 200), TagName.Canonical("  " + new string('A', 200) + "__ "));
    }

    [Fact]
    public void Broken_characters_are_dropped_instead_of_thrown()
    {
        // Not InlineData: a lone surrogate does not survive the trip through the test runner.
        Assert.Equal("ab", TagName.Canonical("a\uD800b\uDC00"));
        Assert.Equal("ab", TagName.Canonical("a\uFFFEb\uFFFF"));
        Assert.Equal("ab", TagName.Display("a\uD800b\uFFFF"));
        Assert.Equal("ab", TagName.CanonicalPart("A\uDFFFb"));
        Assert.Null(TagName.Canonical("\uD800"));
    }

    [Fact]
    public void Canonical_is_idempotent()
    {
        const string alphabet = "aAzZ19 _\t:-*()|\"\u0001\u200E\u202E\u061C\u00A0\u00A8\u0301\u030C\u0338\u0345JIi\u0130\u00DF\u1E9E"
            + "\u212B\uFB01\uFF21\uFF3F\u3000\u30BB\uFF9E\u1100\u1161\u11A8\uD83D\uDC08\uD800\uFFFF=<>";
        var random = new Random(7);
        var named = 0;
        for (var n = 0; n < 1_000; n++)
        {
            var typed = new string([.. Enumerable.Range(0, random.Next(1, 12)).Select(_ => alphabet[random.Next(alphabet.Length)])]);
            if (TagName.Canonical(typed) is not { } once) continue;
            named++;
            Assert.Equal(once, TagName.Canonical(once));
        }

        Assert.True(named > 800, $"only {named} strings made a name");
    }

    [Theory]
    [InlineData("Blue ", "blue_")]
    [InlineData("_A  b", "_a_b")]
    [InlineData("\uFF21", "a")]
    [InlineData("", "")]
    public void Pattern_parts_keep_their_underscores(string typed, string expected) => Assert.Equal(expected, TagName.CanonicalPart(typed));

    [Fact]
    public void Pattern_parts_have_no_length_limit() => Assert.Equal(201, TagName.CanonicalPart(new string('a', 201)).Length);

    [Theory]
    [InlineData("  Blue Eyes ", "Blue Eyes")]
    [InlineData("WLOP\u202E\u0001", "WLOP")]
    [InlineData("\uFF21 b__", "\uFF21 b__")]
    public void Display_keeps_what_was_typed_without_control_characters(string typed, string expected) => Assert.Equal(expected, TagName.Display(typed));

    [Theory]
    [InlineData("artist:wlop", "artist", "wlop")]
    [InlineData("Artist:WLOP", "artist", "WLOP")]
    [InlineData("artist:re:zero", "artist", "re:zero")]
    [InlineData("artist:", "artist", "")]
    [InlineData("re:zero", null, "re:zero")]
    [InlineData(":d", null, ":d")]
    [InlineData("blue_eyes", null, "blue_eyes")]
    [InlineData("artist\uFF1Awlop", "artist", "wlop")]          // full-width colon, Japanese input
    [InlineData("artist\uFE55wlop", "artist", "wlop")]          // the other forms that NFKC folds to ':'
    [InlineData("artist\uFE13wlop", "artist", "wlop")]
    [InlineData("artist\uFF1Are:zero", "artist", "re:zero")]
    [InlineData("artist:re\uFF1Azero", "artist", "re\uFF1Azero")]
    [InlineData("re\uFF1Azero", null, "re\uFF1Azero")]
    public void Split_only_at_known_groups(string text, string? group, string rest) =>
        Assert.Equal(new TagSplit(group, rest), TagName.Split(text, Groups));

    [Theory]
    [InlineData("name")]
    [InlineData("type")]
    [InlineData("width")]
    [InlineData("height")]
    [InlineData("size")]
    [InlineData("duration")]
    [InlineData("imported")]
    [InlineData("md5")]
    [InlineData("sha256")]
    [InlineData("pixel")]
    [InlineData("inbox")]
    [InlineData("archived")]
    [InlineData("trashed")]
    [InlineData("rating")]
    [InlineData("folder")]
    [InlineData("tag")]
    [InlineData("Tags")]
    [InlineData("url")]
    [InlineData("general")]
    [InlineData("a:b")]
    [InlineData("a*")]
    [InlineData("a(")]
    [InlineData("a)")]
    [InlineData("a|b")]
    [InlineData("a\"")]
    [InlineData("a b")]
    [InlineData("a\tb")]
    [InlineData("-a")]
    public void Reserved_groups(string group) => Assert.True(TagName.IsReserved(group));

    [Theory]
    [InlineData("artist")]
    [InlineData("re")]
    [InlineData("a-b")]
    [InlineData("types")]
    public void Other_names_are_free_for_groups(string group) => Assert.False(TagName.IsReserved(group));

    [Fact]
    public void A_reference_reads_as_it_is_typed()
    {
        Assert.Equal("artist:wlop", new TagRef("artist", "wlop").ToString());
        Assert.Equal("blue_eyes", new TagRef("", "blue_eyes").ToString());
    }

    [Fact]
    public void Palette_and_ratings_are_fixed()
    {
        Assert.Equal(["blue", "red", "green", "purple", "amber", "teal", "pink", "grey"], TagPalette.Names);
        Assert.Equal([0, 1, 2, 3], Enum.GetValues<FileRating>().Select(r => (int)r));
    }

    [Theory]
    [InlineData("zz", "zz")]
    [InlineData("zz2", "zz012")]
    [InlineData("zz20", "zz0220")]
    [InlineData("zz007", "zz017")]
    [InlineData("zz000", "zz010")]
    [InlineData("1girl_2boys", "011girl_012boys")]
    [InlineData("\u0662\uFF12", "\u0662\uFF12")]   // only ASCII digits (a canonical name has no full-width ones)
    public void The_sort_key_marks_each_number_with_its_length(string name, string key) => Assert.Equal(key, TagName.SortKey(name));

    [Theory]
    [InlineData("zz2", "zz3")]
    [InlineData("zz3", "zz19")]
    [InlineData("zz19", "zz20")]
    [InlineData("zz20", "zz200")]
    [InlineData("zz", "zz0")]
    [InlineData("zz_1", "zza")]
    [InlineData("zz9", "zz_1")]
    [InlineData("zz9", "zza")]
    [InlineData("zz-1", "zz0")]
    [InlineData("v2_b", "v10_a")]
    public void The_sort_key_orders_numbers_as_numbers(string before, string after) => Assert.True(ByKey(before, after) < 0);

    [Fact]
    public void Leading_zeros_give_the_same_key() => Assert.Equal(TagName.SortKey("page_007"), TagName.SortKey("page_7"));

    [Fact]
    public void Long_numbers_are_ordered_by_their_length_too()
    {
        // Over 70 digits the length character is past the ASCII letters; over 127 it is past ASCII.
        int[] lengths = [1, 9, 10, 69, 70, 71, 79, 80, 127, 128, 199, 200];
        string[] names = [.. lengths.Select(n => new string('9', n)), "a", "_"];
        foreach (var a in names)
        foreach (var b in names)
            Assert.Equal(Math.Sign(NaturalOrder.Compare(a, b)), Math.Sign(ByKey(a, b)));
    }

    [Fact]
    public void The_sort_key_orders_as_comparing_the_numbers_does()
    {
        var random = new Random(54);
        string[] parts = ["0", "0", "1", "2", "9", "10", "a", "z", "_", "-", ":", "\u9752", "\uE000", "\U0001F408"];
        string Name() => string.Concat(Enumerable.Range(0, random.Next(7)).Select(_ => parts[random.Next(parts.Length)]));
        for (var i = 0; i < 50_000; i++)
        {
            var (a, b) = (Name(), Name());
            Assert.True(Math.Sign(NaturalOrder.Compare(a, b)) == Math.Sign(ByKey(a, b)), $"'{a}' against '{b}'");
        }
    }

    // As SQLite compares text: by the bytes of UTF-8.
    private static int ByKey(string a, string b) => System.Text.Encoding.UTF8.GetBytes(TagName.SortKey(a)).AsSpan()
        .SequenceCompareTo(System.Text.Encoding.UTF8.GetBytes(TagName.SortKey(b)));
}
