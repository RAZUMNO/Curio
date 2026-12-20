using System.Text;

namespace TagSystem.Media.Tests;

/// <summary>
/// Builds large test inputs (up to megabytes of SVG text) without <c>ArrayPool&lt;char&gt;.Shared</c>. string.Concat over a
/// sequence and interpolated strings grow their buffer through that pool, and the pool keeps every returned buffer, so the
/// multi-megabyte ones stayed alive for the rest of the test process (about 70 MiB after the SVG pre-scan tests alone, over
/// 150 MiB after a full run), and a test that measures the whole process's GC heap counted them (fix round 5).
/// </summary>
internal static class TestText
{
    /// <summary><paramref name="piece"/> written <paramref name="count"/> times, in one allocation.</summary>
    public static string Repeat(string piece, int count) =>
        string.Create(piece.Length * count, piece, static (span, p) =>
        {
            for (var at = 0; at < span.Length; at += p.Length) p.CopyTo(span[at..]);
        });

    /// <summary>The items 0 to <paramref name="count"/> − 1, one after the other.</summary>
    public static string Join(int count, Func<int, string> item)
    {
        var text = new StringBuilder();
        for (var i = 0; i < count; i++) text.Append(item(i));
        return text.ToString();
    }
}
