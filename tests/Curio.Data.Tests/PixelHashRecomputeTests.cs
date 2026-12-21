using NetVips;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Imaging;

namespace Curio.Data.Tests;

public class PixelHashRecomputeTests
{
    private const string OldJpeg = "libvips/0.0.0/jpegload";
    private const long ImportedAt = 1_000;   // PipelineFixture's clock at import

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Current => VipsSetup.LibvipsVersion;

    /// <summary>The running ffmpeg's version in these tests.</summary>
    private const string CurrentFfmpeg = "9.1";

    /// <summary>A made-up pixel hash for <paramref name="id"/> (distinct per file, so two files can be aged at once).</summary>
    private static Hash256 Fake(long id)
    {
        var b = new byte[Hash256.Size];
        b[0] = 0xFA;
        b[31] = (byte)id;
        return Hash256.FromBytes(b);
    }

    private static async Task<long> ImportAsync(PipelineFixture f, string name, int seed)
    {
        using (var img = PipelineFixture.Photoish(64, 48, seed))
        {
            if (name.EndsWith(".jpg", StringComparison.Ordinal)) img.WriteToFile(f.Src(name), new VOption { { "Q", 90 } });
            else img.WriteToFile(f.Src(name));
        }

        var o = await f.Import(f.Src(name));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        return o.FileId!.Value;
    }

    /// <summary>Makes a file's pixel hash look made by an older libvips: a fake hash in <c>files</c> and in the pixel row it holds.</summary>
    private static Task AgeAsync(PipelineFixture f, long id, string decoder = OldJpeg) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            c.Cmd("UPDATE known_hashes SET hash=$fake WHERE algo='pixel' AND file_id=$id", tx).P("$fake", Fake(id).ToArray()).P("$id", id).RunNonQuery();
            c.Cmd("UPDATE files SET pixel_hash=$fake, pixel_hash_decoder=$d WHERE id=$id", tx)
                .P("$fake", Fake(id).ToArray()).P("$d", decoder).P("$id", id).RunNonQuery();
            return 0;
        }, Ct);

    private static Task SqlAsync(PipelineFixture f, string sql, params (string Name, object? Value)[] ps) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.Cmd(sql, tx);
            foreach (var (n, v) in ps) cmd.P(n, v);
            return cmd.ExecuteNonQuery();
        }, Ct);

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    /// <summary>The pixel-hash row of <paramref name="px"/>: status, holder and first_seen; null when there is none.</summary>
    private static (string Status, long? FileId, long FirstSeen)? PixelRow(PipelineFixture f, Hash256 px)
    {
        using var c = f.Session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT status, file_id, first_seen FROM known_hashes WHERE algo='pixel' AND hash=$h").P("$h", px.ToArray());
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt64OrNull(1), r.GetInt64(2)) : null;
    }

    private static (string, long?) Held(PipelineFixture f, Hash256 px) => PixelRow(f, px) is { } k ? (k.Status, k.FileId) : ("none", null);

    private static Task<int> RunAsync(PipelineFixture f, CancellationToken? ct = null, string? ffmpeg = CurrentFfmpeg) =>
        new PixelHashRecompute(f.Session, f.Analyzer).RunAsync(new DecoderVersions(Current, ffmpeg), ct ?? Ct);

    [Fact]
    public async Task Lossy_rows_with_an_old_decoder_are_recomputed_and_lossless_rows_are_left()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var png = await ImportAsync(f, "b.png", 4);
        var real = Row(f, jpg).PixelHash!.Value;
        var pngHash = Row(f, png).PixelHash!.Value;
        await AgeAsync(f, jpg);
        await SqlAsync(f, "UPDATE files SET pixel_hash_decoder='libvips/0.0.0/pngload' WHERE id=$id", ("$id", png));

        Assert.Equal(1, await RunAsync(f));

        var row = Row(f, jpg);
        Assert.StartsWith($"libvips/{Current}/jpegload", row.PixelHashDecoder);
        Assert.Equal(real, row.PixelHash);
        Assert.Equal("none", Held(f, Fake(jpg)).Item1);
        Assert.Equal(("in_library", (long?)jpg), Held(f, real));
        Assert.Equal(("libvips/0.0.0/pngload", (Hash256?)pngHash), (Row(f, png).PixelHashDecoder, Row(f, png).PixelHash));
        Assert.Equal(("in_library", (long?)png), Held(f, pngHash));
    }

    [Theory]
    [InlineData("libvips/{current}/jpegload", "store")]   // made by the running decoder
    [InlineData("ffmpeg/7.1/bmp", "store")]               // the ffmpeg fallback's lossless decoder
    [InlineData("ffmpeg/9.1/hevc", "store")]              // made by the running ffmpeg
    [InlineData("other/0.0.0/jpegload", "store")]         // an engine nobody runs
    [InlineData("libvips/0.0.0/jpegload", "linked")]      // linked files are M11's
    [InlineData("libvips/0.0.0", "store")]                // not a decoder id
    public async Task Other_rows_are_not_candidates(string decoder, string storage)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        await AgeAsync(f, jpg, decoder.Replace("{current}", Current, StringComparison.Ordinal));
        await SqlAsync(f, "UPDATE files SET storage=$s WHERE id=$id", ("$s", storage), ("$id", jpg));

        Assert.Equal(0, await RunAsync(f));

        Assert.Equal((Hash256?)Fake(jpg), Row(f, jpg).PixelHash);
        Assert.Equal(1, f.Analyzer.Calls);   // only the import analysed it
    }

    [Fact]
    public async Task A_recompute_that_finds_the_same_hash_only_updates_the_decoder()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var twin = await ImportAsync(f, "b.png", 4);
        var real = Row(f, jpg).PixelHash!.Value;
        // A live twin with the same pixels: a recompute that found nothing new must not hand the row to it.
        await SqlAsync(f, "UPDATE files SET pixel_hash=$px WHERE id=$id", ("$px", real.ToArray()), ("$id", twin));
        await SqlAsync(f, "UPDATE files SET pixel_hash_decoder=$d WHERE id=$id", ("$d", OldJpeg), ("$id", jpg));
        f.Clock.NowMs = 50_000;

        Assert.Equal(1, await RunAsync(f));

        Assert.StartsWith($"libvips/{Current}/jpegload", Row(f, jpg).PixelHashDecoder);
        Assert.Equal(real, Row(f, jpg).PixelHash);
        Assert.Equal(("in_library", (long?)jpg, ImportedAt), PixelRow(f, real));
    }

    [Fact]
    public async Task The_new_pixel_row_keeps_the_first_seen_of_the_old_one()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        f.Clock.NowMs = 50_000;

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(("in_library", (long?)jpg, ImportedAt), PixelRow(f, real));
    }

    /// <summary><c>status_changed_at</c> of the pixel row of <paramref name="px"/>; null when the row or the value is missing.</summary>
    private static long? StatusChangedAt(PipelineFixture f, Hash256 px)
    {
        using var c = f.Session.Db.OpenReader();
        using var cmd = c.Cmd("SELECT status_changed_at FROM known_hashes WHERE algo='pixel' AND hash=$h").P("$h", px.ToArray());
        return cmd.ExecuteScalar() is long v ? v : null;
    }

    [Fact]
    public async Task A_new_pixel_row_is_dated_by_the_clock_not_by_the_old_rows_first_seen()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        f.Clock.NowMs = 50_000;

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(("in_library", (long?)jpg, ImportedAt), PixelRow(f, real));   // first_seen is the old row's
        Assert.Equal(50_000, StatusChangedAt(f, real));                            // the status was written now
    }

    [Fact]
    public async Task A_status_change_of_an_existing_pixel_row_is_dated_by_the_clock()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        // The pixels the new decoder gives were once deleted; this file now holds them (the row changes status).
        await SqlAsync(f, "INSERT INTO known_hashes(algo, hash, status, do_not_reimport, first_seen, status_changed_at) VALUES('pixel', $px, 'deleted', 0, 7, 8)",
            ("$px", real.ToArray()));
        f.Clock.NowMs = 50_000;

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(("in_library", (long?)jpg, 7L), PixelRow(f, real));   // an update keeps the row's first_seen
        Assert.Equal(50_000, StatusChangedAt(f, real));
    }

    [Fact]
    public async Task A_live_twin_with_the_old_hash_takes_the_old_row()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var twin = await ImportAsync(f, "b.png", 4);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        // The PNG decodes to the pixels the old JPEG decoder gave; its own pixel row goes, the JPEG holds the shared one.
        await SqlAsync(f, "DELETE FROM known_hashes WHERE algo='pixel' AND file_id=$id", ("$id", twin));
        await SqlAsync(f, "UPDATE files SET pixel_hash=$px WHERE id=$id", ("$px", Fake(jpg).ToArray()), ("$id", twin));

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(("in_library", (long?)twin), Held(f, Fake(jpg)));
        Assert.Equal(("in_library", (long?)jpg), Held(f, real));
        Assert.Equal((Hash256?)Fake(jpg), Row(f, twin).PixelHash);
    }

    [Fact]
    public async Task A_new_hash_held_by_another_live_file_stays_with_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var other = await ImportAsync(f, "b.png", 4);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        // The other file has the pixels the new decoder gives and holds their row.
        await SqlAsync(f, "DELETE FROM known_hashes WHERE algo='pixel' AND file_id=$id", ("$id", other));
        await SqlAsync(f, "INSERT INTO known_hashes(algo, hash, status, file_id, do_not_reimport, first_seen) VALUES('pixel', $px, 'in_library', $id, 0, 1)",
            ("$px", real.ToArray()), ("$id", other));
        await SqlAsync(f, "UPDATE files SET pixel_hash=$px WHERE id=$id", ("$px", real.ToArray()), ("$id", other));

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(real, Row(f, jpg).PixelHash);
        Assert.Equal(("in_library", (long?)other), Held(f, real));
        Assert.Equal("none", Held(f, Fake(jpg)).Item1);
    }

    [Fact]
    public async Task A_trashed_file_is_recomputed_from_the_trash_and_keeps_its_trashed_rows()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        f.Clock.NowMs = 5_000;
        await new TrashService(f.Session, f.NearMatch).TrashAsync(jpg);
        f.Clock.NowMs = 50_000;

        Assert.Equal(1, await RunAsync(f));

        var row = Row(f, jpg);
        Assert.Equal(("trashed", "inbox", (long?)5_000), (row.Status, row.RestoreStatus, row.TrashedAt));
        Assert.StartsWith($"libvips/{Current}/jpegload", row.PixelHashDecoder);
        Assert.Equal(real, row.PixelHash);
        Assert.True(File.Exists(f.Session.Layout.TrashPath(row.Sha256, row.Ext)));
        Assert.False(File.Exists(f.Session.Layout.StoredPath(row.Sha256, row.Ext)));
        // A trashed file without a live twin keeps holding its pixel row as in_library (TrashService does not change it).
        Assert.Equal(("in_library", (long?)jpg), Held(f, real));
        Assert.Equal("none", Held(f, Fake(jpg)).Item1);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_that_changed_during_the_analysis_is_not_overwritten(bool changeDecoder)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var real = Row(f, jpg).PixelHash!.Value;
        await AgeAsync(f, jpg);
        var otherHash = Fake(200);
        f.Analyzer.After = async (_, a, ct) =>
        {
            if (changeDecoder) await SqlAsync(f, "UPDATE files SET pixel_hash_decoder='libvips/0.0.1/jpegload' WHERE id=$id", ("$id", jpg));
            else await SqlAsync(f, "UPDATE files SET pixel_hash=$px WHERE id=$id", ("$px", otherHash.ToArray()), ("$id", jpg));
            return a;
        };

        Assert.Equal(0, await RunAsync(f));

        var row = Row(f, jpg);
        Assert.Equal(changeDecoder ? ((Hash256?)Fake(jpg), "libvips/0.0.1/jpegload") : (otherHash, OldJpeg), (row.PixelHash, row.PixelHashDecoder));
        Assert.Equal(("in_library", (long?)jpg), Held(f, Fake(jpg)));
        Assert.Equal("none", Held(f, real).Item1);
    }

    [Fact]
    public async Task A_failed_analysis_keeps_the_old_values_and_the_run_goes_on()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var bad = await ImportAsync(f, "a.jpg", 3);
        var good = await ImportAsync(f, "b.jpg", 5);
        await AgeAsync(f, bad);
        await AgeAsync(f, good);
        var badPath = f.Session.Layout.StoredPath(Row(f, bad).Sha256, "jpg");
        f.Analyzer.After = (path, a, _) => path == badPath ? throw new InvalidOperationException("decoder crashed") : Task.FromResult(a);

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(((Hash256?)Fake(bad), OldJpeg), (Row(f, bad).PixelHash, Row(f, bad).PixelHashDecoder));
        Assert.Equal(("in_library", (long?)bad), Held(f, Fake(bad)));
        Assert.StartsWith($"libvips/{Current}/", Row(f, good).PixelHashDecoder);
    }

    [Fact]
    public async Task An_analysis_without_a_pixel_hash_keeps_the_old_values()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        await AgeAsync(f, jpg);
        f.Analyzer.After = (_, a, _) => Task.FromResult(a with { PixelHash = null, PixelHashDecoder = null, State = DecodeState.Unsupported });

        Assert.Equal(0, await RunAsync(f));

        Assert.Equal(((Hash256?)Fake(jpg), OldJpeg), (Row(f, jpg).PixelHash, Row(f, jpg).PixelHashDecoder));
        Assert.Equal(("in_library", (long?)jpg), Held(f, Fake(jpg)));
    }

    [Fact]
    public async Task A_missing_file_is_skipped_and_the_run_goes_on()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var gone = await ImportAsync(f, "a.jpg", 3);
        var here = await ImportAsync(f, "b.jpg", 5);
        await AgeAsync(f, gone);
        await AgeAsync(f, here);
        File.Delete(f.Session.Layout.StoredPath(Row(f, gone).Sha256, "jpg"));
        var callsBefore = f.Analyzer.Calls;

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(1, f.Analyzer.Calls - callsBefore);   // the missing file never reached the decoder
        Assert.Equal(((Hash256?)Fake(gone), OldJpeg), (Row(f, gone).PixelHash, Row(f, gone).PixelHashDecoder));
        Assert.StartsWith($"libvips/{Current}/", Row(f, here).PixelHashDecoder);
    }

    [Fact]
    public async Task Cancellation_during_an_analysis_stops_the_run()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        await AgeAsync(f, jpg);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        f.Analyzer.After = (_, _, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<ImageAnalysis>(null!);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(f, cts.Token));

        Assert.Equal(((Hash256?)Fake(jpg), OldJpeg), (Row(f, jpg).PixelHash, Row(f, jpg).PixelHashDecoder));
    }

    [Theory]
    [InlineData("hevc")]
    [InlineData("jpegxl")]
    [InlineData("av1")]
    public async Task Ffmpeg_version_change_recomputes_ffmpeg_hashes(string codec)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var file = await ImportAsync(f, "a.png", 3);
        var real = Row(f, file).PixelHash!.Value;
        await AgeAsync(f, file, $"ffmpeg/9.0/{codec}");
        // Stands in for the fallback: the running ffmpeg decodes the same pixels.
        f.Analyzer.After = (_, a, _) => Task.FromResult(a with { PixelHashDecoder = $"ffmpeg/{CurrentFfmpeg}/{codec}" });

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(($"ffmpeg/{CurrentFfmpeg}/{codec}", (Hash256?)real), (Row(f, file).PixelHashDecoder, Row(f, file).PixelHash));
        Assert.Equal(("in_library", (long?)file), Held(f, real));
        Assert.Equal("none", Held(f, Fake(file)).Item1);
    }

    [Fact]
    public async Task Ffmpeg_hashes_are_left_while_ffmpeg_is_missing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var file = await ImportAsync(f, "a.png", 3);
        await AgeAsync(f, file, "ffmpeg/9.0/hevc");

        Assert.Equal(0, await RunAsync(f, ffmpeg: null));

        Assert.Equal(("ffmpeg/9.0/hevc", (Hash256?)Fake(file)), (Row(f, file).PixelHashDecoder, Row(f, file).PixelHash));
        Assert.Equal(1, f.Analyzer.Calls);   // only the import analysed it
    }

    [Fact]
    public async Task Libvips_and_ffmpeg_rows_are_recomputed_in_one_run()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        var png = await ImportAsync(f, "b.png", 4);
        await AgeAsync(f, jpg);
        await AgeAsync(f, png, "ffmpeg/9.0/hevc");
        f.Analyzer.After = (path, a, _) =>
            Task.FromResult(path.EndsWith(".png", StringComparison.Ordinal) ? a with { PixelHashDecoder = $"ffmpeg/{CurrentFfmpeg}/hevc" } : a);

        Assert.Equal(2, await RunAsync(f));

        Assert.StartsWith($"libvips/{Current}/jpegload", Row(f, jpg).PixelHashDecoder);
        Assert.Equal($"ffmpeg/{CurrentFfmpeg}/hevc", Row(f, png).PixelHashDecoder);
    }

    [Fact]
    public async Task The_decoder_id_the_analysis_returns_is_stored()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        await AgeAsync(f, jpg);
        f.Analyzer.After = (_, a, _) => Task.FromResult(a with { PixelHashDecoder = "ffmpeg/7.1/mjpeg" });

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal("ffmpeg/7.1/mjpeg", Row(f, jpg).PixelHashDecoder);
    }

    [Fact]
    public async Task The_maintenance_gate_is_held_per_file_so_a_files_root_move_gets_in_between()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var first = await ImportAsync(f, "a.jpg", 3);
        var second = await ImportAsync(f, "b.jpg", 5);
        await AgeAsync(f, first);
        await AgeAsync(f, second);
        var callsBefore = f.Analyzer.Calls;
        var moveAsked = new TaskCompletionSource<(Task<IDisposable> Move, bool WaitedDuringAnalysis)>(TaskCreationOptions.RunContinuationsAsynchronously);
        f.Analyzer.After = (_, a, ct) =>
        {
            if (!moveAsked.Task.IsCompleted)
            {
                var move = f.Session.Maintenance.EnterExclusiveAsync(ct);
                moveAsked.SetResult((move, !move.IsCompleted));
            }

            return Task.FromResult(a);
        };

        var run = RunAsync(f);
        var (moveTask, waitedDuringAnalysis) = await moveAsked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        using (await moveTask.WaitAsync(TimeSpan.FromSeconds(30), Ct))
        {
            Assert.True(waitedDuringAnalysis);                      // the analysis ran under the shared lease
            Assert.Equal(1, f.Analyzer.Calls - callsBefore);        // the move got in after the first file ...
            Assert.StartsWith($"libvips/{Current}/", Row(f, first).PixelHashDecoder);
            Assert.False(run.IsCompleted);                          // ... and before the second
        }

        Assert.Equal(2, await run);
        Assert.StartsWith($"libvips/{Current}/", Row(f, second).PixelHashDecoder);
    }

    [Fact]
    public async Task A_trashed_file_recomputed_before_its_live_twin_leaves_the_new_row_with_the_live_one()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var trashed = await ImportAsync(f, "a.jpg", 3);
        var live = await ImportAsync(f, "b.jpg", 5);
        var real = Row(f, trashed).PixelHash!.Value;
        await AgeAsync(f, trashed);
        // The live file shares the old pixels (and so the row's twin), and its own row for the new pixels is gone.
        await SqlAsync(f, "DELETE FROM known_hashes WHERE algo='pixel' AND file_id=$id", ("$id", live));
        await SqlAsync(f, "UPDATE files SET pixel_hash=$px, pixel_hash_decoder=$d WHERE id=$id",
            ("$px", Fake(trashed).ToArray()), ("$d", OldJpeg), ("$id", live));
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);   // hands the old row to the live twin
        Assert.Equal(("in_library", (long?)live), Held(f, Fake(trashed)));
        var livePath = f.Session.Layout.StoredPath(Row(f, live).Sha256, "jpg");
        f.Analyzer.After = (path, a, _) => Task.FromResult(path == livePath ? a with { PixelHash = real } : a);

        Assert.Equal(2, await RunAsync(f));   // the trashed file (lower id) first

        Assert.Equal(real, Row(f, live).PixelHash);
        Assert.Equal(("in_library", (long?)live), Held(f, real));
        Assert.Equal("none", Held(f, Fake(trashed)).Item1);
    }

    [Fact]
    public async Task A_quarantined_row_is_never_analysed()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var jpg = await ImportAsync(f, "a.jpg", 3);
        await AgeAsync(f, jpg);
        await SqlAsync(f, "UPDATE files SET decode_state='quarantined' WHERE id=$id", ("$id", jpg));
        var callsBefore = f.Analyzer.Calls;

        Assert.Equal(0, await RunAsync(f));

        Assert.Equal(callsBefore, f.Analyzer.Calls);
        Assert.Equal(((Hash256?)Fake(jpg), OldJpeg), (Row(f, jpg).PixelHash, Row(f, jpg).PixelHashDecoder));
        Assert.Equal(("in_library", (long?)jpg), Held(f, Fake(jpg)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_row_purged_or_updated_between_the_scan_and_its_turn_never_reaches_the_analyzer(bool purge)
    {
        await using var f = await PipelineFixture.CreateAsync();
        var first = await ImportAsync(f, "a.jpg", 3);
        var second = await ImportAsync(f, "b.jpg", 5);
        await AgeAsync(f, first);
        await AgeAsync(f, second);
        var callsBefore = f.Analyzer.Calls;
        var secondPath = f.Session.Layout.StoredPath(Row(f, second).Sha256, "jpg");
        f.Analyzer.After = async (path, a, _) =>
        {
            Assert.NotEqual(secondPath, path);   // the second file must not be analysed
            if (purge)
            {
                await SqlAsync(f, "DELETE FROM known_hashes WHERE file_id=$id", ("$id", second));
                await SqlAsync(f, "DELETE FROM files WHERE id=$id", ("$id", second));
            }
            else await SqlAsync(f, "UPDATE files SET pixel_hash_decoder=$d WHERE id=$id", ("$d", $"libvips/{Current}/jpegload"), ("$id", second));
            return a;
        };

        Assert.Equal(1, await RunAsync(f));

        Assert.Equal(1, f.Analyzer.Calls - callsBefore);
        if (!purge) Assert.Equal((Hash256?)Fake(second), Row(f, second).PixelHash);
    }
}
