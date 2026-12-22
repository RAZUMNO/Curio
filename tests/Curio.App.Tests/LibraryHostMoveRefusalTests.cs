using Curio.App.Services;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Media.Files;

namespace Curio.App.Tests;

/// <summary>No refusal of an unfinished files-root move keeps the library from opening or coming back (final review J-C2).</summary>
public sealed class LibraryHostMoveRefusalTests
{
    public static TheoryData<string> Keys() =>
    [
        .. typeof(MoveFilesRoot).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.GetRawConstantValue() is string v && v.StartsWith("move_files_root.", StringComparison.Ordinal))
            .Select(f => (string)f.GetRawConstantValue()!),
    ];

    private static void SetPendingMove(HostFixture f, string target) =>
        f.Sql($"INSERT INTO settings(key, value) VALUES ('files_root_move_pending', '{target.Replace("'", "''", StringComparison.Ordinal)}')");

    private static HostOptions Refusing(HostFixture f, string key) => f.Options() with { ResumeMoveHook = () => throw new MoveRefusedException(key) };

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Every_refusal_of_a_pending_move_is_a_notice_and_the_library_opens(string key)
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var target = Path.Combine(f.Tmp.Path, "new-files");
        SetPendingMove(f, target);

        await using var host = await f.OpenAsync(options: Refusing(f, key));

        var notice = Assert.Single(host.StartupNotices.OfType<MovePendingNotice>());
        Assert.Equal(key, notice.Error);
        Assert.Equal(target, host.Move.PendingTarget);
    }

    [Theory]
    [MemberData(nameof(Keys))]
    public async Task Every_refusal_lets_the_library_come_back_when_the_files_folder_is_found_again(string key)
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        SetPendingMove(f, Path.Combine(f.Tmp.Path, "new-files"));
        Directory.Move(f.FilesRoot, f.FilesRoot + "-away");
        await using var host = await f.OpenAsync(options: Refusing(f, key));
        Assert.False(host.Session.FilesRootAvailable);
        var notices = new List<HostNotice>();
        host.Notice += notices.Add;
        Directory.Move(f.FilesRoot + "-away", f.FilesRoot);

        Assert.True(await host.RecheckFilesRootAsync(TestContext.Current.CancellationToken));

        Assert.True(host.Session.FilesRootAvailable);
        Assert.Equal(key, Assert.Single(notices.OfType<MovePendingNotice>()).Error);
    }

    [Fact]
    public async Task A_move_whose_target_drive_is_unplugged_does_not_keep_the_library_closed()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var drive = Path.Combine(f.Tmp.Path, "usb");
        var target = Path.Combine(drive, "lib");
        f.MarkAsMoveTarget(target);
        SetPendingMove(f, target);
        Directory.Move(drive, drive + "-away");

        await using var host = await f.OpenAsync();

        Assert.Equal(MoveFilesRoot.TargetUnreachable, Assert.Single(host.StartupNotices.OfType<MovePendingNotice>()).Error);
        Assert.Equal(target, host.Move.PendingTarget);
    }

    [Fact]
    public async Task A_move_from_a_folder_that_holds_unknown_files_does_not_keep_the_library_closed()
    {
        using var f = new HostFixture();
        var picture = Path.Combine(f.Tmp.Path, "a.png");
        await using (var h = await f.OpenAsync(create: true))
        {
            using (var img = ReviewFixture.Photo(64, 48, 3)) img.WriteToFile(picture);
            await h.Pipeline.ImportAsync(new Core.Import.ImportRequest(picture, "a.png", false), TestContext.Current.CancellationToken);
        }

        // A custom files folder without the library's mark that also holds a stored name the library does not know.
        var root = Path.Combine(f.Tmp.Path, "custom");
        Directory.Move(f.FilesRoot, root);
        File.Delete(Path.Combine(root, ".curio-library"));
        Directory.CreateDirectory(Path.Combine(root, "ab"));
        File.WriteAllText(Path.Combine(root, "ab", "ab" + new string('0', 62) + ".png"), "stranger");
        f.Sql($"INSERT INTO settings(key, value) VALUES ('files_root', '{root}')");
        var target = Path.Combine(f.Tmp.Path, "new-files");
        SetPendingMove(f, target);

        await using var host = await f.OpenAsync();

        Assert.Equal(MoveFilesRoot.FolderNotProven, Assert.Single(host.StartupNotices.OfType<MovePendingNotice>()).Error);
        Assert.Equal(target, host.Move.PendingTarget);
    }

    [Fact]
    public async Task A_move_whose_old_folder_takes_no_mark_does_not_keep_the_library_closed()
    {
        using var f = new HostFixture();
        await f.CreateAndCloseAsync();
        var target = Path.Combine(f.Tmp.Path, "new-files");
        SetPendingMove(f, target);
        var store = new MarkFaultStore(f.FilesRoot);

        await using var host = await f.OpenAsync(files: store);

        Assert.Equal(MoveFilesRoot.OldRootNotWritable, Assert.Single(host.StartupNotices.OfType<MovePendingNotice>()).Error);
        Assert.Equal(target, host.Move.PendingTarget);
    }

    /// <summary>The mark in <paramref name="folder"/> cannot be written (a read-only folder).</summary>
    private sealed class MarkFaultStore(string folder) : Core.Files.IFileStore
    {
        private readonly FileStore _inner = new();

        private void Check(string path)
        {
            if (Path.GetDirectoryName(path) == folder && Path.GetFileName(path).StartsWith(".curio-library", StringComparison.Ordinal))
                throw new UnauthorizedAccessException("read-only");
        }

        public bool Exists(string path) => _inner.Exists(path);
        public Core.Files.FileStat? Stat(string path) => _inner.Stat(path);
        public IEnumerable<Core.Files.FileStat> Enumerate(string directory) => _inner.Enumerate(directory);
        public IEnumerable<string> EnumerateEntries(string directory) => _inner.EnumerateEntries(directory);
        public bool IsReparsePoint(string path) => _inner.IsReparsePoint(path);
        public Stream OpenRead(string path) => _inner.OpenRead(path);
        public Stream CreateNew(string path) { Check(path); return _inner.CreateNew(path); }
        public void MoveAtomic(string from, string to) { Check(to); _inner.MoveAtomic(from, to); }
        public void Delete(string path) => _inner.Delete(path);
        public void Flush(Stream stream) => _inner.Flush(stream);
        public void EnsureDirectory(string directory) => _inner.EnsureDirectory(directory);
    }
}
