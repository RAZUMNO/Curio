using System.Security.Cryptography;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Maintenance;
using Curio.Data.Sql;

namespace Curio.Data.Tests;

public class QuarantineStoreTests
{
    private static Hash256 Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Hash256.FromBytes(SHA256.HashData(s));
    }

    [Fact]
    public async Task A_marker_on_a_stored_file_quarantines_its_row_and_drops_its_decode_hashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 1)) img.WriteToFile(f.Src("a.png"));
        var imported = await f.Import(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL"));
        Assert.NotNull(f.Session.Thumbs.Get(imported.FileId!.Value, ThumbKind.T256));

        var store = new QuarantineStore(f.Session);
        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png")]);
        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png")]);   // a second start-up with the same key

        Assert.Equal(1, f.Count(
            "SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL AND pixel_hash_decoder IS NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));                       // no live twin holds it
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL"));  // no near-match entry
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND status='in_library'")); // the bytes stay known
        Assert.Equal(1, f.Count("SELECT count(*) FROM quarantined"));
        Assert.Null(f.Session.Thumbs.Get(imported.FileId!.Value, ThumbKind.T256));
    }

    [Fact]
    public async Task A_key_whose_name_is_not_lowercase_is_not_a_library_file_and_records_nothing()
    {
        // Library file names are lowercase hex and a lowercase extension (LibraryLayout.TryParseStoreName), so two keys for
        // the same bytes can never differ only in case: the case-sensitive PRIMARY KEY of `quarantined` cannot hold two rows
        // for one file, whatever import_review.staged_name's NOCASE comparison does.
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 1)) img.WriteToFile(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        var store = new QuarantineStore(f.Session);

        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png")[..^3] + "PNG", f.Session.Layout.StoredPath(sha, "png").ToUpperInvariant()]);
        Assert.Equal(0, f.Count("SELECT count(*) FROM quarantined"));

        await store.PersistAsync([f.Session.Layout.StoredPath(sha, "png"), f.Session.Layout.StagedPath(sha, "png")]);
        Assert.Equal(1, f.Count("SELECT count(*) FROM quarantined"));
    }

    [Fact]
    public async Task A_marker_on_a_held_copy_quarantines_its_review_item_and_not_its_match()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        var held = await f.Import(f.Src("small.jpg"));
        Assert.Equal(ImportOutcomeKind.HeldForReview, held.Kind);
        var staged = Assert.Single(f.Staging());

        await new QuarantineStore(f.Session).PersistAsync([staged]);

        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='ok' AND phash IS NOT NULL"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));   // the match keeps its pixel-hash row
    }

    [Fact]
    public async Task A_marker_on_a_staged_copy_makes_an_import_of_those_bytes_skip_decoding()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 2)) img.WriteToFile(f.Src("b.png"));
        var sha = Sha(f.Src("b.png"));
        var store = new QuarantineStore(f.Session);
        await store.PersistAsync([f.Session.Layout.StagedPath(sha, "png"), Path.Combine(f.SrcDir, "notes.txt"), ""]);

        var paths = store.QuarantinedPaths();
        Assert.Equal([f.Session.Layout.StagedPath(sha, "png"), f.Session.Layout.StoredPath(sha, "png")], paths);
        Assert.Equal(1, f.Count("SELECT count(*) FROM quarantined"));   // the other keys name no library file

        foreach (var p in paths) f.Quarantined.Add(p);
        var calls = f.Analyzer.Calls;
        var o = await f.Import(f.Src("b.png"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(calls, f.Analyzer.Calls);   // nothing was decoded
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL"));
    }

    [Fact]
    public async Task A_marker_touches_only_the_named_file_and_a_trashed_file_is_found_by_its_trash_key_too()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 5)) img.WriteToFile(f.Src("one.png"));
        using (var img = PipelineFixture.Photoish(120, 80, 6)) img.WriteToFile(f.Src("two.png"));
        var one = await f.Import(f.Src("one.png"));
        var two = await f.Import(f.Src("two.png"));
        Assert.Equal(ImportOutcomeKind.Imported, two.Kind);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd("UPDATE files SET status='trashed', restore_status='inbox', trashed_at=5 WHERE id=$id", tx).P("$id", one.FileId!.Value);
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);

        var sha = Sha(f.Src("one.png"));
        await new QuarantineStore(f.Session).PersistAsync([f.Session.Layout.TrashPath(sha, "png")]);

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={one.FileId} AND decode_state='quarantined' AND status='trashed' AND pixel_hash IS NULL"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={two.FileId} AND decode_state='ok' AND phash IS NOT NULL AND pixel_hash IS NOT NULL"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));                       // the other file's row stays
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash IS NOT NULL"));
        Assert.NotNull(f.Session.Thumbs.Get(two.FileId!.Value, ThumbKind.T256));
    }
}
