using Curio.Core.Import;
using Curio.Data.Import;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using NetVips;

namespace Curio.Data.Tests;

/// <summary>Restore now / Import anyway on a look-alike (same pixels) of a trashed file that has no good file (final review J-I1).</summary>
public class ReviewHollowMatchTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task The_held_copy_is_stored_when_the_trashed_file_is_gone_or_damaged(bool anyway, bool damaged)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(400, 300, 31)) img.WriteToFile(f.Src("c.png"));
        var first = await f.Import(f.Src("c.png"));
        using (var img = Image.NewFromFile(f.Src("c.png"))) img.Pngsave(f.Src("c2.png"), compression: 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(first.FileId!.Value);
        Assert.Equal(ImportReasons.InTrash, (await f.Import(f.Src("c2.png"))).Reason);
        var copy = Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir));
        if (damaged) File.WriteAllText(copy, "damaged");
        else File.Delete(copy);
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        var actions = new ImportReviewActions(f.Session, f.NearMatch);

        var o = anyway ? await actions.ImportAnywayAsync(item.Id) : await actions.RestoreFromTrashAsync(item.Id);

        Assert.Equal((ImportOutcomeKind.Imported, ImportReviewActions.MatchFileMissing), (o.Kind, o.Reason));
        var stored = f.Session.Layout.StoredPath(item.File.Sha256, item.File.Ext);
        Assert.Equal(File.ReadAllBytes(f.Src("c2.png")), File.ReadAllBytes(stored));
        Assert.Equal(1L, f.Count($"SELECT count(*) FROM files WHERE id = {first.FileId} AND status = 'trashed'"));
        Assert.Equal(0L, f.Count("SELECT count(*) FROM import_review"));
    }
}
