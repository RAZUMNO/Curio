using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Repositories;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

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
        private int _returned;

        public Func<int, Exception?> FailOnCall { get; init; } = _ => null;
        public int Calls => Volatile.Read(ref _calls);
        public int Returned => Volatile.Read(ref _returned);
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
            Interlocked.Increment(ref _returned);
            return index;
        }
    }

    /// <summary>
    /// Loads from a library's DB as the real loader does, but stops until <see cref="Open"/>: holding its reader open, or
    /// (<c>openLate</c>) before opening it, as a load that the thread pool runs late.
    /// </summary>
    private sealed class DbGatedLoader(bool openLate)
    {
        private readonly ManualResetEventSlim _gate = new();
        private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public SqliteDatabase Db { get; set; } = null!;
        public Task Started => _started.Task;

        public void Open() => _gate.Set();

        public HammingIndex Load()
        {
            if (openLate) Wait();
            using var c = Db.OpenReader();
            if (!openLate) Wait();
            return new HammingIndex();
        }

        private void Wait()
        {
            _started.TrySetResult();
            if (!_gate.Wait(Timeout)) throw new TimeoutException("the test never opened the loader");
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

    /// <summary>An import of a non-image or of known bytes never awaits the load its lease started (ts-ahp.20).</summary>
    [Fact]
    public async Task Dispose_waits_for_a_load_in_flight()
    {
        var loader = new GatedLoader();
        var near = new NearMatchIndex(loader.Load, new FakeClock(0), 300_000);
        using (near.Lease()) await loader.Started.WaitAsync(Timeout, Ct);
        var disposing = near.DisposeAsync().AsTask();
        Assert.False(disposing.IsCompleted);

        loader.Open();
        await disposing.WaitAsync(Timeout, Ct);
        Assert.Equal(1, loader.Returned);
    }

    [Fact]
    public async Task Nothing_loads_after_dispose()
    {
        var loader = new GatedLoader();
        loader.Open();
        var near = new NearMatchIndex(loader.Load, new FakeClock(0), 300_000);
        await near.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => near.Lease());
        await Assert.ThrowsAsync<ObjectDisposedException>(() => near.GetAsync());
        Assert.Equal(0, loader.Calls);
    }

    /// <summary>
    /// ts-ahp.20: an import of a non-image never awaits the load its lease started. Closing the library waits for that
    /// load, so afterwards nothing under the library folder is open (on Windows it could not be moved or deleted).
    /// </summary>
    [Fact]
    public async Task Closing_the_library_waits_for_a_load_an_import_left_running()
    {
        var loader = new DbGatedLoader(openLate: false);
        await using var f = await PipelineFixture.CreateAsync(nearLoader: loader.Load);
        loader.Db = f.Session.Db;
        await File.WriteAllTextAsync(f.Src("a.txt"), "not an image", Ct);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.txt"))).Kind);
        await loader.Started.WaitAsync(Timeout, Ct);   // the load holds its reader

        var root = f.Session.Layout.LibraryRoot;
        var closing = f.CloseAsync();
        var closedFirst = await Task.WhenAny(closing, Task.Delay(300, Ct)) == closing;
        loader.Open();
        await closing.WaitAsync(Timeout, Ct);
        Assert.False(closedFirst, "the library closed while the load still held a reader");
        Assert.Empty(TempDir.OpenFilesUnder(root));
    }

    /// <summary>
    /// ts-ahp.20: a load that reaches the DB only after the session closed (here its owner never disposed the index)
    /// cannot open a reader there: one would go to a fresh pool that nothing clears and hold library.db for good.
    /// </summary>
    [Fact]
    public async Task A_load_that_runs_after_the_session_closed_opens_no_reader()
    {
        var loader = new DbGatedLoader(openLate: true);
        await using var f = await PipelineFixture.CreateAsync(nearLoader: loader.Load);
        loader.Db = f.Session.Db;
        await File.WriteAllTextAsync(f.Src("a.txt"), "not an image", Ct);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.txt"))).Kind);
        await loader.Started.WaitAsync(Timeout, Ct);   // the load has not opened its reader yet

        var root = f.Session.Layout.LibraryRoot;
        await f.Pipeline.DisposeAsync();
        await f.Session.DisposeAsync();
        loader.Open();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => f.NearMatch.GetAsync().WaitAsync(Timeout, Ct));
        Assert.Empty(TempDir.OpenFilesUnder(root));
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

    [Fact]
    public async Task Load_includes_ignored_phashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        static byte[] Sha(byte b) { var x = new byte[32]; x[0] = b; return x; }
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            // A file skipped in Import review, and one whose deletion is remembered: both hash-only entries.
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(1), KnownHashStatus.Ignored, null, null, 0xF0UL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(2), KnownHashStatus.Deleted, null, null, 0xF0F0_0000UL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(3), KnownHashStatus.Ignored, null, null, null, false), 1);
            return 0;
        }, Ct);

        var index = await f.NearMatch.GetAsync();

        Assert.Equal(2, index.Count);   // the ignored row without a pHash has nothing to scan
        Assert.Equal((new PHashRef(null, Hash256.FromBytes(Sha(1))), 1), index.FindNearest(0xF1UL, 8));
        Assert.Equal((new PHashRef(null, Hash256.FromBytes(Sha(2))), 0), index.FindNearest(0xF0F0_0000UL, 0));
    }
}
