using Curio.Core.Export;
using Curio.Core.Tags;

namespace Curio.Core.Tests;

public class NamePatternTests
{
    private static readonly IReadOnlySet<string> Groups =
        new HashSet<string>(StringComparer.Ordinal) { "artist", "character", "series", "\u00E9quipe" };

    private static ExportValues Values(
        string name = "photo", FileRating? rating = FileRating.Explicit, string? md5 = "cafe", params (string Group, string[] Names)[] tags) =>
        new(name, tags.ToDictionary(t => t.Group, t => (IReadOnlyList<string>)t.Names, StringComparer.Ordinal),
            rating, "007", "2026-12-22", "abc123", md5);

    private static string Filled(string pattern, ExportValues values)
    {
        var parsed = NamePattern.Parse(pattern, Groups);
        Assert.Null(parsed.Error);
        return string.Join('|', parsed.Fill(values));
    }

    [Theory]
    [InlineData("{name}", "photo")]
    [InlineData("{NAME}-{Number}", "photo-007")]
    [InlineData("{date} {hash} {md5}", "2026-12-22 abc123 cafe")]
    [InlineData("{rating}", "explicit")]
    [InlineData("{Artist} - {name}", "wlop - photo")]
    [InlineData("{\u00C9QUIPE}{name}", "photo")]
    [InlineData("{series}{name}", "photo")]                        // empty token outside brackets
    [InlineData("[{series} - ]{name}", "photo")]                   // left out
    [InlineData("[by {artist}] {name}", "by wlop photo")]
    [InlineData("[{artist}, {series}]x", "x")]                     // one empty token drops the whole bracket
    [InlineData("[just text] {name}", "just text photo")]
    [InlineData("{{name}} [[{name}]]", "{name} [photo]")]
    [InlineData("[{{{artist}}}]", "{wlop}")]
    [InlineData("[a[[b]]c {series}]d", "d")]
    [InlineData("{artist}/{name}", "wlop|photo")]
    [InlineData("a/b/c", "a|b|c")]
    [InlineData("[{series}/]{name}", "photo")]                     // a slash inside a left out bracket goes with it
    [InlineData("[{artist}/]{name}", "wlop|photo")]
    [InlineData("[{series}]/{name}", "|photo")]                    // the typed slash stays; ExportNames names the empty part
    [InlineData("/x/", "|x|")]
    public void Tokens_and_brackets(string pattern, string expected) =>
        Assert.Equal(expected, Filled(pattern, Values(tags: ("artist", ["wlop"]))));

    [Fact]
    public void Missing_rating_and_md5_are_empty_tokens() =>
        Assert.Equal("x", Filled("[{rating}][{md5}]x", Values(rating: null, md5: null)));

    [Theory]
    [InlineData(FileRating.General, "general")]
    [InlineData(FileRating.Sensitive, "sensitive")]
    [InlineData(FileRating.Questionable, "questionable")]
    public void Ratings_are_words(FileRating rating, string expected) =>
        Assert.Equal(expected, Filled("{rating}", Values(rating: rating)));

    [Theory]
    [InlineData("", NamePatternProblem.Empty, 0, 0, "")]
    [InlineData("   ", NamePatternProblem.Empty, 0, 3, "   ")]
    [InlineData("a{tags}b", NamePatternProblem.UnknownToken, 1, 6, "{tags}")]
    [InlineData("{}", NamePatternProblem.UnknownToken, 0, 2, "{}")]
    [InlineData("{general}", NamePatternProblem.UnknownToken, 0, 9, "{general}")]
    [InlineData("x{name", NamePatternProblem.UnclosedToken, 1, 5, "{name")]
    [InlineData("{name{artist}", NamePatternProblem.UnclosedToken, 0, 5, "{name")]
    [InlineData("[{name]", NamePatternProblem.UnclosedToken, 1, 5, "{name")]
    [InlineData("ab[{name}", NamePatternProblem.UnclosedBracket, 2, 1, "[")]
    [InlineData("[a]]", NamePatternProblem.UnclosedBracket, 0, 1, "[")]
    [InlineData("ab]c", NamePatternProblem.StrayBracket, 2, 1, "]")]
    [InlineData("ab}c", NamePatternProblem.StrayBracket, 2, 1, "}")]
    [InlineData("[a[b]]", NamePatternProblem.NestedBracket, 2, 1, "[")]
    public void Errors_point_at_the_place(string pattern, NamePatternProblem problem, int start, int length, string text)
    {
        var parsed = NamePattern.Parse(pattern, Groups);
        Assert.Equal(new NamePatternError(problem, start, length, text), parsed.Error);
        Assert.Throws<InvalidOperationException>(() => parsed.Fill(Values()));
    }

    [Fact]
    public void Patterns_over_500_characters_are_too_long()
    {
        Assert.Null(NamePattern.Parse(new string('a', 500), Groups).Error);
        Assert.Equal(
            new NamePatternError(NamePatternProblem.TooLong, 500, 1, "b"),
            NamePattern.Parse(new string('a', 500) + "b", Groups).Error);
    }

    [Theory]
    [InlineData("{name}", false)]
    [InlineData("{rating}{md5}", false)]
    [InlineData("{{artist}}", false)]
    [InlineData("[{artist}]", true)]
    public void Uses_tags(string pattern, bool expected) =>
        Assert.Equal(expected, NamePattern.Parse(pattern, Groups).UsesTags);

    [Fact]
    public void Values_never_make_folders()
    {
        var values = Values(name: @"..\..\evil", tags: ("series", ["fate/grand_order", @"a\b"]));
        Assert.Equal(["a_b, fate_grand_order", ".._.._evil"], NamePattern.Parse("{series}/{name}", Groups).Fill(values));
    }

    [Theory]
    [InlineData(1, "a")]
    [InlineData(3, "a, b, c")]
    [InlineData(4, "a, b, c +1")]
    [InlineData(5, "a, b, c +2")]
    public void More_than_three_values(int count, string expected)
    {
        var names = new[] { "e", "d", "c", "b", "a" }[^count..];
        Assert.Equal(expected, Filled("{artist}", Values(tags: ("artist", names))));
    }
}
