namespace Curio.Data.Tests;

/// <summary>
/// A temp folder for one test. Disposing it deletes it and fails the test when this process still has a file open in it
/// (seen on Linux through <c>/proc/self/fd</c>): on Windows that delete fails with "being used by another process", so a
/// handle left open (a SQLite connection that was not closed, or work that outlived its library) fails on Linux too.
/// It clears no connection pool: a database's own dispose must let go of its files.
/// </summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("ts-data-").FullName;

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        var open = OpenFilesUnder(Path);
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (UnauthorizedAccessException)
        {
            // Git's object files are read-only, and Windows deletes no read-only file.
            ClearReadOnly(Path);
            Directory.Delete(Path, recursive: true);
        }

        AssertNoneOpen(open, "at the end of the test");
    }

    /// <summary>
    /// Runs <paramref name="use"/>, a garbage collection, then <paramref name="close"/>, all with the finalizer thread held
    /// (<see cref="FinalizerStall"/>), and asserts that nothing under <paramref name="dir"/> is open afterwards. A SQLite
    /// command that <paramref name="use"/> leaves undisposed is then dead but its statement unfinalized when its connection
    /// closes, and <c>sqlite3_close_v2</c> leaves such a connection open, holding its files, until the finalizer runs.
    /// Without the stall that happens only when a collection lands just before a close; Windows CI met it as a teardown
    /// that could not delete <c>library.db</c>. Only a connection that <paramref name="close"/> closes is checked fully: a
    /// pooled reader that <paramref name="use"/> gave back had its live commands disposed then.
    /// </summary>
    public static async Task AssertClosesWithFinalizersHeldAsync(string dir, Func<Task> use, Func<Task> close)
    {
        IReadOnlyList<string> open;
        using (FinalizerStall.Begin())
        {
            await use();
            GC.Collect();
            await close();
            open = OpenFilesUnder(dir);
        }

        // Let a stuck connection go, so this failure, not the folder's teardown check, is the one reported.
        if (open.Count > 0) GC.WaitForPendingFinalizers();
        AssertNoneOpen(open, "after closing with the finalizer thread held (a SQLite command not disposed?)");
    }

    /// <summary>The files under <paramref name="dir"/> this process has open; empty on other systems than Linux.</summary>
    public static IReadOnlyList<string> OpenFilesUnder(string dir)
    {
        if (!OperatingSystem.IsLinux()) return [];
        var prefix = System.IO.Path.TrimEndingDirectorySeparator(dir) + "/";
        var open = new List<string>();
        foreach (var fd in new DirectoryInfo("/proc/self/fd").EnumerateFileSystemInfos())
        {
            string? target;
            try
            {
                target = fd.LinkTarget;
            }
            catch (IOException)
            {
                continue;   // closed while listed
            }

            if (target is not null && target.StartsWith(prefix, StringComparison.Ordinal)) open.Add(target);
        }

        open.Sort(StringComparer.Ordinal);
        return open;
    }

    // Links are neither followed nor changed: what they point to is not this folder's.
    private static void ClearReadOnly(string dir)
    {
        var all = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(dir).EnumerateFiles("*", all)) file.IsReadOnly = false;
    }

    private static void AssertNoneOpen(IReadOnlyList<string> open, string when)
    {
        if (open.Count > 0)
            Assert.Fail($"Still open {when} (on Windows the folder cannot be deleted): {string.Join(", ", open)}");
    }
}
