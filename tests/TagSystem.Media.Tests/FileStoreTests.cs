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
        var other = FindOtherVolumeDirectory();
        if (other is null) { Assert.Skip("No second volume available to test cross-volume moves."); return; }

        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        var to = Path.Combine(other, "ts-fs-" + Guid.NewGuid().ToString("N"), "t");
        try
        {
            var ex = Assert.Throws<IOException>(() => store.MoveAtomic(a, to));
            Assert.Equal(unchecked((int)0x80070011), ex.HResult);
            Assert.Equal("1", File.ReadAllText(a));
            Assert.False(File.Exists(to));
            Assert.False(Directory.Exists(Path.GetDirectoryName(to)), "empty target directory left behind");
        }
        finally { if (File.Exists(to)) File.Delete(to); }
    }

    // A writable directory on a different device than _dir, or null.
    private string? FindOtherVolumeDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var mine = Path.GetPathRoot(_dir);
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType != DriveType.Fixed || !d.IsReady || string.Equals(d.RootDirectory.FullName, mine, StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    var probe = Directory.CreateDirectory(Path.Combine(d.RootDirectory.FullName, "ts-fs-probe-" + Guid.NewGuid().ToString("N")));
                    probe.Delete();
                    return d.RootDirectory.FullName;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }

            return null;
        }

        const string other = "/dev/shm";
        return Directory.Exists(other) && DeviceOf(other) != DeviceOf(_dir) ? other : null;
    }

    private static string DeviceOf(string path)
    {
        using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("stat", ["-c", "%d", path]) { RedirectStandardOutput = true })!;
        var output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return output;
    }

    [Fact]
    public void MoveAtomic_target_exists_has_canonical_HResult()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); var b = Path.Combine(_dir, "b");
        File.WriteAllText(a, "1"); File.WriteAllText(b, "2");
        var ex = Assert.Throws<IOException>(() => store.MoveAtomic(a, b));
        Assert.Equal(unchecked((int)0x80070050), ex.HResult);
    }

    [Fact]
    public void MoveAtomic_missing_source_is_FileNotFound_and_leaves_no_directory()
    {
        var store = new FileStore();
        var to = Path.Combine(_dir, "newdir", "deeper", "t");
        Assert.Throws<FileNotFoundException>(() => store.MoveAtomic(Path.Combine(_dir, "nope"), to));
        Assert.False(Directory.Exists(Path.Combine(_dir, "newdir")));
    }

    [Fact]
    public void MoveAtomic_rejects_NUL_in_path_instead_of_truncating()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        var b = Path.Combine(_dir, "target.jpg");
        Assert.Throws<ArgumentException>(() => store.MoveAtomic(a, b + "\0.exe"));
        Assert.Throws<ArgumentException>(() => store.MoveAtomic(a + "\0x", b));
        Assert.True(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    [Fact]
    public void MoveAtomic_handles_paths_over_260_characters()
    {
        var store = new FileStore();
        var a = Path.Combine(_dir, "a"); File.WriteAllText(a, "1");
        var deep = _dir;
        for (var i = 0; i < 6; i++) deep = Path.Combine(deep, new string((char)('a' + i), 50));
        var to = Path.Combine(deep, "target.bin");
        Assert.True(to.Length > 260);
        store.MoveAtomic(a, to);
        Assert.True(File.Exists(to));
        Assert.False(File.Exists(a));
    }

    [Fact]
    public void Constructor_validates_arguments()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileStore(retries: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileStore(retries: 11));
        Assert.Throws<ArgumentOutOfRangeException>(() => new FileStore(baseDelayMs: -1));
        _ = new FileStore(retries: 0, baseDelayMs: 0);
    }

    [Fact]
    public void Flush_rejects_non_file_streams()
    {
        Assert.Throws<ArgumentException>(() => new FileStore().Flush(new MemoryStream()));
    }

    [Fact]
    public void Enumerate_skips_symlinks()
    {
        var real = Path.Combine(_dir, "real"); File.WriteAllText(real, "x");
        var link = Path.Combine(_dir, "link");
        try { File.CreateSymbolicLink(link, real); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Cannot create symbolic links here: " + e.Message);
            return;
        }

        Assert.Equal([real], new FileStore().Enumerate(_dir).Select(f => f.Path).ToArray());
    }

    /// <summary>Final review M1-b: links to files and to folders (dangling ones too) are reparse points; plain entries and missing paths are not.</summary>
    [Fact]
    public void IsReparsePoint_tells_links_from_plain_files_and_folders()
    {
        var file = Path.Combine(_dir, "file"); File.WriteAllText(file, "x");
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "folder")).FullName;
        var fileLink = Path.Combine(_dir, "file-link");
        var folderLink = Path.Combine(_dir, "folder-link");
        var dangling = Path.Combine(_dir, "dangling");
        try
        {
            File.CreateSymbolicLink(fileLink, file);
            Directory.CreateSymbolicLink(folderLink, folder);
            File.CreateSymbolicLink(dangling, Path.Combine(_dir, "nothing"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Cannot create symbolic links here: " + e.Message);
            return;
        }

        var store = new FileStore();
        Assert.Equal([false, false, false, true, true, true],
            new[] { file, folder, Path.Combine(_dir, "missing"), fileLink, folderLink, dangling }.Select(store.IsReparsePoint));
    }

    /// <summary>
    /// Final review M1: a folder that exists but cannot be listed throws (it must not pass for an empty one); a missing folder
    /// lists nothing.
    /// </summary>
    [Fact]
    public void Listing_a_folder_that_exists_but_cannot_be_read_throws()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "needs Unix file modes");
        if (OperatingSystem.IsWindows()) return;   // never taken; the platform analyzer (CA1416) needs this form
        var store = new FileStore();
        var locked = Path.Combine(_dir, "locked");
        Directory.CreateDirectory(locked);
        File.WriteAllText(Path.Combine(locked, "f"), "x");
        var mode = File.GetUnixFileMode(locked);
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            try
            {
                _ = Directory.EnumerateFileSystemEntries(locked).Any();
                Assert.Skip("this process lists a folder of mode 000 (it runs as root)");
            }
            catch (UnauthorizedAccessException)
            {
            }

            Assert.Throws<UnauthorizedAccessException>(() => store.Enumerate(locked).ToList());
            Assert.Throws<UnauthorizedAccessException>(() => store.EnumerateEntries(locked).ToList());
        }
        finally
        {
            File.SetUnixFileMode(locked, mode);
        }

        Assert.Empty(store.Enumerate(Path.Combine(_dir, "missing")));
        Assert.Empty(store.EnumerateEntries(Path.Combine(_dir, "missing")));
    }

    /// <summary>Whether a folder holds anything at all (a files-root move's target must be empty): files, folders and hidden entries count.</summary>
    [Fact]
    public void EnumerateEntries_lists_files_and_folders_directly_inside_hidden_ones_too()
    {
        var store = new FileStore();
        var file = Path.Combine(_dir, "f"); File.WriteAllText(file, "x");
        var hidden = Path.Combine(_dir, ".hidden"); File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, File.GetAttributes(hidden) | FileAttributes.Hidden);
        var sub = Path.Combine(_dir, "sub"); Directory.CreateDirectory(Path.Combine(sub, "deeper"));

        Assert.Equal(new[] { hidden, file, sub }.Order(StringComparer.Ordinal), store.EnumerateEntries(_dir).Order(StringComparer.Ordinal));
        Assert.Equal([Path.Combine(sub, "deeper")], store.EnumerateEntries(sub));
        Assert.Empty(store.EnumerateEntries(Path.Combine(_dir, "missing")));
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
        store.Delete(p); // FileShare.Delete: deleting while readers are open succeeds
        Assert.False(File.Exists(p));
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
