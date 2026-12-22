using Curio.App.Services;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class FolderWalkerTests
{
    private static string Write(string root, string relative)
    {
        var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, relative);
        return path;
    }

    private static List<string> Walk(string root, IReadOnlyList<string>? excluded = null, List<string>? unreadable = null) =>
        [.. FolderWalker.Enumerate(root, excluded ?? [], p => unreadable?.Add(p), TestContext.Current.CancellationToken)
            .Select(p => Path.GetRelativePath(root, p).Replace(Path.DirectorySeparatorChar, '/'))];

    private static void Link(Action create)
    {
        try
        {
            create();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip($"Links cannot be created here: {e.Message}");
        }
    }

    [Fact]
    public void Recurses_in_name_order()
    {
        using var tmp = new TempDir();
        foreach (var f in new[] { "c.png", "b/z.png", "b/a/deep.png", "a.png", "B2.png" }) Write(tmp.Path, f);

        Assert.Equal(["a.png", "b/a/deep.png", "b/z.png", "B2.png", "c.png"], Walk(tmp.Path));
    }

    [Fact]
    public void Skips_hidden_and_dot_entries()
    {
        using var tmp = new TempDir();
        Write(tmp.Path, "seen.png");
        var hidden = Write(tmp.Path, ".hidden.png");
        Write(tmp.Path, ".cache/inside.png");
        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(hidden, FileAttributes.Hidden);
            new DirectoryInfo(Path.Combine(tmp.Path, ".cache")).Attributes |= FileAttributes.Hidden;
        }

        Assert.Equal(["seen.png"], Walk(tmp.Path));
    }

    [Fact]
    public void Skips_system_entries()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("The System attribute exists on Windows only.");
        using var tmp = new TempDir();
        Write(tmp.Path, "seen.png");
        var system = Write(tmp.Path, "system.png");
        File.SetAttributes(system, FileAttributes.System);
        try
        {
            Assert.Equal(["seen.png"], Walk(tmp.Path));
        }
        finally
        {
            File.SetAttributes(system, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Does_not_follow_symlinks()
    {
        using var tmp = new TempDir();
        var outside = Path.Combine(tmp.Path, "outside");
        var target = Write(outside, "target.png");
        var root = Path.Combine(tmp.Path, "root");
        Write(root, "real.png");
        Link(() => File.CreateSymbolicLink(Path.Combine(root, "file-link.png"), target));
        Link(() => Directory.CreateSymbolicLink(Path.Combine(root, "folder-link"), outside));
        Link(() => File.CreateSymbolicLink(Path.Combine(root, "dangling.png"), Path.Combine(outside, "gone.png")));

        Assert.Equal(["real.png"], Walk(root));
        Assert.Empty(Walk(Path.Combine(root, "folder-link")));   // a link given as the folder is not followed either
    }

    [Fact]
    public void Skips_excluded_folders()
    {
        using var tmp = new TempDir();
        Write(tmp.Path, "a.png");
        Write(tmp.Path, "lib/library.db");
        Write(tmp.Path, "lib2/kept.png");
        var excluded = Path.Combine(tmp.Path, "LIB") + Path.DirectorySeparatorChar;   // trailing separator, other case
        if (!OperatingSystem.IsWindows()) excluded = excluded.Replace(tmp.Path.ToUpperInvariant(), tmp.Path, StringComparison.Ordinal);

        Assert.Equal(["a.png", "lib2/kept.png"], Walk(tmp.Path, [excluded]));
        Assert.Empty(Walk(Path.Combine(tmp.Path, "lib"), [excluded]));
    }

    [Fact]
    public void Skips_excluded_folders_reached_through_a_link()
    {
        using var tmp = new TempDir();
        var lib = Path.Combine(tmp.Path, "lib");
        Write(lib, "files/ab/stored.png");
        var alias = Path.Combine(tmp.Path, "alias");
        Link(() => Directory.CreateSymbolicLink(alias, lib));

        Assert.Empty(Walk(Path.Combine(alias, "files"), [lib]));
    }

    [Fact]
    public void Reports_unreadable_folder_and_continues()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("Unix file modes.");
            return;
        }

        using var tmp = new TempDir();
        Write(tmp.Path, "a.png");
        Write(tmp.Path, "locked/b.png");
        Write(tmp.Path, "z.png");
        var locked = Path.Combine(tmp.Path, "locked");
        File.SetUnixFileMode(locked, UnixFileMode.None);
        try
        {
            if (CanList(locked)) Assert.Skip("This user can list any folder.");
            var unreadable = new List<string>();

            Assert.Equal(["a.png", "z.png"], Walk(tmp.Path, unreadable: unreadable));
            Assert.Equal([locked], unreadable);
        }
        finally
        {
            File.SetUnixFileMode(locked, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        static bool CanList(string folder)
        {
            try
            {
                _ = Directory.GetFiles(folder);
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    [Fact]
    public void Stops_on_cancel()
    {
        using var tmp = new TempDir();
        for (var i = 0; i < 5; i++) Write(tmp.Path, $"{i}.png");
        using var cts = new CancellationTokenSource();
        var seen = 0;

        Assert.Throws<OperationCanceledException>(() =>
        {
            foreach (var _ in FolderWalker.Enumerate(tmp.Path, [], _ => { }, cts.Token))
            {
                seen++;
                cts.Cancel();
            }
        });
        Assert.Equal(1, seen);
    }

    [Fact]
    public void Reports_an_entry_that_can_no_longer_be_looked_at()
    {
        using var tmp = new Curio.Data.Tests.TempDir();
        var a = Path.Combine(tmp.Path, "a.png");
        var b = Path.Combine(tmp.Path, "b.png");
        File.WriteAllText(a, "a");
        File.WriteAllText(b, "b");
        var unreadable = new List<string>();
        var found = new List<string>();

        foreach (var file in FolderWalker.Enumerate(tmp.Path, [], unreadable.Add, TestContext.Current.CancellationToken))
        {
            found.Add(file);
            File.Delete(b);   // listed already, gone before it is looked at
        }

        Assert.Equal([a], found);
        Assert.Equal([b], unreadable);
    }
}
