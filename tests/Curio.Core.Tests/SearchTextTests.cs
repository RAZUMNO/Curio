using Curio.Core.Search;
using Curio.Core.Tags;

namespace Curio.Core.Tests;

public class SearchTextTests
{
    private static ParseResult Parse(string text) => SearchParser.Parse(text, DateTimeOffset.UnixEpoch, TimeZoneInfo.Utc);

    [Theory]
    [InlineData("folder:Fate/Saber", "Fate", "Saber")]
    [InlineData("folder:\"My pictures/2024\"", "My pictures", "2024")]
    [InlineData("folder:/none", "none")]
    [InlineData("folder:/None", "None")]
    [InlineData("folder:none/x", "none", "x")]
    [InlineData("folder:-x", "-x")]
    [InlineData("folder:a(b)", "a(b)")]
    [InlineData("folder:\"a(b\"", "a(b")]
    [InlineData("folder:\"a)\"", "a)")]
    [InlineData("folder:\"a|b\"", "a|b")]
    [InlineData("folder:*a", "*a")]
    [InlineData("folder:\"<5\"", "<5")]
    [InlineData("folder:\"a\\\"b\\\\\"", "a\"b\\")]
    [InlineData("folder:a\\b", "a\\b")]
    [InlineData("folder:re:zero", "re:zero")]
    public void QuoteFolder_reads_back(string written, params string[] path)
    {
        Assert.Equal(written, SearchText.QuoteFolder(path));
        AssertReadsBack(path);
    }

    [Fact]
    public void QuoteFolder_reads_back_random_names()
    {
        string[] pieces = ["a", "B", "1", " ", "_", "-", ":", "：", "(", ")", "|", "\"", "\\", "*", "<", ">", "=", "é", "漢", "😀",
            "none", "folder", "[", "]", "／"];
        var random = new Random(34);
        for (var n = 0; n < 1_000;)
        {
            var path = Enumerable.Range(0, random.Next(1, 4))
                .Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 8)).Select(_ => pieces[random.Next(pieces.Length)])).Trim())
                .ToArray();
            if (path.Any(p => p.Length == 0)) continue;
            n++;
            AssertReadsBack(path);
        }
    }

    private static void AssertReadsBack(string[] path)
    {
        var written = SearchText.QuoteFolder(path);
        var term = new PredicateNode(new FolderPredicate(path));
        foreach (var (text, node) in new (string, SearchNode)[]
        {
            (written, term),
            ("-" + written, new NotNode(term)),
            ($"({written})", term),
            ($"( {written} | {written} )", new OrNode([term, term])),
        })
        {
            var result = Parse(text);
            Assert.True(result.Query is AndNode { Terms: [var only] } && only.Equals(node), $"{string.Join('/', path)} written as {text}");
            // The names themselves, not only their keys.
            Assert.All(result.Folders, f => Assert.Equal(path, f.Path));
        }
    }
}
