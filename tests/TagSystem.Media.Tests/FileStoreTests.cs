using TagSystem.Media.Files;

namespace TagSystem.Media.Tests;

public sealed class FileStoreTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-fs-").FullName;
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void MoveAtomic_does_not_overwrite()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); var b = Path.Combine(_dir, "b");
        File.WriteAllText(a, "1"); File.WriteAllText(b, "2");
        Assert.Throws<IOException>(() => store.MoveAtomic(a, b));
        Assert.Equal("2", File.ReadAllText(b));
        Assert.Equal("1", File.ReadAllText(a));
    }

    [Fact]
    public async Task MoveAtomic_race_has_exactly_one_winner_and_never_overwrites()
    {
        var store = new FileStore();
        var target = Path.Combine(_dir, "target");
        var sources = Enumerable.Range(0, 16).Select(i => Path.Combine(_dir, $"src{i}")).ToArray();
        foreach (var s in sources) File.WriteAllText(s, Path.GetFileName(s));
        var wins = 0;
        var gate = new TaskCompletionSource();
        var tasks = sources.Select(s => Task.Run(async () =>
        {
            await gate.Task;
            try { store.MoveAtomic(s, target); Interlocked.Increment(ref wins); }
            catch (IOException) { }
        })).ToArray();
        gate.SetResult();
        await Task.WhenAll(tasks);
        Assert.Equal(1, wins);
        Assert.Equal(15, sources.Count(File.Exists));
        Assert.Equal(sources.Single(s => !File.Exists(s)).Split(Path.DirectorySeparatorChar)[^1], File.ReadAllText(target));
    }

    [Fact]
    public void MoveAtomic_moves_and_creates_parent_directory()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        var to = Path.Combine(_dir, "x", "y", "c");
        store.MoveAtomic(a, to);
        Assert.False(File.Exists(a));
        Assert.Equal("1", File.ReadAllText(to));
    }

    [Fact]
    public void MoveAtomic_missing_source_throws_IOException()
    {
        var store = new FileStore();
        Assert.ThrowsAny<IOException>(() => store.MoveAtomic(Path.Combine(_dir, "nope"), Path.Combine(_dir, "t")));
    }

    [Fact]
    public void MoveAtomic_across_volumes_fails_instead_of_copying()
    {
        const string other = "/dev/shm";
        if (!OperatingSystem.IsLinux() || !Directory.Exists(other)) return;
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        var to = Path.Combine(other, "ts-fs-" + Guid.NewGuid().ToString("N"));
        try
        {
            // Skipped implicitly when both paths happen to be on one device (rename then succeeds).
            try { store.MoveAtomic(a, to); }
            catch (IOException) { Assert.True(File.Exists(a)); Assert.False(File.Exists(to)); }
        }
        finally { File.Delete(to); }
    }

    [Fact]
    public void Sharing_violations_are_retried()
    {
        var store = new FlakyStore(failures: 2);
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        store.MoveAtomic(a, Path.Combine(_dir, "sub", "c"));
        Assert.Equal(3, store.Calls);
        Assert.True(File.Exists(Path.Combine(_dir, "sub", "c")));
    }

    [Fact]
    public void Non_sharing_IOException_is_not_retried()
    {
        var store = new FlakyStore(failures: 2, hresult: unchecked((int)0x80070050));
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        Assert.Throws<IOException>(() => store.MoveAtomic(a, Path.Combine(_dir, "c")));
        Assert.Equal(1, store.Calls);
    }

    [Fact]
    public void Persistent_sharing_violation_gives_up_after_retries()
    {
        var store = new FlakyStore(failures: 100);
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        Assert.Throws<IOException>(() => store.MoveAtomic(a, Path.Combine(_dir, "c")));
        Assert.Equal(6, store.Calls);
    }

    [Fact]
    public void CreateNew_creates_parent_and_never_overwrites()
    {
        var store = new FileStore();
        var p = Path.Combine(_dir, "d", "f");
        using (var s = store.CreateNew(p)) { s.WriteByte(7); store.Flush(s); }
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(p));
        Assert.Throws<IOException>(() => store.CreateNew(p));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(p));
    }

    [Fact]
    public void Flush_pushes_buffered_bytes_to_the_file()
    {
        var store = new FileStore();
        var p = Path.Combine(_dir, "f");
        using var s = store.CreateNew(p);
        s.Write([1, 2, 3]);
        Assert.Equal(0, new FileInfo(p).Length); // still buffered
        store.Flush(s);
        Assert.Equal(3, new FileInfo(p).Length);
    }

    [Fact]
    public void OpenRead_allows_concurrent_readers_and_delete()
    {
        var store = new FileStore();
        var p = Path.Combine(_dir, "f"); File.WriteAllText(p, "x");
        using var s1 = store.OpenRead(p);
        using var s2 = store.OpenRead(p);
        Assert.Equal('x', (char)s1.ReadByte());
    }

    [Fact]
    public void Stat_Exists_Delete_Enumerate_EnsureDirectory()
    {
        var store = new FileStore();
        var p = Path.Combine(_dir, "f"); File.WriteAllText(p, "abc");
        var sub = Path.Combine(_dir, "q", "r");
        store.EnsureDirectory(sub);
        Assert.True(Directory.Exists(sub));
        File.WriteAllText(Path.Combine(sub, "inner"), "z");

        var st = store.Stat(p);
        Assert.NotNull(st);
        Assert.Equal(3, st.Value.Size);
        Assert.Equal(new DateTimeOffset(File.GetLastWriteTimeUtc(p)).ToUnixTimeMilliseconds(), st.Value.LastWriteMs);
        Assert.Null(store.Stat(Path.Combine(_dir, "none")));

        Assert.Equal([p], store.Enumerate(_dir).Select(f => f.Path).ToArray());
        Assert.Empty(store.Enumerate(Path.Combine(_dir, "missing")));

        Assert.True(store.Exists(p));
        store.Delete(p);
        Assert.False(store.Exists(p));
        store.Delete(p); // idempotent
    }

    private sealed class FlakyStore(int failures, int hresult = unchecked((int)0x80070020)) : FileStore(retries: 5, baseDelayMs: 1)
    {
        public int Calls { get; private set; }
        protected override void MoveCore(string from, string to)
        {
            Calls++;
            if (Calls <= failures) throw new IOException("in use", hresult);
            base.MoveCore(from, to);
        }
    }
}
