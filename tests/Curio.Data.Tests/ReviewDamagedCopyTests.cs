using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;

namespace Curio.Data.Tests;

/// <summary>A held copy is dropped only beside a library copy that verifies (ts-ahp.13).</summary>
public class ReviewDamagedCopyTests
{
    private const string Content = "the bytes of the file";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // A trashed file and the same bytes held in Import review; returns the trashed file's path and the item.
    private static async Task<(string Library, long Item)> HeldTwinAsync(PipelineFixture f)
    {
        await File.WriteAllTextAsync(f.Src("a.txt"), Content, Ct);
        var id = (await f.Import(f.Src("a.txt"))).FileId!.Value;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(id);
        await f.Import(f.Src("a.txt"));
        return (Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir)), f.Count("SELECT id FROM import_review"));
    }

    private static void Damage(string path, string how)
    {
        if (how == "missing") File.Delete(path);
        else File.WriteAllText(path, how == "truncated" ? Content[..5] : "X" + Content[1..]);
    }

    [Theory]
    [InlineData("truncated", false)]
    [InlineData("truncated", true)]
    [InlineData("flipped", false)]
    [InlineData("flipped", true)]
    [InlineData("missing", false)]
    [InlineData("missing", true)]
    public async Task The_held_copy_takes_the_place_of_a_library_copy_that_does_not_verify(string how, bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (library, item) = await HeldTwinAsync(f);
        Damage(library, how);
        var review = new ImportReviewActions(f.Session, f.NearMatch);

        var repaired = discard ? await review.DiscardAsync(item) : await review.SkipAsync(item);

        Assert.True(repaired);
        Assert.Equal(Content, await File.ReadAllTextAsync(library, Ct));
        Assert.Empty(f.Staging());
        Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
    }

    [Fact]
    public async Task A_good_library_copy_lets_the_held_one_go_and_says_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (_, item) = await HeldTwinAsync(f);

        Assert.False(await new ImportReviewActions(f.Session, f.NearMatch).SkipAsync(item));

        Assert.Empty(f.Staging());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task With_both_copies_damaged_nothing_is_deleted(bool discard)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (library, item) = await HeldTwinAsync(f);
        var held = Assert.Single(f.Staging());
        Damage(library, "truncated");
        Damage(held, "flipped");
        var review = new ImportReviewActions(f.Session, f.NearMatch);

        await Assert.ThrowsAsync<HeldCopyKeptException>(() => discard ? review.DiscardAsync(item) : review.SkipAsync(item));

        Assert.True(File.Exists(held));
        Assert.True(File.Exists(library));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
    }

    [Fact]
    public async Task A_replacement_that_fails_keeps_both_copies_and_the_item()
    {
        var fail = false;
        await using var f = await PipelineFixture.CreateAsync(files: new MoveFaultStore((from, _) =>
            fail && from.Contains(".staging", StringComparison.Ordinal) ? new IOException("injected") : null));
        var (library, item) = await HeldTwinAsync(f);
        var held = Assert.Single(f.Staging());
        Damage(library, "truncated");
        fail = true;

        await Assert.ThrowsAsync<HeldCopyKeptException>(() => new ImportReviewActions(f.Session, f.NearMatch).SkipAsync(item));

        Assert.Equal(Content, await File.ReadAllTextAsync(held, Ct));
        Assert.Equal(Content[..5], await File.ReadAllTextAsync(library, Ct));
        Assert.Single(Directory.GetFiles(f.Session.Layout.TrashDir));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
    }

    [Theory]
    [InlineData("truncated")]
    [InlineData("flipped")]
    public async Task Restore_now_puts_the_held_copy_over_a_damaged_trashed_one(string how)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var (library, item) = await HeldTwinAsync(f);
        Damage(library, how);

        var outcome = await new ImportReviewActions(f.Session, f.NearMatch).RestoreFromTrashAsync(item);

        Assert.Equal(ImportReviewActions.LibraryCopyRepaired, outcome.Reason);
        var stored = Assert.Single(Directory.GetFiles(f.Session.Layout.FilesRoot, "*.txt", SearchOption.AllDirectories));
        Assert.Equal(Content, await File.ReadAllTextAsync(stored, Ct));
    }
}
