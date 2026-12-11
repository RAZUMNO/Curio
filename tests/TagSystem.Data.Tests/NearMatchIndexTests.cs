using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Data.Import;

namespace TagSystem.Data.Tests;

public class NearMatchIndexTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A loader that blocks until <see cref="Open"/> and then returns one stored file (id 1, hash 0).</summary>
    private sealed class GatedLoader
    {
        private readonly ManualResetEventSlim _gate = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _calls;

        public Func<int, Exception?> FailOnCall { get; init; } = _ => null;
        public int Calls => Volatile.Read(ref _calls);
        public Task Started => _started.Task;

        public void Open() => _gate.Set();

        public HammingIndex Load()
        {
            var call = Interlocked.Increment(ref _calls);
            _started.TrySetResult();
            if (!_gate.Wait(Timeout)) throw new TimeoutException("the test never opened the loader");
            if (FailOnCall(call) is { } e) throw e;
            var index = new HammingIndex();
            index.Add(0, new PHashRef(1, null));
            return index;
        }
    }

    [Fact]
    public async Task A_lease_starts_loading_in_the_background()
    {
        var loader = new GatedLoader();
        var near = new NearMatchIndex(loader.Load, new FakeClock(0), 300_000);
        Assert.False(near.IsLoaded);
        using (near.Lease())
        {
            await loader.Started.WaitAsync(Timeout, Ct);
            loader.Open();
            await near.GetAsync().WaitAsync(Timeout, Ct);
            Assert.True(near.IsLoaded);
        }

        Assert.Equal(1, loader.Calls);
    }

    [Fact]
    public async Task Mutations_made_while_loading_are_replayed_in_order()
    {
        var loader = new GatedLoader();
        var near = new NearMatchIndex(loader.Load, new FakeClock(0), 300_000);
        var sha = new Hash256(9, 9, 9, 9);
        using var lease = near.Lease();
        near.IfLoaded(i => i.Add(0xFF, new PHashRef(null, sha)));
        near.IfLoaded(i => i.Promote(sha, 5));
        Assert.False(near.IsLoaded);

        loader.Open();
        var index = await near.GetAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(2, index.Count);
        Assert.Equal(new PHashRef(5, null), index.FindNearest(0xFF, 0)!.Value.Ref);

        near.IfLoaded(i => i.Add(0xF0F0, new PHashRef(6, null)));   // loaded: applied at once
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public async Task Mutations_while_unloaded_are_skipped()
    {
        var loader = new GatedLoader();
        loader.Open();
        var clock = new FakeClock(0);
        var near = new NearMatchIndex(loader.Load, clock, 300_000);
        near.IfLoaded(i => i.Add(0xFF, new PHashRef(7, null)));      // nothing loaded or loading: the DB is the truth
        Assert.Equal(1, (await near.GetAsync().WaitAsync(Timeout, Ct)).Count);

        clock.NowMs += 300_000;
        Assert.True(near.DropIfIdle());
        near.IfLoaded(i => i.Add(0xFF, new PHashRef(8, null)));      // dropped: skipped as well
        Assert.Equal(1, (await near.GetAsync().WaitAsync(Timeout, Ct)).Count);
        Assert.Equal(2, loader.Calls);
    }

    [Fact]
    public async Task Drop_waits_for_every_lease_and_the_idle_time()
    {
        var loader = new GatedLoader();
        loader.Open();
        var clock = new FakeClock(0);
        var near = new NearMatchIndex(loader.Load, clock, 300_000);
        Assert.False(near.DropIfIdle());                              // nothing to drop

        var first = near.Lease();
        await near.GetAsync().WaitAsync(Timeout, Ct);
        clock.NowMs += 600_000;
        Assert.False(near.DropIfIdle());                              // a lease is held

        first.Dispose();
        first.Dispose();                                              // a second dispose must not release another lease
        Assert.False(near.DropIfIdle());                              // the release counts as a use
        using (near.Lease())
        {
            clock.NowMs += 600_000;
            Assert.False(near.DropIfIdle());
        }

        clock.NowMs += 299_999;
        Assert.False(near.DropIfIdle());
        clock.NowMs += 1;
        Assert.True(near.DropIfIdle());
        Assert.False(near.IsLoaded);
    }

    [Fact]
    public async Task A_failed_load_is_retried_without_its_queued_mutations()
    {
        var loader = new GatedLoader { FailOnCall = call => call == 1 ? new InvalidOperationException("db gone") : null };
        var near = new NearMatchIndex(loader.Load, new FakeClock(0), 300_000);
        using var lease = near.Lease();
        var failing = near.GetAsync();
        near.IfLoaded(i => i.Add(0xFF, new PHashRef(7, null)));      // queued on the load that will fail

        loader.Open();
        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.WaitAsync(Timeout, Ct));
        Assert.False(near.IsLoaded);
        near.IfLoaded(i => i.Add(0xFF, new PHashRef(8, null)));      // unloaded after the failure: skipped

        var index = await near.GetAsync().WaitAsync(Timeout, Ct);
        Assert.Equal(1, index.Count);
        Assert.Equal(2, loader.Calls);
    }

    [Fact]
    public async Task Loads_for_imports_drops_when_idle_and_reloads_held_items()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var a = PipelineFixture.Photoish(512, 384, 1)) a.WriteToFile(f.Src("a.png"));
        using (var a = PipelineFixture.Photoish(512, 384, 1))
        using (var half = a.Resize(0.5)) half.Jpegsave(f.Src("b.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("b.jpg"))).Kind);

        Assert.True(f.NearMatch.IsLoaded);
        Assert.Equal(2, (await f.NearMatch.GetAsync()).Count);
        Assert.False(f.NearMatch.DropIfIdle());
        f.Clock.NowMs += 300_000;
        Assert.True(f.NearMatch.DropIfIdle());
        Assert.False(f.NearMatch.IsLoaded);

        var index = await f.NearMatch.GetAsync();
        Assert.Equal(2, index.Count);                    // the stored file and the held newcomer, read back from the DB
    }
}
