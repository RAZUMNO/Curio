using TagSystem.Media.Platform;

namespace TagSystem.Media.Tests;

public sealed class RecycleBinVolumeCacheTests
{
    private sealed class Volumes
    {
        private int _queries;
        public long Now;
        public Dictionary<string, bool> Answers { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int Queries => Volatile.Read(ref _queries);

        public RecycleBinVolumeCache Cache() => new(root =>
        {
            Interlocked.Increment(ref _queries);
            lock (Answers) return Answers[root];
        }, () => Interlocked.Read(ref Now), ttlMs: 60_000);
    }

    [Fact]
    public void Asks_once_per_volume_root_within_the_ttl()
    {
        var v = new Volumes { Answers = { [@"C:\"] = true, [@"D:\"] = false } };
        var cache = v.Cache();

        Assert.True(cache.CanRecycle(@"C:\"));
        Assert.True(cache.CanRecycle(@"C:\"));
        Assert.True(cache.CanRecycle(@"c:\"));   // Windows roots compare case-insensitively
        Assert.Equal(1, v.Queries);
        Assert.False(cache.CanRecycle(@"D:\"));
        Assert.False(cache.CanRecycle(@"D:\"));  // a "no" is remembered as well
        Assert.Equal(2, v.Queries);
    }

    [Fact]
    public void Asks_again_once_the_ttl_has_passed()
    {
        var v = new Volumes { Answers = { [@"E:\"] = false } };
        var cache = v.Cache();
        Assert.False(cache.CanRecycle(@"E:\"));

        v.Answers[@"E:\"] = true;   // the user turned the bin on
        v.Now = 59_999;
        Assert.False(cache.CanRecycle(@"E:\"));
        Assert.Equal(1, v.Queries);
        v.Now = 60_000;
        Assert.True(cache.CanRecycle(@"E:\"));
        Assert.Equal(2, v.Queries);
        v.Now = 119_999;
        Assert.True(cache.CanRecycle(@"E:\"));
        Assert.Equal(2, v.Queries);
    }

    [Fact]
    public void Concurrent_callers_get_each_volume_root_right()
    {
        var v = new Volumes();
        for (var i = 0; i < 26; i++) v.Answers[$@"{(char)('A' + i)}:\"] = i % 2 == 0;
        var cache = v.Cache();

        Parallel.For(0, 10_000, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = TestContext.Current.CancellationToken }, i =>
        {
            var d = i % 26;
            Assert.Equal(d % 2 == 0, cache.CanRecycle($@"{(char)('A' + d)}:\"));
        });

        Assert.InRange(v.Queries, 26, 26 * 8);   // at most one query per root per racing caller, never one per call
    }
}
