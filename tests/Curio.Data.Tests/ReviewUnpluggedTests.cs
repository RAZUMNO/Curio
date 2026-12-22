using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;

namespace Curio.Data.Tests;

/// <summary>A held copy on a drive that went away is not a held copy that is gone (ts-ahp.13).</summary>
public class ReviewUnpluggedTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Skip_and_discard_refuse_while_the_drive_is_away_though_nothing_noticed_yet(bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "held", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        await f.Import(f.Src("a.txt"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        var review = new ImportReviewActions(f.Session, f.NearMatch);
        var item = f.Count("SELECT id FROM import_review");
        var root = f.Session.Layout.FilesRoot;
        Directory.Move(root, root + "-unplugged");
        Assert.True(f.Session.FilesRootAvailable);

        await Assert.ThrowsAsync<FilesRootUnavailableException>(() => discard ? review.DiscardAsync(item) : review.SkipAsync(item));

        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        Assert.Single(Directory.GetFiles(Path.Combine(root + "-unplugged", ".staging")));
    }

    // A copy that is really gone, in a folder that is the library's, is still cleared.
    [Fact]
    public async Task Skip_of_an_item_whose_copy_is_gone_from_the_librarys_folder_works()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "held", Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);
        await f.Import(f.Src("a.txt"));
        var review = new ImportReviewActions(f.Session, f.NearMatch);
        foreach (var file in f.Staging()) File.Delete(file);

        await review.SkipAsync(f.Count("SELECT id FROM import_review"));

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
    }
}
