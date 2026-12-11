using TagSystem.Data.Import;

namespace TagSystem.Data.Tests;

public class InFlightSetTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_second_claimant_waits_until_the_first_releases()
    {
        var set = new InFlightSet<int>();
        Assert.True(set.TryClaim(1, out var mine));
        Assert.True(mine.IsCompleted);                      // the claimant has nothing to wait for

        Assert.False(set.TryClaim(1, out var wait));
        Assert.False(wait.IsCompleted);
        Assert.False(set.TryClaim(1, out var wait2));       // still held: the same wait
        Assert.Same(wait, wait2);

        Assert.True(set.TryClaim(2, out _));                // other keys are independent

        set.Release(1);
        await wait.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(set.TryClaim(1, out _));                // free again after the release
    }

    [Fact]
    public void Releasing_an_unclaimed_key_does_nothing()
    {
        var set = new InFlightSet<string>();
        set.Release("x");
        Assert.True(set.TryClaim("x", out _));
    }

    [Fact]
    public async Task Many_claimants_take_turns_and_all_finish()
    {
        var set = new InFlightSet<int>();
        var inside = 0;
        var maxInside = 0;
        var turns = 0;

        async Task Worker()
        {
            while (!set.TryClaim(7, out var wait)) await wait;
            try
            {
                var now = Interlocked.Increment(ref inside);
                InterlockedMax(ref maxInside, now);
                await Task.Yield();
                Interlocked.Increment(ref turns);
                Interlocked.Decrement(ref inside);
            }
            finally
            {
                set.Release(7);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => Task.Run(Worker)))
            .WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal(50, turns);
        Assert.Equal(1, maxInside);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        while ((seen = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, seen) != seen)
        {
        }
    }
}
