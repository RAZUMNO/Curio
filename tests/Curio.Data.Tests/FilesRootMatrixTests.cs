using System.Security.Cryptography;
using System.Text;
using Curio.Data.Library;
using Curio.Data.Maintenance;

namespace Curio.Data.Tests;

/// <summary>
/// Folder state × library state → whether the folder is taken up, and whether deletions are off (ts-ahp.15). The folder is a
/// custom one (not the library's default <c>files</c>), as the recorded folder and as the target of "Locate folder".
/// </summary>
public class FilesRootMatrixTests
{
    public enum Folder { Missing, Empty, Own, OwnAndStrangers, AnotherLibrarys }

    public enum Library { Files, OnlyHeld, OnlyTrashed, Empty }

    public enum Recorded { Degraded, Opens, OpensDeletionsOff }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<PipelineFixture> BuildAsync(Library library)
    {
        var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        if (library == Library.Empty)
        {
            f.ForgetMarker();
            return f;
        }

        var trash = new TrashService(f.Session, f.NearMatch);
        for (var i = 0; i < 3; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{i}.txt"), "mine " + i, Ct);
            var id = (await f.Import(f.Src($"{i}.txt"))).FileId!.Value;
            if (library != Library.Files) await trash.TrashAsync(id);
        }

        if (library == Library.OnlyHeld)
        {
            f.Clock.NowMs += 400L * 24 * 3600 * 1000;
            Assert.Equal(3, await trash.PurgeAsync(Ct));
            for (var i = 0; i < 3; i++) await f.Import(f.Src($"{i}.txt"));
            Assert.Equal(3, f.Count("SELECT count(*) FROM import_review"));
        }

        f.ForgetMarker();   // the unmarked rows; The_folders_own_mark has the marked ones
        return f;
    }

    private static void Strangers(string root)
    {
        foreach (var folder in new[] { "ab", ".trash", ".staging" })
        {
            var content = "someone else's, in " + folder;
            Directory.CreateDirectory(Path.Combine(root, folder));
            File.WriteAllText(Path.Combine(root, folder, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(content))) + ".txt"), content);
        }
    }

    // Turns the library's own folder at `root` into the state.
    private static void Make(Folder state, string root)
    {
        if (state is Folder.Missing or Folder.Empty or Folder.AnotherLibrarys) Directory.Delete(root, recursive: true);
        if (state is Folder.Empty or Folder.AnotherLibrarys)
        {
            Directory.CreateDirectory(Path.Combine(root, ".staging"));
            Directory.CreateDirectory(Path.Combine(root, ".trash"));
        }

        if (state is Folder.OwnAndStrangers or Folder.AnotherLibrarys) Strangers(root);
    }

    [Theory]
    [InlineData(Folder.Missing, Library.Files, Recorded.Degraded)]
    [InlineData(Folder.Missing, Library.OnlyHeld, Recorded.Degraded)]
    [InlineData(Folder.Missing, Library.OnlyTrashed, Recorded.Degraded)]
    [InlineData(Folder.Missing, Library.Empty, Recorded.Degraded)]
    [InlineData(Folder.Empty, Library.Files, Recorded.Degraded)]
    [InlineData(Folder.Empty, Library.OnlyHeld, Recorded.Degraded)]
    [InlineData(Folder.Empty, Library.OnlyTrashed, Recorded.Degraded)]
    [InlineData(Folder.Empty, Library.Empty, Recorded.Opens)]
    [InlineData(Folder.Own, Library.Files, Recorded.Opens)]
    [InlineData(Folder.Own, Library.OnlyHeld, Recorded.Opens)]
    [InlineData(Folder.Own, Library.OnlyTrashed, Recorded.Opens)]
    [InlineData(Folder.Own, Library.Empty, Recorded.Opens)]
    [InlineData(Folder.OwnAndStrangers, Library.Files, Recorded.OpensDeletionsOff)]
    [InlineData(Folder.OwnAndStrangers, Library.OnlyHeld, Recorded.OpensDeletionsOff)]
    [InlineData(Folder.OwnAndStrangers, Library.OnlyTrashed, Recorded.OpensDeletionsOff)]
    [InlineData(Folder.OwnAndStrangers, Library.Empty, Recorded.OpensDeletionsOff)]
    [InlineData(Folder.AnotherLibrarys, Library.Files, Recorded.Degraded)]
    [InlineData(Folder.AnotherLibrarys, Library.OnlyHeld, Recorded.Degraded)]
    [InlineData(Folder.AnotherLibrarys, Library.OnlyTrashed, Recorded.Degraded)]
    [InlineData(Folder.AnotherLibrarys, Library.Empty, Recorded.OpensDeletionsOff)]
    public async Task The_recorded_folder(Folder folder, Library library, Recorded expected)
    {
        await using var f = await BuildAsync(library);
        var root = f.Session.Layout.FilesRoot;
        Make(folder, root);

        await f.PointFilesRootAsync(root);

        var actual = !f.Session.FilesRootAvailable ? Recorded.Degraded
            : f.Session.DeletionsOff() ? Recorded.OpensDeletionsOff
            : Recorded.Opens;
        Assert.Equal(expected, actual);
    }

    public enum Mark { Ours, Foreign }

    private static void Write(PipelineFixture f, Mark mark, string folder)
    {
        using var c = f.Session.Db.OpenReader();
        var id = mark == Mark.Ours ? LibraryMarker.ReadId(c)! : LibraryMarker.NewId();
        Assert.True(LibraryMarker.TryWrite(f.Session.Files, folder, id));
    }

    public static TheoryData<Mark, Folder, Library> Marked()
    {
        var data = new TheoryData<Mark, Folder, Library>();
        foreach (var mark in Enum.GetValues<Mark>())
        {
            foreach (var folder in new[] { Folder.Empty, Folder.Own, Folder.OwnAndStrangers, Folder.AnotherLibrarys })
            {
                foreach (var library in Enum.GetValues<Library>()) data.Add(mark, folder, library);
            }
        }

        return data;
    }

    // Ours: no sample and no strangers keep it from opening; strangers only switch deletions off. Foreign: never.
    [Theory]
    [MemberData(nameof(Marked))]
    public async Task The_recorded_folder_with_a_mark(Mark mark, Folder folder, Library library)
    {
        await using var f = await BuildAsync(library);
        var root = f.Session.Layout.FilesRoot;
        Make(folder, root);
        Write(f, mark, root);

        await f.PointFilesRootAsync(root);

        var actual = !f.Session.FilesRootAvailable ? Recorded.Degraded
            : f.Session.DeletionsOff() ? Recorded.OpensDeletionsOff
            : Recorded.Opens;
        var expected = mark == Mark.Foreign ? Recorded.Degraded
            : folder is Folder.OwnAndStrangers or Folder.AnotherLibrarys ? Recorded.OpensDeletionsOff
            : Recorded.Opens;
        Assert.Equal(expected, actual);
    }

    // A relocation still asks for every file; a marked folder is not asked whose it is.
    [Theory]
    [MemberData(nameof(Marked))]
    public async Task A_relocation_target_with_a_mark(Mark mark, Folder folder, Library library)
    {
        await using var f = await BuildAsync(library);
        var target = f.Src("target");
        Directory.Move(f.Session.Layout.FilesRoot, target);
        Make(folder, target);
        Write(f, mark, target);
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);

        var report = await new RelocateFilesRoot(f.Session).RunAsync(target, false, new Progress<double>(), Ct);

        var expected = mark == Mark.Foreign ? RelocateResult.NotThisLibrary
            : folder is Folder.Empty or Folder.AnotherLibrarys && library != Library.Empty ? RelocateResult.MissingFiles
            : RelocateResult.Switched;
        Assert.Equal(expected, report.Result);
        Assert.Equal(mark == Mark.Foreign, report.OtherLibrary);
    }

    [Theory]
    [InlineData(Folder.Missing, Library.Files, RelocateResult.Unreachable)]
    [InlineData(Folder.Missing, Library.OnlyHeld, RelocateResult.Unreachable)]
    [InlineData(Folder.Missing, Library.OnlyTrashed, RelocateResult.Unreachable)]
    [InlineData(Folder.Missing, Library.Empty, RelocateResult.Unreachable)]
    [InlineData(Folder.Empty, Library.Files, RelocateResult.MissingFiles)]
    [InlineData(Folder.Empty, Library.OnlyHeld, RelocateResult.MissingFiles)]
    [InlineData(Folder.Empty, Library.OnlyTrashed, RelocateResult.MissingFiles)]
    [InlineData(Folder.Empty, Library.Empty, RelocateResult.Switched)]
    [InlineData(Folder.Own, Library.Files, RelocateResult.Switched)]
    [InlineData(Folder.Own, Library.OnlyHeld, RelocateResult.Switched)]
    [InlineData(Folder.Own, Library.OnlyTrashed, RelocateResult.Switched)]
    [InlineData(Folder.Own, Library.Empty, RelocateResult.Switched)]
    [InlineData(Folder.OwnAndStrangers, Library.Files, RelocateResult.NotThisLibrary)]
    [InlineData(Folder.OwnAndStrangers, Library.OnlyHeld, RelocateResult.NotThisLibrary)]
    [InlineData(Folder.OwnAndStrangers, Library.OnlyTrashed, RelocateResult.NotThisLibrary)]
    [InlineData(Folder.OwnAndStrangers, Library.Empty, RelocateResult.NotThisLibrary)]
    [InlineData(Folder.AnotherLibrarys, Library.Files, RelocateResult.MissingFiles)]
    [InlineData(Folder.AnotherLibrarys, Library.OnlyHeld, RelocateResult.MissingFiles)]
    [InlineData(Folder.AnotherLibrarys, Library.OnlyTrashed, RelocateResult.MissingFiles)]
    [InlineData(Folder.AnotherLibrarys, Library.Empty, RelocateResult.NotThisLibrary)]
    public async Task A_relocation_target(Folder folder, Library library, RelocateResult expected)
    {
        await using var f = await BuildAsync(library);
        var target = f.Src("target");
        Directory.Move(f.Session.Layout.FilesRoot, target);
        Make(folder, target);
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);

        var report = await new RelocateFilesRoot(f.Session).RunAsync(target, false, new Progress<double>(), Ct);

        Assert.Equal(expected, report.Result);
    }
}
