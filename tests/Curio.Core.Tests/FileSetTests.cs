using Curio.Core.Search;

namespace Curio.Core.Tests;

public class FileSetTests
{
    private static FileSet Set(params long[] ids) => FileSet.FromSorted(ids);

    // Few ids, many ids, or a dense run, so that both forms and every mix of them come up.
    private static HashSet<int> Draw(Random random, int range)
    {
        var count = random.Next(3) switch { 0 => random.Next(4), 1 => random.Next(range / 40 + 2), _ => random.Next(range) };
        var ids = new HashSet<int>();
        var from = random.Next(range);
        var dense = random.Next(4) == 0;
        for (var i = 0; i < count; i++) ids.Add(dense ? (from + i) % range : random.Next(range));
        return ids;
    }

    private static FileSet Of(HashSet<int> ids) => FileSet.FromSorted([.. ids.Order().Select(i => (long)i)]);

    private static void Same(HashSet<int> expected, FileSet actual)
    {
        Assert.Equal(expected.Order(), actual.ToArray());
        Assert.Equal(expected.Count, actual.Count);
        var max = expected.Count == 0 ? 0 : expected.Max();
        Assert.True(actual.Bytes <= 64 + Math.Min(4L * expected.Count, (max / 64 + 1) * 8L), $"{actual.Bytes} bytes for {expected.Count} ids up to {max}");
    }

    [Fact]
    public void Set_operations_match_a_hash_set()
    {
        var random = new Random(5);
        for (var round = 0; round < 2_000; round++)
        {
            var range = round % 2 == 0 ? 200 : 20_000;
            HashSet<int> x = Draw(random, range), y = Draw(random, round % 3 == 0 ? 200 : range), z = Draw(random, range);
            FileSet a = Of(x), b = Of(y), c = Of(z);

            Same(x, a);
            Same([.. x.Intersect(y)], a.And(b));
            Same([.. x.Union(y)], a.Or(b));
            Same([.. x.Except(y)], a.AndNot(b));
            Same([.. x.Union(y).Union(z)], FileSet.Union([a, b, c]));
            for (var i = 0; i < 20; i++)
            {
                var id = random.Next(-2, range + 100);
                Assert.Equal(x.Contains(id), a.Contains(id));
            }

            // The inputs are as they were.
            Same(x, a);
            Same(y, b);
            Same(z, c);
        }
    }

    [Fact]
    public void Sparse_and_dense_take_the_smaller_form()
    {
        Assert.Equal(64, FileSet.Empty.Bytes);
        Assert.Equal(64 + 8, Set(1_000_000, 2_000_000).Bytes);                        // two ints
        Assert.Equal(64 + 16 * 8, Set([.. Enumerable.Range(0, 1_000).Select(i => (long)i)]).Bytes);   // sixteen words
        var sparseAgain = Set([.. Enumerable.Range(0, 1_000).Select(i => (long)i)]).And(Set(3, 999));
        Assert.Equal(64 + 8, sparseAgain.Bytes);
        Assert.Equal([3, 999], sparseAgain.ToArray());
    }

    [Fact]
    public void Empty_results_and_the_largest_id_work()
    {
        Assert.Equal(0, Set(1, 2).And(Set(3)).Count);
        Assert.Empty(FileSet.Union([]).ToArray());
        var top = Set(int.MaxValue);
        Assert.True(top.Contains(int.MaxValue));
        Assert.False(top.Contains(1L << 32 | 1));
        Assert.False(Set(1).Contains(1L << 32 | 1));
        Assert.False(Set(0).Contains(-1));
    }

    [Theory]
    [InlineData(new long[] { -1 }, typeof(OverflowException))]
    [InlineData(new long[] { 2147483648 }, typeof(OverflowException))]
    [InlineData(new long[] { 1, 4294967298 }, typeof(OverflowException))]
    [InlineData(new long[] { 5, 5 }, typeof(ArgumentException))]
    [InlineData(new long[] { 5, 4 }, typeof(ArgumentException))]
    public void Ids_that_do_not_fit_are_refused(long[] ids, Type error) => Assert.Throws(error, () => FileSet.FromSorted(ids));

    [Fact]
    public void Negated_terms_combine()
    {
        var random = new Random(9);
        var all = Enumerable.Range(0, 64).ToList();
        for (var round = 0; round < 2_000; round++)
        {
            var (x, y) = (Draw(random, 64), Draw(random, 64));
            var a = new SetTerm(Of(x), random.Next(2) == 0);
            var b = new SetTerm(Of(y), random.Next(2) == 0);
            bool InA(int id) => x.Contains(id) != a.Not;
            bool InB(int id) => y.Contains(id) != b.Not;

            Assert.Equal(all.Where(id => InA(id) && InB(id)), Matches(SetTerm.And(a, b)));
            Assert.Equal(all.Where(id => InA(id) || InB(id)), Matches(SetTerm.Or(a, b)));
            Assert.Equal(all.Where(id => !InA(id)), Matches(a.Negate()));
        }

        IEnumerable<int> Matches(SetTerm term) => all.Where(id => term.Set.Contains(id) != term.Not);
    }
}
