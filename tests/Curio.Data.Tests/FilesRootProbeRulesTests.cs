using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

/// <summary>Which folders pass for the library's files folder (ts-ahp.15, batch-3 findings T21-1, T21-3, T21-6).</summary>
public class FilesRootProbeRulesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool Usable(PipelineFixture f) => FilesRootProbe.IsUsable(f.Session.Files, f.Session.Db, f.Session.Layout);

    private static bool Relocatable(PipelineFixture f) => FilesRootProbe.IsUsable(f.Session.Files, f.Session.Db, f.Session.Layout, recorded: false);

    // A files folder of the user's own choosing (another drive): the library's default one holds nobody else's files.
    private static async Task<PipelineFixture> ElsewhereAsync()
    {
        var f = await PipelineFixture.CreateAsync();
        var root = f.Src("drive");
        Directory.CreateDirectory(Path.Combine(root, ".staging"));
        Directory.CreateDirectory(Path.Combine(root, ".trash"));
        await f.PointFilesRootAsync(root);
        f.ForgetMarker();   // these are the rules for a folder without a mark
        return f;
    }

    private static async Task ImportAsync(PipelineFixture f, int count, string prefix = "file")
    {
        for (var i = 0; i < count; i++)
        {
            await File.WriteAllTextAsync(f.Src($"{prefix}{i}.txt"), $"{prefix} {i}", Ct);
            await f.Import(f.Src($"{prefix}{i}.txt"));
        }
    }

    private static string[] Stored(PipelineFixture f) =>
        [.. Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories)
            .Where(p => !p.Contains(".staging") && !p.Contains(".trash")).Order(StringComparer.Ordinal)];

    private static string Stranger(string folder, string content = "someone else's")
    {
        Directory.CreateDirectory(folder);
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
        var path = Path.Combine(folder, sha + ".txt");
        File.WriteAllText(path, content);
        return path;
    }

    [Theory]
    [InlineData(".staging")]
    [InlineData(".trash")]
    [InlineData("ab")]
    public async Task A_library_without_files_refuses_a_relocation_to_a_folder_that_holds_stored_names(string folder)
    {
        await using var f = await ElsewhereAsync();
        Assert.True(Relocatable(f));

        var stranger = Stranger(Path.Combine(f.Session.Layout.FilesRoot, folder));

        Assert.False(Relocatable(f));
        Assert.True(Usable(f));   // as the recorded folder it opens, and nothing of the stranger's is deleted
        var check = new LibraryCheck(f.Session, f.Pipeline);
        await check.RepairStagingAsync();
        await check.CheckTrashAsync(Ct);
        Assert.True(File.Exists(stranger));
    }

    [Fact]
    public async Task A_library_with_only_held_items_needs_their_copies_and_nothing_else()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(1);
        f.Clock.NowMs += 400L * 24 * 3600 * 1000;
        Assert.Equal(1, await trash.PurgeAsync(Ct));
        await File.WriteAllTextAsync(f.Src("again.txt"), "file 0", Ct);
        await f.Import(f.Src("again.txt"));
        var held = Assert.Single(Directory.GetFiles(f.Session.Layout.StagingDir));
        Assert.True(Usable(f));

        var away = f.Src("held");
        File.Move(held, away);
        Assert.False(Usable(f));
        File.Move(away, held);

        var stranger = Stranger(f.Session.Layout.TrashDir);
        Assert.False(Relocatable(f));
        Assert.True(Usable(f));
        await new LibraryCheck(f.Session, f.Pipeline).CheckTrashAsync(Ct);
        Assert.True(File.Exists(stranger));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    public async Task One_file_of_several_is_not_proof(int count)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, count);
        f.ForgetMarker();
        var stored = Stored(f);
        foreach (var file in stored[1..]) Directory.Delete(Path.GetDirectoryName(file)!, recursive: true);

        Assert.False(Usable(f));
    }

    [Fact]
    public async Task A_small_library_refuses_a_relocation_to_a_folder_with_unknown_stored_files()
    {
        await using var f = await ElsewhereAsync();
        await ImportAsync(f, 1);
        Assert.True(Relocatable(f));

        var stranger = Stranger(Path.Combine(f.Session.Layout.FilesRoot, "ab"));

        Assert.False(Relocatable(f));
        Assert.True(Usable(f));
        await f.ReopenAndRepairAsync();
        Assert.True(File.Exists(stranger));
    }

    [Fact]
    public async Task A_damaged_database_reads_as_not_available()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await ImportAsync(f, 1);
        f.ForgetMarker();   // a marked folder is not judged by the database
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("DROP TABLE findings", tx);
            return cmd.ExecuteNonQuery();
        }, Ct);

        Assert.False(Usable(f));
    }
}
