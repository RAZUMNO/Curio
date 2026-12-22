using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Curio.Core.Files;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Jobs;
using Curio.Data.Import;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.Media.Video;
using Curio.TestSupport;

namespace Curio.Data.Tests;

public class ImportPipelineTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Hash256 Sha(string path) => Hash256.FromBytes(SHA256.HashData(File.ReadAllBytes(path)));

    private static ulong PHashOf(PipelineFixture f, string table, long? id = null)
    {
        using var c = f.Session.Db.OpenReader();
        var sql = id is null ? $"SELECT phash FROM {table}" : $"SELECT phash FROM {table} WHERE id=$id";
        return unchecked((ulong)(long)c.Cmd(sql).P("$id", id).RunScalar()!);
    }

    /// <summary>An analyzer hook that holds each analysis until <paramref name="parties"/> analyses have finished decoding.</summary>
    private static Func<string, ImageAnalysis, CancellationToken, Task<ImageAnalysis>> Rendezvous(int parties)
    {
        var arrived = 0;
        var all = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return async (_, a, ct) =>
        {
            if (Interlocked.Increment(ref arrived) == parties) all.TrySetResult();
            await all.Task.WaitAsync(ct);
            return a;
        };
    }

    [Fact]
    public async Task Imports_then_recognizes_bytes_and_pixels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 1);
        img.WriteToFile(f.Src("a.png"));
        var first = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, first.Kind);
        Assert.NotNull(first.FileId);
        Assert.True(File.Exists(f.Session.Layout.StoredPath(Sha(f.Src("a.png")), "png")));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='png' AND mime='image/png' AND width=120 AND height=80"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='a.png'"));
        Assert.Equal(3, f.Count("SELECT count(*) FROM known_hashes WHERE status='in_library'"));
        Assert.Empty(f.Staging());

        File.Copy(f.Src("a.png"), f.Src("renamed.png"));
        var again = await f.Import(f.Src("renamed.png"));
        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, again.Kind);
        Assert.Equal(first.FileId, again.FileId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());

        img.Pngsave(f.Src("resaved.png"), compression: 1);   // other compression: other bytes, same pixels
        Assert.NotEqual(Sha(f.Src("a.png")), Sha(f.Src("resaved.png")));
        File.Copy(f.Src("resaved.png"), f.Src("resaved again.png"));
        var same = await f.Import(f.Src("resaved.png"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.SamePixels, OriginalAction.Recycled), (same.Kind, same.Original));   // identical pixels are kept
        Assert.False(File.Exists(f.Src("resaved.png")));
        Assert.Equal(first.FileId, same.FileId);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(3, f.Count("SELECT count(*) FROM file_names"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND algo='sha256'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels' AND algo='md5'"));
        Assert.Empty(f.Staging());

        // "resaved again.png" has the same bytes: its SHA-256 is now known as same_pixels.
        var sameAgain = await f.Import(f.Src("resaved again.png"));
        Assert.Equal((ImportOutcomeKind.SamePixels, first.FileId), (sameAgain.Kind, sameAgain.FileId));
        Assert.Equal(4, f.Count("SELECT count(*) FROM file_names"));
    }

    [Fact]
    public async Task Near_match_is_held_with_its_zone_and_low_detail_is_not()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        var orig = await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        var smallSha = Sha(f.Src("small.jpg"));
        f.Motw.Zone = 3;
        var held = await f.Import(f.Src("small.jpg"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "near_match", orig.FileId), (held.Kind, held.Reason, held.FileId));
        Assert.Equal(OriginalAction.Recycled, held.Original);   // its bytes are staged
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='near_match' AND distance <= 8 AND motw_zone=3 AND decode_state='ok' AND width=200"));
        Assert.Equal(orig.FileId, f.Count("SELECT match_file_id FROM import_review"));
        Assert.Equal([f.Session.Layout.StagedPath(smallSha, "jpg")], f.Staging());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        f.Motw.Zone = null;

        using var flat1 = PipelineFixture.Flat(64, 64, 200);
        using var flat2 = PipelineFixture.Flat(64, 64, 205);
        flat1.WriteToFile(f.Src("f1.png"));
        flat2.WriteToFile(f.Src("f2.png"));
        var f1 = await f.Import(f.Src("f1.png"));
        var f2 = await f.Import(f.Src("f2.png"));
        Assert.Equal((ImportOutcomeKind.Imported, ImportOutcomeKind.Imported), (f1.Kind, f2.Kind));
        // The two flat pHashes are near each other: only the low-detail rule lets the second one through.
        Assert.True(BitOperations.PopCount(PHashOf(f, "files", f1.FileId) ^ PHashOf(f, "files", f2.FileId)) <= 8);
    }

    // Final review D1: multi-page stills (scans that start with the same cover page) have no pixel hash, so the second one
    // is not SamePixels (its pages 2..n would survive only in the Recycle Bin); its first page's pHash holds it for review.
    [Fact]
    public async Task Multi_page_tiffs_sharing_their_first_page_are_both_kept()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var cover = PipelineFixture.Photoish(120, 80, 1);
        void TwoPages(int seed, string name)
        {
            using var page2 = PipelineFixture.Photoish(120, 80, seed);
            using var stacked = NetVips.Image.Arrayjoin([cover, page2], across: 1);
            using var pages = stacked.Mutate(m => m.Set(NetVips.GValue.GIntType, "page-height", 80));
            pages.Tiffsave(f.Src(name));
        }

        TwoPages(2, "a.tif");
        TwoPages(3, "b.tif");
        var bSha = Sha(f.Src("b.tif"));
        var a = await f.Import(f.Src("a.tif"), deleteOriginal: true);
        var b = await f.Import(f.Src("b.tif"), deleteOriginal: true);
        Assert.Equal(ImportOutcomeKind.Imported, a.Kind);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "near_match", a.FileId), (b.Kind, b.Reason, b.FileId));
        Assert.Equal([f.Session.Layout.StagedPath(bSha, "tiff")], f.Staging());   // b's pages are kept in the library
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE pixel_hash IS NULL AND pixel_hash_decoder IS NULL AND phash IS NOT NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels'"));
    }

    // Final review D4 (round 2): libvips decodes only an APNG's default image, so two APNGs with the same first frame and
    // different later frames had the same pixel hash: the second was SamePixels and, with delete-originals, its other
    // frames survived only in the Recycle Bin. An APNG has no pixel hash; its default image's pHash holds it for review.
    [Fact]
    public async Task Apngs_sharing_their_default_image_are_both_kept()
    {
        await using var f = await PipelineFixture.CreateAsync();
        byte[] Png(int seed)
        {
            using var img = PipelineFixture.Photoish(120, 80, seed);
            return img.PngsaveBuffer();
        }

        var first = Png(1);
        await File.WriteAllBytesAsync(f.Src("a.png"), Curio.Media.Tests.PngFiles.Apng(first, Png(2)), Ct);
        await File.WriteAllBytesAsync(f.Src("b.png"), Curio.Media.Tests.PngFiles.Apng(first, Png(3)), Ct);
        var bSha = Sha(f.Src("b.png"));
        var a = await f.Import(f.Src("a.png"), deleteOriginal: true);
        var b = await f.Import(f.Src("b.png"), deleteOriginal: true);
        Assert.Equal(ImportOutcomeKind.Imported, a.Kind);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "near_match", a.FileId), (b.Kind, b.Reason, b.FileId));
        Assert.Equal([f.Session.Layout.StagedPath(bSha, "png")], f.Staging());   // b's frames are kept in the library
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE pixel_hash IS NULL AND pixel_hash_decoder IS NULL AND phash IS NOT NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE status='same_pixels'"));
    }

    // Final review J-M2: the name of a file in .staging is no proof of what is in it.
    [Theory]
    [InlineData("hel")]      // cut short
    [InlineData("hellp")]    // the right size, other bytes
    public async Task A_leftover_in_staging_that_does_not_hold_its_names_bytes_is_replaced(string leftover)
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var sha = Sha(f.Src("a.txt"));
        await File.WriteAllTextAsync(f.Session.Layout.StagedPath(sha, "txt"), leftover, Ct);

        var o = await f.Import(f.Src("a.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.Recycled), (o.Kind, o.Original));
        Assert.Equal("hello", await File.ReadAllTextAsync(f.Session.Layout.StoredPath(sha, "txt"), Ct));
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task An_original_is_kept_when_the_stored_file_has_another_size()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var a = await f.Import(f.Src("a.txt"));
        await File.WriteAllTextAsync(f.Session.Layout.StoredPath(Sha(f.Src("a.txt")), "txt"), "hel", Ct);
        await File.WriteAllTextAsync(f.Src("a copy.txt"), "hello", Ct);

        var again = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, a.FileId, OriginalAction.KeptLibraryCopyMissing), (again.Kind, again.FileId, again.Original));
    }

    [Fact]
    public async Task Parallel_duplicates_resolve_cleanly()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(200, 150, 7);
        img.WriteToFile(f.Src("x.png"));
        var paths = Enumerable.Range(0, 10).Select(i =>
        {
            var p = f.Src($"x{i}.png");
            File.Copy(f.Src("x.png"), p);
            return p;
        }).ToList();
        var outcomes = await Task.WhenAll(paths.Select(p => Task.Run(() => f.Import(p), Ct))).WaitAsync(Timeout, Ct);
        Assert.Equal(1, outcomes.Count(o => o.Kind == ImportOutcomeKind.Imported));
        Assert.Equal(9, outcomes.Count(o => o.Kind == ImportOutcomeKind.AlreadyInLibrary));
        Assert.Single(outcomes.Select(o => o.FileId).Distinct());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(10, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());

        Assert.SkipWhen(Environment.ProcessorCount < 2, "the near-twin race needs two decode slots");
        using var img2 = PipelineFixture.Photoish(200, 150, 8);
        img2.WriteToFile(f.Src("y.png"));
        using (var half2 = img2.Resize(0.5)) half2.Jpegsave(f.Src("ytwin.jpg"), q: 80);
        f.Analyzer.After = Rendezvous(2);   // both finish decoding before either reaches the near-match step
        var pair = await Task.WhenAll(Task.Run(() => f.Import(f.Src("y.png")), Ct), Task.Run(() => f.Import(f.Src("ytwin.jpg")), Ct))
            .WaitAsync(Timeout, Ct);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.Imported);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.HeldForReview);
        Assert.Equal(2, f.Count("SELECT count(*) FROM files"));
        Assert.Single(f.Staging());
    }

    [Fact]
    public async Task Parallel_same_pixels_wait_for_each_other()
    {
        Assert.SkipWhen(Environment.ProcessorCount < 2, "needs two decode slots");
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(160, 120, 9);
        img.WriteToFile(f.Src("p6.png"));
        img.Pngsave(f.Src("p1.png"), compression: 1);
        Assert.NotEqual(Sha(f.Src("p6.png")), Sha(f.Src("p1.png")));
        f.Analyzer.After = Rendezvous(2);   // both have their pixel hash before either looks it up
        var pair = await Task.WhenAll(Task.Run(() => f.Import(f.Src("p6.png")), Ct), Task.Run(() => f.Import(f.Src("p1.png")), Ct))
            .WaitAsync(Timeout, Ct);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.Imported);
        Assert.Single(pair, o => o.Kind == ImportOutcomeKind.SamePixels);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM file_names"));
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task Executables_are_stored_as_bin_with_motw()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("tool.exe"), [0x4D, 0x5A, 0x90, 0, 3, 0, 0, 0], Ct);
        f.Motw.Zone = 3;
        var o = await f.Import(f.Src("tool.exe"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='bin' AND motw_zone=3 AND decode_state='unsupported'"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='tool.exe'"));
        Assert.Single(Directory.GetFiles(f.Session.Layout.FilesRoot, "*.bin", SearchOption.AllDirectories));
    }

    // Spec §7.6 (plan Task 6): an SVG is rendered from memory: pHash and t256, its own size, no pixel hash.
    [Fact]
    public async Task Svg_imports_with_phash_and_t256()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("logo.svg"),
            """<?xml version="1.0"?><svg xmlns="http://www.w3.org/2000/svg" width="20" height="10"><rect width="10" height="10" fill="red"/></svg>""", Ct);
        var o = await f.Import(f.Src("logo.svg"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE mime='image/svg+xml' AND ext='svg' AND decode_state='ok' AND width=20 AND height=10 "
                                + "AND phash IS NOT NULL AND pixel_hash IS NULL AND pixel_hash_decoder IS NULL"));
        Assert.Equal(2, f.Count("SELECT count(*) FROM known_hashes"));   // SHA-256 and MD5, no pixel hash
        var t256 = f.Session.Thumbs.Get(o.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256);
        Assert.NotNull(t256);
        Assert.Equal((256, 128), (t256.Width, t256.Height));
        f.AssertConsistent();
    }

    // Task 6 fix round 1, I2: an SVG that found no free render slot is stored unsupported for now, and the library's
    // reanalysis_due flag asks Task 6b's background pass to analyse it again.
    [Fact]
    public async Task Busy_vector_analysis_is_stored_unsupported_and_sets_reanalysis_due()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("logo.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="10"/>""", Ct);
        f.Analyzer.After = (_, _, _) => Task.FromResult(new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported, Busy: true));

        var o = await f.Import(f.Src("logo.svg"));

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='svg' AND decode_state='unsupported'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM settings WHERE key='{SettingsRepository.ReanalysisDueKey}' AND value='1'"));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Analysis_that_ran_leaves_reanalysis_due_unset()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("logo.svg"), """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="10"/>""", Ct);
        f.Analyzer.After = (_, _, _) => Task.FromResult(new ImageAnalysis(null, null, null, null, null, null, false, DecodeState.Unsupported));

        await f.Import(f.Src("logo.svg"));

        Assert.Equal(0, f.Count($"SELECT count(*) FROM settings WHERE key='{SettingsRepository.ReanalysisDueKey}'"));
    }

    [Fact]
    public async Task An_unknown_type_keeps_its_arrival_extension_and_is_unsupported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("data.Foo"), [0, 1, 2, 3, 4], Ct);
        var o = await f.Import(f.Src("data.Foo"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE ext='foo' AND mime='application/octet-stream' AND decode_state='unsupported'"));
    }

    [Fact]
    public async Task A_quarantined_staged_file_is_stored_without_decoding()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 14)) img.WriteToFile(f.Src("a.png"));
        f.Quarantined.Add(f.Session.Layout.StagedPath(Sha(f.Src("a.png")), "png"));
        var o = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='quarantined' AND phash IS NULL AND pixel_hash IS NULL AND mime='image/png'"));
    }

    // The set names paths under the files root of the open; a relocation or a move changes that root while the library is open.
    [Fact]
    public async Task A_quarantined_name_is_not_decoded_after_the_files_root_changed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 14)) img.WriteToFile(f.Src("a.png"));
        var elsewhere = f.Session.Layout.WithFilesRoot(Path.Combine(f.Session.Layout.LibraryRoot, "old-root"));
        f.Quarantined.Add(elsewhere.StagedPath(Sha(f.Src("a.png")), "png"));
        await f.PointFilesRootAsync(f.Session.Layout.FilesRoot);   // the pipeline reads its set when it is built

        await f.Import(f.Src("a.png"));

        Assert.Equal(0, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE decode_state='quarantined'"));
    }

    [Fact]
    public async Task Originals_are_recycled_only_when_the_library_keeps_their_bytes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var a = await f.Import(f.Src("a.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.Recycled), (a.Kind, a.Original));
        Assert.False(File.Exists(f.Src("a.txt")));

        await File.WriteAllTextAsync(f.Src("a copy.txt"), "hello", Ct);
        var dup = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, OriginalAction.Recycled), (dup.Kind, dup.Original));

        f.Bin.Result = RecycleResult.NoRecycleBin;
        await File.WriteAllTextAsync(f.Src("b.txt"), "world", Ct);
        var b = await f.Import(f.Src("b.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptNoRecycleBin), (b.Kind, b.Original));
        Assert.True(File.Exists(f.Src("b.txt")));

        f.Bin.Result = RecycleResult.Failed;
        await File.WriteAllTextAsync(f.Src("c.txt"), "in use", Ct);
        var c = await f.Import(f.Src("c.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptRecycleFailed), (c.Kind, c.Original));
        Assert.True(File.Exists(f.Src("c.txt")));

        f.Bin.Result = RecycleResult.Recycled;
        await File.WriteAllTextAsync(f.Src("ignored.txt"), "skip me", Ct);
        await File.WriteAllTextAsync(f.Src("replaced.txt"), "old version", Ct);
        await File.WriteAllTextAsync(f.Src("kept.txt"), "not asked", Ct);
        await f.Session.Db.Writer.RunAsync((cn, tx) =>
        {
            KnownHashesRepository.Upsert(cn, tx, new KnownHash(HashAlgo.Sha256, Sha(f.Src("ignored.txt")).ToArray(), KnownHashStatus.Ignored, null, null, null, false), 1);
            KnownHashesRepository.Upsert(cn, tx, new KnownHash(HashAlgo.Sha256, Sha(f.Src("replaced.txt")).ToArray(), KnownHashStatus.Replaced, null, a.FileId, null, false), 1);
            return 0;
        }, Ct);
        var skipped = await f.Import(f.Src("ignored.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Skipped, "ignored", OriginalAction.None), (skipped.Kind, skipped.Reason, skipped.Original));
        var exists = await f.Import(f.Src("replaced.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.OriginalExists, a.FileId, OriginalAction.None), (exists.Kind, exists.FileId, exists.Original));
        var failed = await f.Import(f.Src("missing.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Failed, OriginalAction.None), (failed.Kind, failed.Original));
        var notAsked = await f.Import(f.Src("kept.txt"));
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.None), (notAsked.Kind, notAsked.Original));

        Assert.Equal([f.Src("a.txt"), f.Src("a copy.txt"), f.Src("b.txt"), f.Src("c.txt")], f.Bin.Requests);
        Assert.True(File.Exists(f.Src("ignored.txt")));
        Assert.True(File.Exists(f.Src("replaced.txt")));
        Assert.True(File.Exists(f.Src("kept.txt")));
        Assert.Empty(f.Staging());
    }

    [Theory]
    [InlineData(true)]    // saved with another size, the same last-write time
    [InlineData(false)]   // the same size, a later last-write time
    public async Task An_original_edited_after_it_was_copied_is_kept(bool resized)
    {
        var copier = new HookedCopier(new StagingCopier(new FileStore()));
        await using var f = await PipelineFixture.CreateAsync(copier);
        var path = f.Src("a.txt");
        var copied = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await File.WriteAllTextAsync(path, "hello", Ct);
        File.SetLastWriteTimeUtc(path, copied);
        var sha = Sha(path);
        copier.AfterCopy = async src =>   // the copy is verified; an edit is saved before the original would go
        {
            await File.WriteAllTextAsync(src, resized ? "hello, edited" : "jello", Ct);
            File.SetLastWriteTimeUtc(src, resized ? copied : copied.AddSeconds(1));
        };

        var o = await f.Import(path, deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptSourceChanged), (o.Kind, o.Original));
        Assert.Equal(resized ? "hello, edited" : "jello", await File.ReadAllTextAsync(path, Ct));
        Assert.Empty(f.Bin.Requests);
        Assert.Equal("hello", await File.ReadAllTextAsync(f.Session.Layout.StoredPath(sha, "txt"), Ct));   // the bytes it copied

        copier.AfterCopy = null;   // unchanged since its copy: it goes as usual
        File.Copy(f.Session.Layout.StoredPath(sha, "txt"), f.Src("b.txt"));
        Assert.Equal(OriginalAction.Recycled, (await f.Import(f.Src("b.txt"), deleteOriginal: true)).Original);
    }

    [Fact]
    public async Task A_reimport_puts_its_copy_in_place_of_a_missing_stored_file_before_the_original_goes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var a = await f.Import(f.Src("a.txt"));
        var stored = f.Session.Layout.StoredPath(Sha(f.Src("a.txt")), "txt");
        File.Delete(stored);                                             // the library's only copy is lost
        await File.WriteAllTextAsync(f.Src("a copy.txt"), "hello", Ct);

        var again = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, a.FileId, OriginalAction.Recycled), (again.Kind, again.FileId, again.Original));
        Assert.Equal("hello", await File.ReadAllTextAsync(stored, Ct));   // the staged copy became the row's file, then the original went
        Assert.Empty(f.Staging());

        // Staged under another extension (an unknown type keeps its arrival one): placed under the row's.
        await File.WriteAllBytesAsync(f.Src("x.foo"), [9, 8, 7, 6], Ct);
        var x = await f.Import(f.Src("x.foo"));
        var storedX = f.Session.Layout.StoredPath(Sha(f.Src("x.foo")), "foo");
        File.Delete(storedX);
        File.Copy(f.Src("x.foo"), f.Src("x.bar"));
        var xAgain = await f.Import(f.Src("x.bar"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, x.FileId, OriginalAction.Recycled), (xAgain.Kind, xAgain.FileId, xAgain.Original));
        Assert.True(File.Exists(storedX));
        Assert.Empty(f.Staging());
        f.AssertConsistent();
    }

    [Fact]
    public async Task Same_pixels_as_a_file_whose_copy_is_missing_keeps_the_original()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 23);
        img.WriteToFile(f.Src("p.png"));
        var p = await f.Import(f.Src("p.png"));
        img.Pngsave(f.Src("q.png"), compression: 1);                    // other bytes, same pixels
        File.Copy(f.Src("q.png"), f.Src("q again.png"));
        File.Delete(f.Session.Layout.StoredPath(Sha(f.Src("p.png")), "png"));

        var same = await f.Import(f.Src("q.png"), deleteOriginal: true);              // step 7
        var sameAgain = await f.Import(f.Src("q again.png"), deleteOriginal: true);   // step 5: bytes known as same_pixels

        // Other bytes cannot stand in for the missing file, so the library keeps neither: the originals stay.
        Assert.Equal((ImportOutcomeKind.SamePixels, p.FileId, OriginalAction.KeptLibraryCopyMissing), (same.Kind, same.FileId, same.Original));
        Assert.Equal((ImportOutcomeKind.SamePixels, p.FileId, OriginalAction.KeptLibraryCopyMissing), (sameAgain.Kind, sameAgain.FileId, sameAgain.Original));
        Assert.True(File.Exists(f.Src("q.png")));
        Assert.True(File.Exists(f.Src("q again.png")));
        Assert.Empty(f.Bin.Requests);
    }

    [Fact]
    public async Task A_match_whose_stored_copy_the_library_check_found_damaged_keeps_the_original()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var a = await f.Import(f.Src("a.txt"));
        var stored = f.Session.Layout.StoredPath(Sha(f.Src("a.txt")), "txt");
        await File.WriteAllTextAsync(stored, "hellp", Ct);               // bit rot
        await new LibraryCheck(f.Session, f.Pipeline).VerifyAllAsync(new Progress<double>(), Ct);
        Finding finding;
        using (var c = f.Session.Db.OpenReader()) finding = Assert.Single(FindingsRepository.List(c));
        Assert.Equal(("hash_mismatch", a.FileId), (finding.Kind, finding.FileId));
        await File.WriteAllTextAsync(f.Src("a copy.txt"), "hello", Ct);

        var again = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, a.FileId, OriginalAction.KeptLibraryCopyMissing), (again.Kind, again.FileId, again.Original));
        Assert.True(File.Exists(f.Src("a copy.txt")));
        Assert.Empty(f.Bin.Requests);
    }

    [Fact]
    public async Task A_permanent_delete_by_the_recycle_bin_is_reported_and_never_called_kept()
    {
        using var listener = new CapturingTraceListener();
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            await using var f = await PipelineFixture.CreateAsync();
            f.Bin.Result = RecycleResult.DeletedPermanently;   // it should never happen (ST-M1-3), but the report must not hide it
            var path = f.Src("gone.txt");
            await File.WriteAllTextAsync(path, "deleted for good", Ct);

            var o = await f.Import(path, deleteOriginal: true);

            Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.DeletedPermanently), (o.Kind, o.Original));
            Assert.False(File.Exists(path));
            var lines = listener.Lines.ToArray();   // a trace event is a header ("<source> Error: 0 : ") and then its message
            Assert.Contains(Enumerable.Range(1, Math.Max(0, lines.Length - 1)),
                i => lines[i].Contains(path, StringComparison.Ordinal) && lines[i - 1].Contains(" Error: ", StringComparison.Ordinal));
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task Importing_a_held_file_again_keeps_one_review_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 5);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Jpegsave(f.Src("small.jpg"), q: 75);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Import(f.Src("small.jpg"))).Kind);
        Assert.Equal(2, (await f.NearMatch.GetAsync()).Count);

        File.Copy(f.Src("small.jpg"), f.Src("small again.jpg"));
        var again = await f.Import(f.Src("small again.jpg"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held"), (again.Kind, again.Reason));
        Assert.Equal(OriginalAction.Recycled, again.Original);   // its bytes are staged
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Single(f.Staging());
        var index = await f.NearMatch.GetAsync();
        Assert.Equal(2, index.Count);                            // the held item's entry was not removed...
        Assert.True(index.Remove(Sha(f.Src("small.jpg"))));     // ...and is its own hash-only entry (nothing below reads the index)

        await File.WriteAllTextAsync(f.Src("old.txt"), "deleted before", Ct);
        var sha = Sha(f.Src("old.txt"));
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        }, Ct);
        f.Motw.Zone = 2;
        var deleted = await f.Import(f.Src("old.txt"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (deleted.Kind, deleted.Reason));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted' AND motw_zone=2 AND decode_state='unsupported' AND ext='txt'"));
        Assert.Equal("already_held", (await f.Import(f.Src("old.txt"))).Reason);

        File.Copy(f.Src("old.txt"), f.Src("old copy.md"));      // same bytes, staged under another extension
        Assert.Equal("already_held", (await f.Import(f.Src("old copy.md"))).Reason);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE kind='previously_deleted'"));
        Assert.Equal(2, f.Staging().Length);
        Assert.True(File.Exists(f.Session.Layout.StagedPath(sha, "txt")));
        Assert.False(File.Exists(f.Session.Layout.StagedPath(sha, "md")));
    }

    [Fact]
    public async Task A_forgotten_deleted_file_is_imported_again_not_held_as_its_own_near_match()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(400, 300, 15)) img.WriteToFile(f.Src("a.png"));
        var first = await f.Import(f.Src("a.png"));
        var phash = PHashOf(f, "files", first.FileId);
        var sha = Sha(f.Src("a.png"));
        // Purged with "Remember deleted files" off: the row is gone and its hashes are deleted without do_not_reimport.
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", first.FileId).RunNonQuery();
            return c.Cmd("UPDATE known_hashes SET status='deleted', file_id=NULL", tx).RunNonQuery();
        }, Ct);
        File.Delete(f.Session.Layout.StoredPath(sha, "png"));
        f.Clock.NowMs += 300_000;
        Assert.True(f.NearMatch.DropIfIdle());
        Assert.Equal(new PHashRef(null, sha), (await f.NearMatch.GetAsync()).FindNearest(phash, 0)!.Value.Ref);

        // A failed attempt leaves the remembered hash in the index (the DB still has it).
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).RunNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Failed, (await f.Import(f.Src("a.png"))).Kind);
        Assert.Equal(new PHashRef(null, sha), (await f.NearMatch.GetAsync()).FindNearest(phash, 0)!.Value.Ref);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom", tx).RunNonQuery(), Ct);

        var again = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Imported, again.Kind);
        var index = await f.NearMatch.GetAsync();
        Assert.Equal(1, index.Count);
        Assert.Equal(new PHashRef(again.FileId, null), index.FindNearest(phash, 0)!.Value.Ref);
    }

    [Fact]
    public async Task A_failed_import_leaves_nothing_staged_and_frees_its_hashes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(160, 120, 12)) img.WriteToFile(f.Src("a.png"));
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).RunNonQuery(), Ct);
        var failed = await f.Import(f.Src("a.png"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Failed, OriginalAction.None), (failed.Kind, failed.Original));
        Assert.Contains("no_such_table", failed.Reason);
        Assert.True(File.Exists(f.Src("a.png")));
        Assert.Empty(f.Staging());
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);   // its hash-only near-match entry was removed again

        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom", tx).RunNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);   // SHA-256 and pixel claims were released
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);
    }

    [Fact]
    public async Task A_duplicate_found_at_commit_is_resolved_and_drops_its_index_entry()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(160, 120, 13)) img.WriteToFile(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        long otherId = 0;
        // While this import analyses, another writer stores the same bytes: its commit then hits the unique index.
        f.Analyzer.After = async (_, a, ct) =>
        {
            otherId = await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                var file = new NewFile(sha, new Md5Hash(1, 2), "png", new FileInfo(f.Src("a.png")).Length, "image/png", null, null, null, null, null, null, null, null, DecodeState.Ok, 0, null);
                var id = FilesRepository.Insert(c, tx, file, 1);
                KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(), KnownHashStatus.InLibrary, id, null, null, false), 1);
                return id;
            }, ct);
            return a;
        };
        var o = await f.Import(f.Src("a.png"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, otherId, OriginalAction.Recycled), (o.Kind, o.FileId, o.Original));
        Assert.Equal(1, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(1, f.Count("SELECT count(*) FROM file_names WHERE name='a.png'"));
        // The other row has no file yet (its writer never stored one): the staged copy becomes it, never dropped.
        Assert.Equal(sha, Sha(f.Session.Layout.StoredPath(sha, "png")));
        Assert.Empty(f.Staging());
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);   // the hash-only entry from the near-match step is gone
    }

    [Fact]
    public async Task Cancellation_propagates_and_leaves_nothing_behind()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 2)) img.WriteToFile(f.Src("a.png"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Analyzer.After = async (_, a, ct) =>
        {
            await cts.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return a;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.ImportWith(f.Src("a.png"), cts.Token));
        Assert.Empty(f.Staging());
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));

        f.Analyzer.After = null;
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);   // the claims were released
    }

    [Fact]
    public async Task A_duplicate_waiting_for_the_first_import_can_be_cancelled()
    {
        var copier = new HookedCopier(new StagingCopier(new FileStore()));
        await using var f = await PipelineFixture.CreateAsync(copier);
        using (var img = PipelineFixture.Photoish(120, 80, 3)) img.WriteToFile(f.Src("a.png"));
        File.Copy(f.Src("a.png"), f.Src("b.png"));
        var firstInAnalysis = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondCopied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Analyzer.After = async (_, a, ct) =>
        {
            firstInAnalysis.TrySetResult();
            await releaseFirst.Task.WaitAsync(ct);
            return a;
        };
        copier.AfterCopy = src =>
        {
            if (src == f.Src("b.png")) secondCopied.TrySetResult();
            return Task.CompletedTask;
        };

        var first = Task.Run(() => f.Import(f.Src("a.png")), Ct);
        await firstInAnalysis.Task.WaitAsync(Timeout, Ct);           // the first import holds the SHA-256 claim
        using var cts = new CancellationTokenSource();
        var second = Task.Run(() => f.ImportWith(f.Src("b.png"), cts.Token), Ct);
        await secondCopied.Task.WaitAsync(Timeout, Ct);              // the second can only wait for that claim now
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second.WaitAsync(Timeout, Ct));

        releaseFirst.TrySetResult();
        Assert.Equal(ImportOutcomeKind.Imported, (await first.WaitAsync(Timeout, Ct)).Kind);
        Assert.Empty(f.Staging());                                    // the cancelled copy's temp file is gone
    }

    [Fact]
    public async Task Resumed_job_without_original_is_skipped_original_removed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        var payload = JsonSerializer.Serialize(new ImportJobPayload(f.Src("gone.txt"), "gone.txt", true), JobJson.Default.ImportJobPayload);
        var interrupted = await store.AddAsync("import", payload, 0, null);
        await store.SetStateAsync(interrupted, JobState.Running);        // the app stopped while this job ran

        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        await jobs.ResumeAsync();
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);
        var fresh = await jobs.EnqueueAsync("import", payload);          // never started: a missing source is a failure
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);

        Assert.Equal(new ImportJobResult("Skipped", "original_removed", null, "None"), ImportJobResult.Parse(JobOutcome(f, interrupted)));
        Assert.Equal(new ImportJobResult("Failed", "source_missing", null, "None"), ImportJobResult.Parse(JobOutcome(f, fresh)));
    }

    private static string? JobOutcome(PipelineFixture f, long jobId)
    {
        using var c = f.Session.Db.OpenReader();
        return (string?)c.Cmd("SELECT outcome FROM jobs WHERE id=$id").P("$id", jobId).RunScalar();
    }

    private static string Payload(string path, bool deleteOriginal) =>
        JsonSerializer.Serialize(new ImportJobPayload(path, Path.GetFileName(path), deleteOriginal), JobJson.Default.ImportJobPayload);

    [Fact]
    public async Task Job_outcome_is_import_job_result_json()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "job result", Ct);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        var reported = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        jobs.StateChanged += (_, state, detail) => { if (state == JobState.Done) reported.TrySetResult(detail); };

        var id = await jobs.EnqueueAsync("import", Payload(f.Src("a.txt"), deleteOriginal: true));
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);

        var fileId = f.Count("SELECT id FROM files");
        var expected = $$"""{"Kind":"Imported","Reason":null,"FileId":{{fileId}},"Original":"Recycled"}""";
        Assert.Equal(expected, JobOutcome(f, id));
        Assert.Equal(expected, await reported.Task.WaitAsync(Timeout, Ct));
    }

    [Fact]
    public async Task In_trash_hold_result_has_trashed_file_id()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "trashed later", Ct);
        var a = await f.Import(f.Src("a.txt"));
        await new TrashService(f.Session, f.NearMatch).TrashAsync(a.FileId!.Value);
        await File.WriteAllTextAsync(f.Src("a copy.txt"), "trashed later", Ct);
        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());

        var id = await jobs.EnqueueAsync("import", Payload(f.Src("a copy.txt"), deleteOriginal: true));
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);

        Assert.Equal(new ImportJobResult("HeldForReview", "in_trash", a.FileId, "KeptLibraryCopyInTrash"), ImportJobResult.Parse(JobOutcome(f, id)));
        Assert.True(File.Exists(f.Src("a copy.txt")));
    }

    [Fact]
    public async Task Failure_reason_codes()
    {
        await using (var f = await PipelineFixture.CreateAsync())
        {
            Assert.Equal((ImportOutcomeKind.Failed, "source_missing"), Of(await f.Import(f.Src("nowhere.txt"))));
        }

        var changed = new FailingCopier(src => new SourceChangedException(src));
        await using (var f = await PipelineFixture.CreateAsync(changed))
        {
            await File.WriteAllTextAsync(f.Src("a.txt"), "edited meanwhile", Ct);
            Assert.Equal((ImportOutcomeKind.Failed, "source_changed"), Of(await f.Import(f.Src("a.txt"))));
        }

        var denied = new FailingCopier(_ => new UnauthorizedAccessException("no entry"));
        await using (var f = await PipelineFixture.CreateAsync(denied))
        {
            await File.WriteAllTextAsync(f.Src("a.txt"), "locked away", Ct);
            Assert.Equal((ImportOutcomeKind.Failed, "access_denied: no entry"), Of(await f.Import(f.Src("a.txt"))));
        }

        var faulty = new MoveFaultStore((_, to) => Path.GetFileName(Path.GetDirectoryName(to)) == ".staging" ? new IOException("sharing violation") : null);
        await using (var f = await PipelineFixture.CreateAsync(files: faulty))
        {
            await File.WriteAllTextAsync(f.Src("a.txt"), "cannot stage", Ct);
            Assert.Equal((ImportOutcomeKind.Failed, "io_error: sharing violation"), Of(await f.Import(f.Src("a.txt"))));
        }

        await using (var f = await PipelineFixture.CreateAsync())
        {
            await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).RunNonQuery(), Ct);
            await File.WriteAllTextAsync(f.Src("a.txt"), "no table", Ct);
            var o = await f.Import(f.Src("a.txt"));
            Assert.Equal((ImportOutcomeKind.Failed, "error"), (o.Kind, ImportReasons.Code(o.Reason)));
            Assert.Contains("no_such_table", ImportReasons.Detail(o.Reason));
        }

        static (ImportOutcomeKind, string?) Of(ImportOutcome o) => (o.Kind, o.Reason);
    }

    [Fact]
    public async Task A_missing_folder_is_source_missing_only_when_the_source_is_gone()
    {
        // The source's folder vanishes while it is copied: the source really is missing.
        var vanishing = new FailingCopier(src =>
        {
            Directory.Delete(Path.GetDirectoryName(src)!, recursive: true);
            return new DirectoryNotFoundException("Could not find a part of the path.");
        });
        await using (var f = await PipelineFixture.CreateAsync(vanishing))
        {
            var src = f.Src(Path.Combine("vanishing-7a", "a.txt"));
            Directory.CreateDirectory(Path.GetDirectoryName(src)!);
            await File.WriteAllTextAsync(src, "folder goes", Ct);
            var o = await f.Import(src);
            Assert.Equal((ImportOutcomeKind.Failed, "source_missing"), (o.Kind, o.Reason));
        }

        // A library-side folder is missing (.staging removed) while the source is still there.
        var noStaging = new MoveFaultStore((_, to) => Path.GetFileName(Path.GetDirectoryName(to)) == ".staging" ? new DirectoryNotFoundException("staging gone") : null);
        await using (var f = await PipelineFixture.CreateAsync(files: noStaging))
        {
            await File.WriteAllTextAsync(f.Src("a.txt"), "staging gone", Ct);
            var o = await f.Import(f.Src("a.txt"));
            Assert.Equal((ImportOutcomeKind.Failed, "io_error: staging gone"), (o.Kind, o.Reason));
            Assert.True(File.Exists(f.Src("a.txt")));
        }
    }

    [Fact]
    public async Task A_failure_is_traced_with_its_source_path_and_reason()
    {
        using var trace = CapturingTraceListener.Attach();
        await using var f = await PipelineFixture.CreateAsync();
        var missing = f.Src("traced-missing-7a.txt");

        await f.Import(missing);

        Assert.Contains(trace.Lines, l => l.Contains($"'{missing}'", StringComparison.Ordinal) && l.Contains("(source_missing)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Commit_conflict_without_row_is_traced()
    {
        using var trace = CapturingTraceListener.Attach();
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("vetoed-7a.txt"), "vetoed", Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER veto BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'vetoed by test'); END;", tx).RunNonQuery(), Ct);

        var o = await f.Import(f.Src("vetoed-7a.txt"));

        Assert.Equal((ImportOutcomeKind.Failed, "commit_conflict"), (o.Kind, ImportReasons.Code(o.Reason)));
        Assert.Contains("vetoed by test", ImportReasons.Detail(o.Reason));
        Assert.Contains(trace.Lines, l => l.Contains($"'{f.Src("vetoed-7a.txt")}'", StringComparison.Ordinal) && l.Contains("commit_conflict", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(RecycleResult.Recycled, OriginalAction.Recycled)]
    [InlineData(RecycleResult.NoRecycleBin, OriginalAction.KeptNoRecycleBin)]
    [InlineData(RecycleResult.RecycleBinOff, OriginalAction.KeptRecycleBinOff)]
    [InlineData(RecycleResult.TooBigForRecycleBin, OriginalAction.KeptTooBigForRecycleBin)]
    [InlineData(RecycleResult.SizeUnknown, OriginalAction.KeptRecycleSizeUnknown)]
    [InlineData(RecycleResult.Failed, OriginalAction.KeptRecycleFailed)]
    [InlineData(RecycleResult.DeletedPermanently, OriginalAction.DeletedPermanently)]
    public async Task Each_recycle_result_maps_to_its_original_action(RecycleResult result, OriginalAction expected)
    {
        await using var f = await PipelineFixture.CreateAsync();
        f.Bin.Result = result;
        await File.WriteAllTextAsync(f.Src("a.txt"), "recycle me", Ct);

        var o = await f.Import(f.Src("a.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.Imported, expected), (o.Kind, o.Original));
        Assert.Equal(expected, ImportPipeline.OriginalFor(result));
    }

    [Fact]
    public void Every_recycle_result_has_its_own_original_action()
    {
        var actions = Enum.GetValues<RecycleResult>().Select(ImportPipeline.OriginalFor).ToList();

        Assert.Equal(actions.Count, actions.Distinct().Count());
        Assert.DoesNotContain(OriginalAction.None, actions);
    }

    [Fact]
    public async Task Throwing_bin_keeps_original_as_recycle_failed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        f.Bin.Throws = new InvalidOperationException("shell exploded");
        await File.WriteAllTextAsync(f.Src("a.txt"), "keep me", Ct);

        var o = await f.Import(f.Src("a.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptRecycleFailed), (o.Kind, o.Original));
        Assert.True(File.Exists(f.Src("a.txt")));
    }

    /// <summary>Fails every copy with the exception <paramref name="fault"/> makes for the source path.</summary>
    private sealed class FailingCopier(Func<string, Exception> fault) : IStagingCopier
    {
        public Task<StagedCopy> CopyAndHashAsync(string sourcePath, string tempPath, CancellationToken ct) => Task.FromException<StagedCopy>(fault(sourcePath));
    }

    [Fact]
    public async Task Low_free_space_pauses_before_copying()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);   // 5 bytes
        var layout = f.Session.Layout;
        f.Space.ByDirectory[layout.FilesRoot] = DiskFull.ReserveBytes + 4;   // one byte short of size + reserve
        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(f.Staging());

        f.Space.ByDirectory[layout.FilesRoot] = long.MaxValue;
        f.Space.ByDirectory[layout.LibraryRoot] = DiskFull.ReserveBytes - 1;  // too little beside library.db
        e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Empty(f.Staging());

        f.Space.ByDirectory[layout.FilesRoot] = DiskFull.ReserveBytes + 5;   // exactly enough on both volumes
        f.Space.ByDirectory[layout.LibraryRoot] = DiskFull.ReserveBytes;
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.txt"))).Kind);
    }

    [Fact]
    public async Task Disk_full_while_copying_pauses_the_import_queue()
    {
        await using var f = await PipelineFixture.CreateAsync(new FullDiskCopier());
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Equal(unchecked((int)0x80070070), Assert.IsType<IOException>(e.InnerException).HResult);   // the cause is kept
        Assert.Empty(f.Staging());                                   // the partial .part is gone

        var store = new JobStore(f.Session.Db, f.Session.Clock);
        await using var jobs = new JobScheduler(store, 1);
        jobs.Register("import", f.Pipeline.AsJobHandler());
        var payload = JsonSerializer.Serialize(new ImportJobPayload(f.Src("a.txt"), "a.txt", false), JobJson.Default.ImportJobPayload);
        var id = await jobs.EnqueueAsync("import", payload);
        await jobs.WhenIdleAsync().WaitAsync(Timeout, Ct);
        Assert.True(jobs.IsPaused("import"));
        Assert.Equal(JobState.Queued, (await store.LoadUnfinishedAsync()).Single(j => j.Id == id).State);
    }

    [Fact]
    public async Task Disk_full_at_commit_keeps_the_staged_file_for_the_resumed_job()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var sha = Sha(f.Src("a.txt"));
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("""
            CREATE TABLE filler(b BLOB);
            CREATE TRIGGER fill BEFORE INSERT ON files BEGIN INSERT INTO filler VALUES(zeroblob(100000)); END;
            """, tx).RunNonQuery(), Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) =>   // the database may not grow: the trigger's blob needs new pages
            c.Cmd($"PRAGMA max_page_count = {(long)c.Cmd("PRAGMA page_count", tx).RunScalar()!}", tx).RunScalar(), Ct);

        var e = await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("a.txt")));
        Assert.Equal("disk_full", e.Reason);
        Assert.Equal([f.Session.Layout.StagedPath(sha, "txt")], f.Staging());   // kept for the resumed job, no .part
        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));

        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("PRAGMA max_page_count = 1073741823", tx).RunScalar();
            return c.Cmd("DROP TRIGGER fill", tx).RunNonQuery();
        }, Ct);
        var resumed = await f.Import(f.Src("a.txt"));
        Assert.Equal(ImportOutcomeKind.Imported, resumed.Kind);
        Assert.Empty(f.Staging());
        Assert.True(File.Exists(f.Session.Layout.StoredPath(sha, "txt")));
    }

    /// <summary>Marks these bytes as deleted with "do not re-import", as a purge with "Remember deleted files" on does.</summary>
    private static Task RememberDeletedAsync(PipelineFixture f, string path, ulong? phash = null) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(path).ToArray(), KnownHashStatus.Deleted, null, null, phash, true), 1);
            return 0;
        }, Ct);

    [Fact]
    public async Task Files_inside_the_library_are_never_recycled()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var layout = f.Session.Layout;
        await File.WriteAllTextAsync(f.Src("a.txt"), "stored bytes", Ct);
        var stored = await f.Import(f.Src("a.txt"));
        var storedPath = layout.StoredPath(Sha(f.Src("a.txt")), "txt");

        var fromStore = await f.Import(storedPath, deleteOriginal: true);   // the library's only copy
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, stored.FileId, OriginalAction.KeptInsideLibrary), (fromStore.Kind, fromStore.FileId, fromStore.Original));
        Assert.True(File.Exists(storedPath));

        await File.WriteAllTextAsync(f.Src("old.txt"), "deleted before", Ct);
        await RememberDeletedAsync(f, f.Src("old.txt"));
        Assert.Equal("previously_deleted", (await f.Import(f.Src("old.txt"))).Reason);
        var heldPath = layout.StagedPath(Sha(f.Src("old.txt")), "txt");
        var fromStaging = await f.Import(heldPath, deleteOriginal: true);   // the held item's bytes
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held", OriginalAction.KeptInsideLibrary), (fromStaging.Kind, fromStaging.Reason, fromStaging.Original));
        Assert.True(File.Exists(heldPath));

        var inTrash = Path.Combine(layout.TrashDir, "loose.txt");
        await File.WriteAllTextAsync(inTrash, "in the trash folder", Ct);
        var fromTrash = await f.Import(inTrash, deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.KeptInsideLibrary), (fromTrash.Kind, fromTrash.Original));
        Assert.True(File.Exists(inTrash));

        var besideDb = Path.Combine(layout.LibraryRoot, "notes.txt");
        await File.WriteAllTextAsync(besideDb, "beside library.db", Ct);
        Assert.Equal(OriginalAction.KeptInsideLibrary, (await f.Import(besideDb, deleteOriginal: true)).Original);
        Assert.True(File.Exists(besideDb));

        Assert.Empty(f.Bin.Requests);
    }

    [Fact]
    public async Task Folders_that_only_share_a_name_prefix_with_the_library_are_outside_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var parent = Path.GetDirectoryName(f.Session.Layout.LibraryRoot)!;
        var filesRoot = Path.Combine(parent, "store");                  // a files root outside the library folder
        Directory.CreateDirectory(Path.Combine(filesRoot, ".staging"));   // as a move leaves it
        await f.PointFilesRootAsync(filesRoot);

        var besideLibrary = Path.Combine(parent, "lib2", "a.txt");      // "lib2" starts with "lib"
        var besideFiles = Path.Combine(parent, "store2", "b.txt");      // "store2" starts with "store"
        var inFilesRoot = Path.Combine(filesRoot, "c.txt");
        foreach (var p in new[] { besideLibrary, besideFiles, inFilesRoot })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            await File.WriteAllTextAsync(p, p, Ct);
        }

        Assert.Equal(OriginalAction.Recycled, (await f.Import(besideLibrary, deleteOriginal: true)).Original);
        Assert.Equal(OriginalAction.Recycled, (await f.Import(besideFiles, deleteOriginal: true)).Original);
        Assert.Equal(OriginalAction.KeptInsideLibrary, (await f.Import(inFilesRoot, deleteOriginal: true)).Original);
        Assert.Equal([besideLibrary, besideFiles], f.Bin.Requests);
        Assert.True(File.Exists(inFilesRoot));
    }

    [Fact]
    public async Task A_copy_of_a_trashed_file_is_held_in_trash_and_its_original_is_kept()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("a.txt"), "trashed later", Ct);
        var a = await f.Import(f.Src("a.txt"));
        await new TrashService(f.Session, f.NearMatch).TrashAsync(a.FileId!.Value);
        var sha = Sha(f.Src("a.txt"));
        File.Copy(f.Src("a.txt"), f.Src("a copy.txt"));
        f.Motw.Zone = 3;

        var held = await f.Import(f.Src("a copy.txt"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.HeldForReview, a.FileId, "in_trash", OriginalAction.KeptLibraryCopyInTrash),
            (held.Kind, held.FileId, held.Reason, held.Original));
        Assert.True(File.Exists(f.Src("a copy.txt")));
        Assert.Equal(0, f.Count("SELECT count(*) FROM file_names WHERE name='a copy.txt'"));   // no name until the user decides
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        Assert.Equal(("in_trash", a.FileId, "a copy.txt", 3, DecodeState.Unsupported, "txt"),
            (item.Kind, item.MatchFileId, item.ArrivalName, item.File.MotwZone, item.File.DecodeState, item.File.Ext));
        Assert.Null(item.MatchHash);
        Assert.Equal([f.Session.Layout.StagedPath(sha, "txt")], f.Staging());
        Assert.Equal(1, f.Count("SELECT count(*) FROM files WHERE status='trashed'"));

        File.Copy(f.Src("a.txt"), f.Src("a copy 2.txt"));   // the same bytes again: one hold, and this original is kept too
        var again = await f.Import(f.Src("a copy 2.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held", OriginalAction.KeptLibraryCopyInTrash), (again.Kind, again.Reason, again.Original));
        Assert.True(File.Exists(f.Src("a copy 2.txt")));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
        Assert.Single(f.Staging());

        var trashCopy = f.Session.Layout.TrashPath(sha, "txt");   // the library's own trashed copy: inside the library wins
        var fromTrash = await f.Import(trashCopy, deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, OriginalAction.KeptInsideLibrary), (fromTrash.Kind, fromTrash.Original));
        Assert.True(File.Exists(trashCopy));
        Assert.Empty(f.Bin.Requests);
    }

    [Fact]
    public async Task A_trashed_match_purged_during_the_analysis_leaves_the_hold_a_purge_leaves()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 20)) img.WriteToFile(f.Src("p.png"));
        var p = await f.Import(f.Src("p.png"));
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(p.FileId!.Value);
        File.Copy(f.Src("p.png"), f.Src("copy.png"));
        f.Clock.NowMs += 31L * 24 * 3600 * 1000;
        f.Analyzer.After = async (_, a, ct) =>   // the trashed row has been read; the hold is not committed yet
        {
            Assert.Equal(1, await trash.PurgeAsync(ct));
            return a;
        };

        var held = await f.Import(f.Src("copy.png"));

        Assert.Equal((ImportOutcomeKind.HeldForReview, (long?)null, "in_trash"), (held.Kind, held.FileId, held.Reason));
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        Assert.Equal(("in_trash", (long?)null), (item.Kind, item.MatchFileId));
        Assert.Equal(Sha(f.Src("p.png")).ToArray(), item.MatchHash);
        f.AssertConsistent();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_trashed_match_restored_during_the_analysis_resolves_the_import_against_it(bool pixels)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 22);
        img.WriteToFile(f.Src("p.png"));
        var p = await f.Import(f.Src("p.png"));
        img.Pngsave(f.Src("q.png"), compression: 1);   // other bytes, same pixels: its SHA-256 becomes same_pixels of p
        Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(p.FileId!.Value);
        // p's bytes (step 5, in_library) or q's (step 5, same_pixels of p): either way the trashed row is read before the analysis.
        File.Copy(f.Src(pixels ? "q.png" : "p.png"), f.Src("again.png"));
        var sha = Sha(f.Src("again.png"));
        f.Analyzer.After = async (_, a, _) =>   // the trashed row has been read; the hold is not committed yet
        {
            await trash.RestoreAsync(p.FileId!.Value);
            return a;
        };

        var o = await f.Import(f.Src("again.png"), deleteOriginal: true);

        // Resolved as step 5 resolves a live match: the name is added, nothing is held, and the original goes as usual.
        Assert.Equal((pixels ? ImportOutcomeKind.SamePixels : ImportOutcomeKind.AlreadyInLibrary, p.FileId, (string?)null, OriginalAction.Recycled),
            (o.Kind, o.FileId, o.Reason, o.Original));
        Assert.False(File.Exists(f.Src("again.png")));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={p.FileId} AND name='again.png'"));
        Assert.Equal(pixels ? 1 : 0, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND hash=x'{Convert.ToHexString(sha.ToArray())}' AND status='same_pixels' AND file_id={p.FileId}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        Assert.Empty(f.Staging());
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);   // p's entry only: this import's hash-only entry went with it
        f.AssertConsistent();
    }

    [Theory]
    [InlineData("bytes")]    // step 5: a copy of the file's bytes
    [InlineData("known")]    // step 5: bytes known as same_pixels of the file
    [InlineData("pixels")]   // step 7: other bytes with its pixels
    public async Task A_match_trashed_before_its_commit_holds_the_newcomer_in_trash_and_keeps_the_original(string match)
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 24);
        img.WriteToFile(f.Src("p.png"));
        var p = await f.Import(f.Src("p.png"));
        img.Pngsave(f.Src("q.png"), compression: 1);   // other bytes, same pixels
        if (match == "known") Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
        File.Copy(f.Src(match == "bytes" ? "p.png" : "q.png"), f.Src("again.png"));
        // The match is read live on a reader snapshot. TrashAsync takes no claim, so its writer turn can land before the commit.
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new HookAt(CrashPoint.ImportBeforeMatchCommit, () => trash.TrashAsync(p.FileId!.Value).GetAwaiter().GetResult());

        var o = await f.Import(f.Src("again.png"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.HeldForReview, p.FileId, "in_trash", OriginalAction.KeptLibraryCopyInTrash), (o.Kind, o.FileId, o.Reason, o.Original));
        Assert.True(File.Exists(f.Src("again.png")));
        Assert.Empty(f.Bin.Requests);
        Assert.Equal(0, f.Count("SELECT count(*) FROM file_names WHERE name='again.png'"));   // a hold records no name
        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM import_review WHERE kind='in_trash' AND match_file_id={p.FileId} AND decode_state='ok' AND pixel_hash IS NOT NULL
            """));                                                                             // analysed, as a step-5 hold is
        f.AssertConsistent();
    }

    [Fact]
    public async Task A_pixel_holder_trashed_before_the_commit_hands_the_newcomer_to_its_live_twin()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 25);
        var (a, t, _) = await TrashServiceTests.TwinsAsync(f, img);   // A holds the pixel row, T has the same pixels
        img.Pngsave(f.Src("q.png"), compression: 9);                  // other bytes again (step 7 finds A)
        var sha = Sha(f.Src("q.png"));
        var trash = new TrashService(f.Session, f.NearMatch);
        f.Session.Crash = new HookAt(CrashPoint.ImportBeforeMatchCommit, () => trash.TrashAsync(a).GetAwaiter().GetResult());

        var o = await f.Import(f.Src("q.png"), deleteOriginal: true);

        // As LiveMatch resolves a trashed holder's newcomer: against the live twin, which keeps the pixels in the library.
        Assert.Equal((ImportOutcomeKind.SamePixels, (long?)t, OriginalAction.Recycled), (o.Kind, o.FileId, o.Original));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={t} AND name='q.png'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND hash=x'{Convert.ToHexString(sha.ToArray())}' AND status='same_pixels' AND file_id={t}"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        f.AssertConsistent();
    }

    /// <summary>Runs <paramref name="action"/> once when the code passes <paramref name="point"/>, then lets it go on.</summary>
    private sealed class HookAt(string point, Action action) : ICrashPoints
    {
        private int _done;

        public void Hit(string p)
        {
            if (p == point && Interlocked.Exchange(ref _done, 1) == 0) action();
        }
    }

    [Fact]
    public async Task An_image_with_the_pixels_of_a_trashed_file_is_analysed_and_held_in_trash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(120, 80, 16);
        img.WriteToFile(f.Src("p.png"));
        var p = await f.Import(f.Src("p.png"));
        img.Pngsave(f.Src("q.png"), compression: 1);   // other bytes, same pixels: its SHA-256 becomes same_pixels of p
        Assert.Equal(ImportOutcomeKind.SamePixels, (await f.Import(f.Src("q.png"))).Kind);
        await new TrashService(f.Session, f.NearMatch).TrashAsync(p.FileId!.Value);
        var names = f.Count("SELECT count(*) FROM file_names");
        var hashes = f.Count("SELECT count(*) FROM known_hashes");

        img.Pngsave(f.Src("resaved.png"), compression: 9);   // new bytes with the trashed file's pixels (step 7)
        var same = await f.Import(f.Src("resaved.png"), deleteOriginal: true);
        File.Copy(f.Src("q.png"), f.Src("q again.png"));     // bytes known as same_pixels of the trashed file (step 5)
        var sameAgain = await f.Import(f.Src("q again.png"), deleteOriginal: true);

        Assert.Equal((ImportOutcomeKind.HeldForReview, p.FileId, "in_trash", OriginalAction.KeptLibraryCopyInTrash),
            (same.Kind, same.FileId, same.Reason, same.Original));
        Assert.Equal((ImportOutcomeKind.HeldForReview, p.FileId, "in_trash", OriginalAction.KeptLibraryCopyInTrash),
            (sameAgain.Kind, sameAgain.FileId, sameAgain.Reason, sameAgain.Original));
        Assert.True(File.Exists(f.Src("resaved.png")));
        Assert.True(File.Exists(f.Src("q again.png")));
        Assert.Empty(f.Bin.Requests);
        Assert.Equal((names, hashes), (f.Count("SELECT count(*) FROM file_names"), f.Count("SELECT count(*) FROM known_hashes")));   // only the holds
        Assert.Equal(2, f.Count($"""
            SELECT count(*) FROM import_review WHERE kind='in_trash' AND match_file_id={p.FileId} AND match_hash IS NULL
               AND width=120 AND height=80 AND decode_state='ok' AND pixel_hash IS NOT NULL AND phash IS NOT NULL
            """));
        Assert.Equal(2, f.Staging().Length);
        var index = await f.NearMatch.GetAsync();   // as a reload has it: p's file entry and a hash-only entry per hold
        Assert.Equal(3, index.Count);
        Assert.True(index.Remove(Sha(f.Src("resaved.png"))));
        Assert.True(index.Remove(Sha(f.Src("q.png"))));
    }

    [Fact]
    public async Task A_previously_deleted_image_is_analysed_before_it_is_held()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 17);
        img.WriteToFile(f.Src("orig.png"));
        await f.Import(f.Src("orig.png"));
        using (var half = img.Resize(0.5)) half.Pngsave(f.Src("small.png"));   // also a near match of orig.png
        var sha = Sha(f.Src("small.png"));
        await RememberDeletedAsync(f, f.Src("small.png"));
        f.Motw.Zone = 3;

        var held = await f.Import(f.Src("small.png"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted", (long?)null, OriginalAction.Recycled),
            (held.Kind, held.Reason, held.FileId, held.Original));   // the remembered deletion decides, not the near match
        Assert.False(File.Exists(f.Src("small.png")));
        ReviewItem item;
        using (var c = f.Session.Db.OpenReader()) item = Assert.Single(ImportReviewRepository.List(c));
        Assert.Equal(("previously_deleted", 200, 150, 1, DecodeState.Ok, 3, (long?)null),
            (item.Kind, item.File.Width, item.File.Height, item.File.FrameCount, item.File.DecodeState, item.File.MotwZone, item.MatchFileId));
        Assert.NotNull(item.File.PixelHash);
        Assert.NotNull(item.File.PixelHashDecoder);
        Assert.NotNull(item.File.PHash);
        Assert.Equal([f.Session.Layout.StagedPath(sha, "png")], f.Staging());

        var index = await f.NearMatch.GetAsync();   // as a reload from the DB would have it: the stored file and the held newcomer
        Assert.Equal(2, index.Count);
        Assert.True(index.Remove(sha));
    }

    [Fact]
    public async Task A_truncated_previously_deleted_image_is_held_as_unsupported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(120, 80, 18)) img.WriteToFile(f.Src("whole.png"));
        var bytes = await File.ReadAllBytesAsync(f.Src("whole.png"), Ct);
        await File.WriteAllBytesAsync(f.Src("cut.png"), bytes[..100], Ct);
        await RememberDeletedAsync(f, f.Src("cut.png"));

        var held = await f.Import(f.Src("cut.png"));
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (held.Kind, held.Reason));
        Assert.Equal(1, f.Analyzer.Calls);
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review WHERE decode_state='unsupported' AND pixel_hash IS NULL AND phash IS NULL"));
    }

    [Fact]
    public async Task A_failed_previously_deleted_hold_drops_its_index_entry()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(160, 120, 19)) img.WriteToFile(f.Src("a.png"));
        var sha = Sha(f.Src("a.png"));
        await RememberDeletedAsync(f, f.Src("a.png"));
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON import_review BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).RunNonQuery(), Ct);

        var failed = await f.Import(f.Src("a.png"));
        Assert.Equal(ImportOutcomeKind.Failed, failed.Kind);
        Assert.Empty(f.Staging());
        Assert.Equal(0, (await f.NearMatch.GetAsync()).Count);

        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom", tx).RunNonQuery(), Ct);
        Assert.Equal("previously_deleted", (await f.Import(f.Src("a.png"))).Reason);
        Assert.True((await f.NearMatch.GetAsync()).Remove(sha));
    }

    [Fact]
    public async Task Cancelling_while_the_near_match_index_loads_frees_the_import()
    {
        using var loading = new ManualResetEventSlim();
        await using var f = await PipelineFixture.CreateAsync(nearLoader: () =>
        {
            if (!loading.Wait(Timeout * 2)) throw new TimeoutException("the test never let the index load");
            return new HammingIndex();
        });
        using (var img = PipelineFixture.Photoish(120, 80, 20)) img.WriteToFile(f.Src("a.png"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Analyzer.After = async (_, a, _) =>
        {
            await cts.CancelAsync();   // the next wait is for the index, which is still loading
            return a;
        };
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.ImportWith(f.Src("a.png"), cts.Token).WaitAsync(Timeout, Ct));
            Assert.Empty(f.Staging());
        }
        finally
        {
            loading.Set();
        }

        f.Analyzer.After = null;
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("a.png"))).Kind);   // the claims were released
        Assert.Equal(1, (await f.NearMatch.GetAsync()).Count);                             // and no hash-only entry was left
    }

    [Fact]
    public async Task Failures_and_disk_full_pauses_are_traced_with_their_cause()
    {
        using var listener = new CapturingTraceListener();
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            await using var f = await PipelineFixture.CreateAsync(new FullDiskCopier());
            await File.WriteAllTextAsync(f.Src("full.txt"), "x", Ct);
            await Assert.ThrowsAsync<PauseQueueException>(() => f.Import(f.Src("full.txt")));
            Assert.Contains(listener.Lines, l => l.Contains(f.Src("full.txt"), StringComparison.Ordinal)
                                                 && l.Contains("not enough space on the disk", StringComparison.Ordinal));

            var failed = await f.Import(f.Src("missing.txt"));
            Assert.Equal(ImportOutcomeKind.Failed, failed.Kind);
            Assert.Contains(listener.Lines, l => l.Contains(f.Src("missing.txt"), StringComparison.Ordinal)
                                                 && l.Contains(failed.Reason!, StringComparison.Ordinal));
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task A_failed_move_into_the_store_reports_the_pending_move_and_keeps_the_staged_file()
    {
        var failures = 1;   // the first move out of .staging into the store fails, as after a sharing violation
        var files = new MoveFaultStore((_, to) => Path.GetFileName(Path.GetDirectoryName(to)) != ".staging" && Interlocked.Exchange(ref failures, 0) == 1
            ? new IOException("injected sharing violation")
            : null);
        await using var f = await PipelineFixture.CreateAsync(files: files);
        await File.WriteAllTextAsync(f.Src("a.txt"), "hello", Ct);
        var sha = Sha(f.Src("a.txt"));

        var o = await f.Import(f.Src("a.txt"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.Failed, OriginalAction.None), (o.Kind, o.Original));
        Assert.Equal("stored_move_pending: injected sharing violation", o.Reason);
        Assert.Equal(f.Count("SELECT id FROM files"), o.FileId);              // the row is committed
        Assert.Equal([f.Session.Layout.StagedPath(sha, "txt")], f.Staging());  // start-up repair finishes the move
        Assert.True(File.Exists(f.Src("a.txt")));
        Assert.Empty(f.Bin.Requests);

        File.Copy(f.Src("a.txt"), f.Src("a again.txt"));
        var again = await f.Import(f.Src("a again.txt"));
        Assert.Equal((ImportOutcomeKind.AlreadyInLibrary, o.FileId), (again.Kind, again.FileId));
        Assert.Equal([f.Session.Layout.StagedPath(sha, "txt")], f.Staging());  // still needed by the row
    }

    [Fact]
    public async Task A_held_file_staged_under_another_extension_replaces_missing_held_bytes()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("old.txt"), "deleted before", Ct);
        await RememberDeletedAsync(f, f.Src("old.txt"));
        Assert.Equal("previously_deleted", (await f.Import(f.Src("old.txt"))).Reason);
        var heldPath = f.Session.Layout.StagedPath(Sha(f.Src("old.txt")), "txt");

        File.Copy(f.Src("old.txt"), f.Src("old copy.md"));             // held bytes present: this copy is not needed
        Assert.Equal("already_held", (await f.Import(f.Src("old copy.md"))).Reason);
        Assert.Equal([heldPath], f.Staging());

        File.Delete(heldPath);                                          // held bytes gone: this copy takes their place
        File.Copy(f.Src("old.txt"), f.Src("old again.md"));
        var again = await f.Import(f.Src("old again.md"), deleteOriginal: true);
        Assert.Equal((ImportOutcomeKind.HeldForReview, "already_held", OriginalAction.Recycled), (again.Kind, again.Reason, again.Original));
        Assert.Equal([heldPath], f.Staging());
        Assert.Equal("deleted before", await File.ReadAllTextAsync(heldPath, Ct));
        Assert.Equal(1, f.Count("SELECT count(*) FROM import_review"));
    }

    [Fact]
    public async Task A_leftover_staged_copy_nothing_references_is_dropped_when_the_import_does_not_need_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllBytesAsync(f.Src("x.foo"), [9, 8, 7, 6], Ct);   // an unknown type is staged under its arrival extension
        var leftover = f.Session.Layout.StagedPath(Sha(f.Src("x.foo")), "foo");
        File.Copy(f.Src("x.foo"), leftover);                                // as a disk-full pause leaves it for the resumed job
        File.Copy(f.Src("x.foo"), f.Src("x.bar"));
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("x.bar"))).Kind);   // meanwhile stored as .bar
        Assert.Equal([leftover], f.Staging());

        var resumed = await f.Import(f.Src("x.foo"));
        Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, resumed.Kind);
        Assert.Empty(f.Staging());
    }

    [Fact]
    public async Task A_leftover_staged_copy_is_kept_when_the_import_fails_and_used_when_it_is_retried()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await File.WriteAllTextAsync(f.Src("y.txt"), "left over", Ct);
        var sha = Sha(f.Src("y.txt"));
        var leftover = f.Session.Layout.StagedPath(sha, "txt");
        File.Copy(f.Src("y.txt"), leftover);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("CREATE TRIGGER boom BEFORE INSERT ON files BEGIN INSERT INTO no_such_table VALUES(1); END;", tx).RunNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Failed, (await f.Import(f.Src("y.txt"))).Kind);
        Assert.Equal([leftover], f.Staging());

        // A constraint failure that turns out not to be a duplicate also ends Failed (returned, not thrown).
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER boom; CREATE TRIGGER veto BEFORE INSERT ON files BEGIN SELECT RAISE(ABORT, 'vetoed'); END;", tx).RunNonQuery(), Ct);
        var vetoed = await f.Import(f.Src("y.txt"));
        Assert.Equal(ImportOutcomeKind.Failed, vetoed.Kind);
        Assert.Contains("vetoed", vetoed.Reason);
        Assert.Equal([leftover], f.Staging());

        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DROP TRIGGER veto", tx).RunNonQuery(), Ct);
        Assert.Equal(ImportOutcomeKind.Imported, (await f.Import(f.Src("y.txt"))).Kind);
        Assert.Empty(f.Staging());
        Assert.True(File.Exists(f.Session.Layout.StoredPath(sha, "txt")));
    }

    [Fact]
    public async Task CommitNew_writes_the_file_its_arrival_name_and_its_hashes_at_the_given_time()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var sha = Hash256.FromBytes(SHA256.HashData([1, 2, 3]));
        var pixel = Hash256.FromBytes(SHA256.HashData([4]));
        var file = new NewFile(sha, new Md5Hash(5, 6), "png", 3, "image/png", 2, 1, null, 1, null, 0xF0F, pixel, "pngload", DecodeState.Ok, 77, 3);
        var id = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, file, "a.png", 1234), Ct);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND imported_at=1234 AND disk_mtime=77 AND motw_zone=3 AND phash=3855"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM file_names WHERE file_id={id} AND name='a.png' AND source='import' AND first_seen=1234"));
        Assert.Equal(3, f.Count($"SELECT count(*) FROM known_hashes WHERE file_id={id} AND status='in_library' AND first_seen=1234"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='sha256' AND phash=3855"));
    }

    /// <summary>Other bytes (by SHA-256) with a forced MD5: no real collision is needed to test the rule.</summary>
    private static NewFile FakeFile(byte seed, Md5Hash md5) =>
        new(Hash256.FromBytes(SHA256.HashData([seed])), md5, "bin", 1, "application/octet-stream", null, null, null, null, null, null, null, null,
            DecodeState.Unsupported, 0, null);

    private static (KnownHashStatus Status, long? FileId) Known(PipelineFixture f, HashAlgo algo, byte[] hash)
    {
        using var c = f.Session.Db.OpenReader();
        var k = KnownHashesRepository.Get(c, null, algo, hash);
        Assert.NotNull(k);
        return (k.Status, k.FileId);
    }

    [Fact]
    public async Task An_md5_collision_keeps_the_first_row_and_traces_the_clash()
    {
        using var listener = new CapturingTraceListener();
        System.Diagnostics.Trace.Listeners.Add(listener);
        try
        {
            await using var f = await PipelineFixture.CreateAsync();
            var md5 = new Md5Hash(0xC011_1DE5, 0x0000_F1F5);
            var first = FakeFile(1, md5);
            var id1 = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, first, "first.bin", 1), Ct);

            var second = FakeFile(2, md5);                                   // other bytes, the same MD5 (spec §4)
            var id2 = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, second, "second.bin", 2), Ct);
            var third = FakeFile(3, md5);                                    // and other bytes again, same pixels as the second
            await f.Session.Db.Writer.RunAsync((c, tx) =>
            {
                ImportPipeline.RecordMatch(c, tx, FilesRepository.GetById(c, tx, id2)!, third, "third.bin", 3);
                return 0;
            }, Ct);

            Assert.Equal((KnownHashStatus.InLibrary, (long?)id1), Known(f, HashAlgo.Md5, md5.ToArray()));   // md5: still finds the first file
            Assert.Equal((KnownHashStatus.InLibrary, (long?)id2), Known(f, HashAlgo.Sha256, second.Sha256.ToArray()));
            Assert.Equal((KnownHashStatus.SamePixels, (long?)id2), Known(f, HashAlgo.Sha256, third.Sha256.ToArray()));
            Assert.Equal(2, listener.Lines.Count(l => l.Contains(md5.ToHex(), StringComparison.Ordinal) && l.Contains("collision", StringComparison.Ordinal)));
            Assert.Contains(listener.Lines, l => l.Contains(md5.ToHex(), StringComparison.Ordinal) && l.Contains(second.Sha256.ToHex(), StringComparison.Ordinal));

            // A purge of the second file forgets its own hashes only: the first file's MD5 row stays. The rows were committed
            // without files; a trash asks for them (or for proof that the files folder is the library's).
            foreach (var fake in new[] { first, second })
            {
                var path = f.Session.Layout.StoredPath(fake.Sha256, fake.Ext);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, "fake", Ct);
            }

            var trash = new TrashService(f.Session, f.NearMatch);
            await trash.TrashAsync(id2);
            f.Clock.NowMs += 31L * 24 * 3600 * 1000;
            Assert.Equal(1, await trash.PurgeAsync(Ct));
            Assert.Equal((KnownHashStatus.InLibrary, (long?)id1), Known(f, HashAlgo.Md5, md5.ToArray()));
        }
        finally
        {
            System.Diagnostics.Trace.Listeners.Remove(listener);
        }
    }

    [Fact]
    public async Task An_md5_row_moves_with_its_own_bytes_but_not_to_other_bytes_with_the_same_pixels()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var holder = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, FakeFile(10, new Md5Hash(10, 10)), "holder.bin", 1), Ct);
        var md5 = new Md5Hash(11, 11);
        var known = FakeFile(11, md5);                                        // known as same_pixels of the holder (step 7)
        var clash = FakeFile(12, md5);                                        // other bytes, the same MD5
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            ImportPipeline.RecordMatch(c, tx, FilesRepository.GetById(c, tx, holder)!, known, "known.bin", 2);
            return ImportPipeline.CommitNew(c, tx, clash, "clash.bin", 3);
        }, Ct);
        Assert.Equal((KnownHashStatus.SamePixels, (long?)holder), Known(f, HashAlgo.Md5, md5.ToArray()));   // other bytes: kept

        // Its own bytes stored as a file of their own (the library check adopts them so): the MD5 row goes with them.
        var own = await f.Session.Db.Writer.RunAsync((c, tx) => ImportPipeline.CommitNew(c, tx, known, "known.bin", 4), Ct);
        Assert.Equal((KnownHashStatus.InLibrary, (long?)own), Known(f, HashAlgo.Md5, md5.ToArray()));
    }

    // ---------------------------------------------------------------- ffmpeg image decode fallback (M1b Task 5)

    [Theory]
    [InlineData("sample.bmp", "image/bmp", "bmp")]
    [InlineData("sample.jxl", "image/jxl", "jpegxl")]
    [InlineData("sample.heic", "image/heic", "hevc")]
    public async Task Formats_libvips_cannot_read_import_through_the_ffmpeg_fallback(string name, string mime, string codec)
    {
        var fallback = new FfmpegImageDecoder(TestFfmpeg.Require(7, 1), new ProcessRunner());
        await using var f = await PipelineFixture.CreateAsync(fallback: fallback);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", name), f.Src(name));

        var o = await f.Import(f.Src(name));

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={o.FileId} AND mime='{mime}' AND width=16 AND height=16 AND frame_count=1
               AND pixel_hash IS NOT NULL AND pixel_hash_decoder LIKE 'ffmpeg/%/{codec}' AND phash IS NOT NULL AND decode_state='ok'
            """));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND file_id={o.FileId} AND status='in_library'"));
        Assert.NotNull(f.Session.Thumbs.Get(o.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Without_the_fallback_bmp_is_stored_unsupported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", "sample.bmp"), f.Src("a.bmp"));

        var o = await f.Import(f.Src("a.bmp"));

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={o.FileId} AND decode_state='unsupported' AND pixel_hash IS NULL"));
    }

    // ---------------------------------------------------------------- video (M1b Task 2)

    private static string VideoFixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "video", name);

    private static readonly VideoInfo TinyInfo = new(1000, 64, 48, HasAudio: true, FrameCount: 10, VideoCodec: "h264");

    [Fact]
    public async Task Importing_a_video_records_duration_audio_and_phash_without_pixel_hash()
    {
        var framePath = Path.Combine(Path.GetTempPath(), $"ts-frame-{Guid.NewGuid():N}.png");
        using (var img = PipelineFixture.Photoish(64, 48, 5)) img.WriteToFile(framePath);
        var png = await File.ReadAllBytesAsync(framePath, Ct);
        var expected = PHashReader.Compute(framePath)!.Value.Hash;
        File.Delete(framePath);
        var probe = new FakeVideoProbe(TinyInfo, png);
        await using var f = await PipelineFixture.CreateAsync(video: probe);
        File.Copy(VideoFixture("tiny.mp4"), f.Src("clip.mp4"));

        var outcome = await f.Import(f.Src("clip.mp4"));

        Assert.Equal(ImportOutcomeKind.Imported, outcome.Kind);
        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={outcome.FileId} AND mime='video/mp4' AND ext='mp4' AND width=64 AND height=48
               AND duration_ms=1000 AND frame_count=10 AND has_audio=1 AND pixel_hash IS NULL AND pixel_hash_decoder IS NULL
               AND decode_state='ok'
            """));
        Assert.Equal(expected, PHashOf(f, "files", outcome.FileId));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        // The frame came from the staged copy (named by its hash, never a '%'), at 10% of the duration.
        var (path, atMs, _) = Assert.Single(probe.FrameRequests);
        Assert.Equal((Sha(f.Src("clip.mp4")).ToHex() + ".mp4", 100L), (Path.GetFileName(path), atMs));
        f.AssertConsistent();
    }

    [Theory]
    [InlineData(false)]   // ffprobe cannot read it
    [InlineData(true)]    // it probes, but its frame times out
    public async Task Unreadable_video_is_stored_unsupported(bool probes)
    {
        await using var f = await PipelineFixture.CreateAsync(video: new FakeVideoProbe(probes ? TinyInfo : null, null));
        File.Copy(VideoFixture("broken.mkv"), f.Src("broken.mkv"));

        var outcome = await f.Import(f.Src("broken.mkv"));

        Assert.Equal(ImportOutcomeKind.Imported, outcome.Kind);
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={outcome.FileId} AND decode_state='unsupported' AND phash IS NULL AND pixel_hash IS NULL"));
        var known = probes ? "width=64 AND height=48 AND duration_ms=1000 AND has_audio=1" : "width IS NULL AND duration_ms IS NULL AND has_audio IS NULL";
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={outcome.FileId} AND {known}"));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Import_writes_t256()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(600, 300, 5)) img.WriteToFile(f.Src("wide.png"));
        await File.WriteAllTextAsync(f.Src("note.txt"), "no picture here", Ct);

        var o = await f.Import(f.Src("wide.png"));
        var text = await f.Import(f.Src("note.txt"));

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        var row = f.Session.Thumbs.Get(o.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256);
        Assert.NotNull(row);
        Assert.Equal((256, 128), (row.Width, row.Height));
        Assert.Equal(Curio.Core.Thumbs.ThumbSpec.SourceKey(Sha(f.Src("wide.png")), null), row.SourceKey);
        Assert.Equal(ImportOutcomeKind.Imported, text.Kind);
        Assert.Null(f.Session.Thumbs.Get(text.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256));   // the analysis made none
    }

    [Fact]
    public async Task Adopted_stored_file_gets_its_t256()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(300, 600, 6)) img.WriteToFile(f.Src("tall.png"));
        var first = await f.Import(f.Src("tall.png"));
        await f.Session.Thumbs.DeleteFilesAsync([first.FileId!.Value]);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("DELETE FROM files WHERE id=$id", tx).P("$id", first.FileId).RunNonQuery(), Ct);

        var adopted = await f.Pipeline.AdoptStoredAsync(f.Session.Layout.StoredPath(Sha(f.Src("tall.png")), "png"), Ct);

        Assert.Equal(ImportOutcomeKind.Imported, adopted.Kind);
        var row = f.Session.Thumbs.Get(adopted.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256);
        Assert.NotNull(row);
        Assert.Equal((128, 256), (row.Width, row.Height));
    }

    [Fact]
    public async Task A_failed_t256_write_does_not_change_the_outcome()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(200, 100, 7)) img.WriteToFile(f.Src("a.png"));
        await f.Session.Thumbs.DisposeAsync();   // every thumbs.db write now fails
        using var trace = CapturingTraceListener.Attach();

        var o = await f.Import(f.Src("a.png"));

        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        Assert.Contains(trace.Lines, l => l.Contains($"file {o.FileId}", StringComparison.Ordinal) && l.Contains("t256", StringComparison.Ordinal));
        f.AssertConsistent();
    }

    [Fact]
    public async Task The_t256_write_waits_for_thumbs_db_only_after_the_claims_and_the_original_are_done()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(200, 100, 8)) img.WriteToFile(f.Src("a.png"));
        File.Copy(f.Src("a.png"), f.Src("same.png"));
        // thumbs.db's writer is busy (a large clear or eviction): every thumbnail write waits behind it.
        var busy = new ManualResetEventSlim();
        var writerBlocked = f.Session.Thumbs.Db.Writer.RunAsync((_, _) => busy.Wait(TimeSpan.FromSeconds(30)), Ct);
        try
        {
            var first = f.Import(f.Src("a.png"), deleteOriginal: true);

            // The original goes to the Recycle Bin, and the SHA-256 claim is free for the same bytes, while the write waits.
            var deadline = DateTime.UtcNow.AddSeconds(20);
            while (f.Bin.Requests.Count == 0 && DateTime.UtcNow < deadline) await Task.Delay(10, Ct);
            Assert.Equal([f.Src("a.png")], f.Bin.Requests);
            var second = await f.Import(f.Src("same.png")).WaitAsync(TimeSpan.FromSeconds(20), Ct);
            Assert.Equal(ImportOutcomeKind.AlreadyInLibrary, second.Kind);
            Assert.False(first.IsCompleted);

            busy.Set();
            var o = await first;
            Assert.Equal((ImportOutcomeKind.Imported, OriginalAction.Recycled), (o.Kind, o.Original));
            Assert.NotNull(f.Session.Thumbs.Get(o.FileId!.Value, Curio.Core.Thumbs.ThumbKind.T256));
        }
        finally
        {
            busy.Set();
            await writerBlocked;
        }
    }
}
