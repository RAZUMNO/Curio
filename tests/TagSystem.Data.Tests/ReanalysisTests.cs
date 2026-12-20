using System.Numerics;
using System.Security.Cryptography;
using NetVips;
using TagSystem.Core.Files;
using TagSystem.Core.Hashing;
using TagSystem.Core.Import;
using TagSystem.Core.Thumbs;
using TagSystem.Data.Import;
using TagSystem.Data.Library;
using TagSystem.Data.Maintenance;
using TagSystem.Data.Repositories;
using TagSystem.Data.Sql;
using TagSystem.Media.Imaging;
using TagSystem.Media.Video;
using TagSystem.TestSupport;

namespace TagSystem.Data.Tests;

public class ReanalysisTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly VideoInfo TinyInfo = new(1000, 64, 48, HasAudio: true, FrameCount: 10, VideoCodec: "h264");

    private static readonly ImageAnalysis Unreadable = new(null, null, null, null, null, null, false, DecodeState.Unsupported);

    /// <summary>
    /// Imports <paramref name="name"/> (written by <paramref name="write"/>) with its analysis forced unsupported, as M1a
    /// stored the formats it could not read: no size, no hashes, no <c>t256</c>.
    /// </summary>
    private static async Task<long> ImportUnsupportedAsync(PipelineFixture f, string name, Action<string> write)
    {
        write(f.Src(name));
        f.Analyzer.After = (_, _, _) => Task.FromResult(Unreadable);
        try
        {
            var o = await f.Import(f.Src(name));
            Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
            Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={o.FileId} AND decode_state='unsupported' AND phash IS NULL"));
            return o.FileId!.Value;
        }
        finally
        {
            f.Analyzer.After = null;
        }
    }

    private static Task<long> UnsupportedPngAsync(PipelineFixture f, string name, int seed, int w = 64, int h = 48) =>
        ImportUnsupportedAsync(f, name, p =>
        {
            using var img = PipelineFixture.Photoish(w, h, seed);
            img.WriteToFile(p);
        });

    private static async Task<long> ImportAsync(PipelineFixture f, string name)
    {
        var o = await f.Import(f.Src(name));
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        return o.FileId!.Value;
    }

    /// <summary>An analyzer that can read more than the fixture's (which imported the files): its calls are the re-analysis'.</summary>
    private static HookedAnalyzer Fresh(PipelineFixture f, IVideoProbe? video = null, FfmpegImageDecoder? fallback = null, IDecodeMarker? marker = null) =>
        new(new MediaAnalyzer(new DecodeMemoryGate(), marker ?? new QuarantineMarkers(f.Session.Layout, f.Session.Files), video, fallback));

    private static Task<int> RunAsync(PipelineFixture f, IMediaAnalyzer analyzer, Func<CancellationToken, Task>? betweenFiles = null,
        CancellationToken? ct = null) =>
        new Reanalysis(f.Session, analyzer, f.NearMatch).RunAsync(betweenFiles ?? (_ => Task.CompletedTask), ct ?? Ct);

    private static string? Setting(PipelineFixture f, string key)
    {
        using var c = f.Session.Db.OpenReader();
        return c.Cmd("SELECT value FROM settings WHERE key=$k").P("$k", key).RunScalar() as string;
    }

    private static Task SetDueAsync(PipelineFixture f) =>
        f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            SettingsRepository.Put(c, tx, SettingsRepository.ReanalysisDueKey, "1");
            return 0;
        }, Ct);

    private static Hash256 Sha(string path)
    {
        using var s = File.OpenRead(path);
        return Hash256.FromBytes(SHA256.HashData(s));
    }

    private static FileRow Row(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return FilesRepository.GetById(c, null, id)!;
    }

    private static string StateOf(PipelineFixture f, long id)
    {
        using var c = f.Session.Db.OpenReader();
        return (string)c.Cmd("SELECT decode_state FROM files WHERE id=$id").P("$id", id).RunScalar()!;
    }

    private static async Task<byte[]> FramePngAsync(int seed)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ts-frame-{Guid.NewGuid():N}.png");
        using (var img = PipelineFixture.Photoish(64, 48, seed)) img.WriteToFile(path);
        var png = await File.ReadAllBytesAsync(path, Ct);
        File.Delete(path);
        return png;
    }

    [Fact]
    public async Task Analyses_unsupported_files_when_capability_changes()
    {
        await using var f = await PipelineFixture.CreateAsync();   // no video probe: videos are stored unsupported
        var png = await UnsupportedPngAsync(f, "a.png", 1);
        var trashed = await UnsupportedPngAsync(f, "t.png", 2);
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "video", "tiny.mp4"), f.Src("clip.mp4"));
        var video = await ImportAsync(f, "clip.mp4");
        Assert.Equal("unsupported", StateOf(f, video));
        var analyzer = Fresh(f, video: new FakeVideoProbe(TinyInfo, await FramePngAsync(5)));
        Assert.Null(Setting(f, Reanalysis.CapabilityKey));

        Assert.Equal(3, await RunAsync(f, analyzer));

        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={png} AND decode_state='ok' AND width=64 AND height=48 AND frame_count=1
               AND pixel_hash IS NOT NULL AND pixel_hash_decoder LIKE 'libvips/%/pngload%' AND phash IS NOT NULL AND status='inbox'
            """));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={trashed} AND decode_state='ok' AND phash IS NOT NULL AND status='trashed'"));
        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={video} AND decode_state='ok' AND width=64 AND height=48 AND duration_ms=1000
               AND frame_count=10 AND has_audio=1 AND phash IS NOT NULL AND pixel_hash IS NULL
            """));
        Assert.Equal(3, analyzer.Calls);
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Bmp_stored_without_the_fallback_reads_once_the_fallback_works()
    {
        var fallback = new FfmpegImageDecoder(TestFfmpeg.Require(7, 1), new ProcessRunner());
        await using var f = await PipelineFixture.CreateAsync();   // no fallback, as M1a
        File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", "sample.bmp"), f.Src("a.bmp"));
        var bmp = await ImportAsync(f, "a.bmp");
        Assert.Equal("unsupported", StateOf(f, bmp));

        Assert.Equal(1, await RunAsync(f, Fresh(f, fallback: fallback)));

        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={bmp} AND decode_state='ok' AND width=16 AND height=16
               AND pixel_hash_decoder LIKE 'ffmpeg/%/bmp' AND phash IS NOT NULL
            """));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND file_id={bmp} AND status='in_library'"));
        Assert.NotNull(f.Session.Thumbs.Get(bmp, ThumbKind.T256));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Same_capability_does_nothing()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await UnsupportedPngAsync(f, "a.png", 1);
        var analyzer = Fresh(f);
        Assert.Equal(1, await RunAsync(f, analyzer));
        var later = await UnsupportedPngAsync(f, "b.png", 2);

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(1, analyzer.Calls);
        Assert.Equal("unsupported", StateOf(f, later));

        analyzer.CapabilityOverride = analyzer.Capability + "|more";   // e.g. a new ffmpeg build
        Assert.Equal(1, await RunAsync(f, analyzer));
        Assert.Equal("ok", StateOf(f, later));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
    }

    [Fact]
    public async Task Still_unreadable_stays_unsupported()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using (var img = PipelineFixture.Photoish(64, 48, 1)) img.WriteToFile(f.Src("cut.png"));
        var bytes = await File.ReadAllBytesAsync(f.Src("cut.png"), Ct);
        await File.WriteAllBytesAsync(f.Src("cut.png"), bytes[..100], Ct);
        var garbage = await ImportAsync(f, "cut.png");
        await File.WriteAllTextAsync(f.Src("notes.txt"), "no picture here", Ct);
        var text = await ImportAsync(f, "notes.txt");
        var analyzer = Fresh(f);

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(1, analyzer.Calls);   // the text file has no media kind: nothing can read it
        Assert.Equal(2, f.Count($"""
            SELECT count(*) FROM files WHERE id IN ({garbage}, {text}) AND decode_state='unsupported' AND width IS NULL
               AND phash IS NULL AND pixel_hash IS NULL AND pixel_hash_decoder IS NULL
            """));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));   // a full pass all the same
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Quarantined_files_are_skipped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        await f.Session.Db.Writer.RunAsync((c, tx) => c.Cmd("UPDATE files SET decode_state='quarantined' WHERE id=$id", tx).P("$id", id).RunNonQuery(), Ct);
        var analyzer = Fresh(f);

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(0, analyzer.Calls);
        Assert.Equal("quarantined", StateOf(f, id));
    }

    [Fact]
    public async Task Missing_file_is_skipped()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var gone = await UnsupportedPngAsync(f, "a.png", 1);
        var there = await UnsupportedPngAsync(f, "b.png", 2);
        File.Delete(f.Session.Layout.StoredPath(Sha(f.Src("a.png")), "png"));
        var analyzer = Fresh(f);

        Assert.Equal(1, await RunAsync(f, analyzer));

        Assert.Equal(1, analyzer.Calls);
        Assert.Equal(("unsupported", "ok"), (StateOf(f, gone), StateOf(f, there)));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));   // the library check reports it, a retry would not help
    }

    [Fact]
    public async Task Writes_pixel_row_unless_held_and_phash()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(64, 48, 3);
        img.WriteToFile(f.Src("holder.png"));
        var holder = await ImportAsync(f, "holder.png");
        // The same pixels in other bytes: stored as a file of its own while it could not be read.
        var twin = await ImportUnsupportedAsync(f, "twin.png", p => img.WriteToFile(p, new VOption { { "compression", 0 } }));
        var lone = await UnsupportedPngAsync(f, "lone.png", 4);
        var px = Row(f, holder).PixelHash!.Value;

        Assert.Equal(2, await RunAsync(f, Fresh(f)));

        Assert.Equal(px, Row(f, twin).PixelHash);   // identical pixels are not merged after the fact...
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes WHERE algo='pixel' AND file_id={holder} AND status='in_library'"));   // ...and the holder keeps its row
        Assert.Equal(0, f.Count($"SELECT count(*) FROM known_hashes WHERE file_id={twin} AND algo='pixel'"));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM known_hashes k JOIN files f ON f.pixel_hash=k.hash WHERE k.algo='pixel' AND k.file_id={lone} AND f.id={lone} AND k.status='in_library'"));
        foreach (var id in new[] { twin, lone })
        {
            Assert.Equal(1, f.Count($"""
                SELECT count(*) FROM known_hashes k JOIN files f ON f.sha256=k.hash
                 WHERE k.algo='sha256' AND k.status='in_library' AND k.file_id={id} AND f.id={id} AND k.phash IS NOT NULL AND k.phash=f.phash
                """));
        }

        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Writes_t256()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "wide.png", 5, 600, 300);
        Assert.Null(f.Session.Thumbs.Get(id, ThumbKind.T256));

        Assert.Equal(1, await RunAsync(f, Fresh(f)));

        var row = f.Session.Thumbs.Get(id, ThumbKind.T256);
        Assert.NotNull(row);
        Assert.Equal((256, 128), (row.Width, row.Height));
        Assert.Equal(ThumbSpec.SourceKey(Sha(f.Src("wide.png")), null), row.SourceKey);
    }

    [Fact]
    public async Task Adds_phash_to_near_match_index()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        var index = await f.NearMatch.GetAsync();   // loaded before the pass, so the pass must add to it
        Assert.Equal(0, index.Count);

        Assert.Equal(1, await RunAsync(f, Fresh(f)));

        var ph = Row(f, id).PHash!.Value;
        Assert.Equal(new PHashRef(id, null), index.FindNearest(ph, 0)?.Ref);
    }

    [Fact]
    public async Task Never_holds_in_import_review()
    {
        await using var f = await PipelineFixture.CreateAsync();
        using var img = PipelineFixture.Photoish(400, 300, 4);
        img.WriteToFile(f.Src("orig.png"));
        var orig = await ImportAsync(f, "orig.png");
        // A near twin of a stored file: an import would hold it; once stored, the re-analysis never does.
        var small = await ImportUnsupportedAsync(f, "small.jpg", p =>
        {
            using var half = img.Resize(0.5);
            half.Jpegsave(p, q: 75);
        });

        Assert.Equal(1, await RunAsync(f, Fresh(f)));

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={small} AND decode_state='ok' AND status='inbox' AND phash IS NOT NULL"));
        // The pair is near enough that an import would have held it.
        Assert.InRange(BitOperations.PopCount(Row(f, orig).PHash!.Value ^ Row(f, small).PHash!.Value), 0, f.Session.Settings.NearMatchDistance);
        Assert.Equal(0, f.Count("SELECT count(*) FROM import_review"));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Cancelled_pass_is_redone()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var ids = new[] { await UnsupportedPngAsync(f, "a.png", 1), await UnsupportedPngAsync(f, "b.png", 2), await UnsupportedPngAsync(f, "c.png", 3) };
        await SetDueAsync(f);
        var analyzer = Fresh(f);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var between = 0;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(f, analyzer, ct =>
        {
            if (++between == 2) cts.Cancel();   // after the first file
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cts.Token));

        Assert.Equal(["ok", "unsupported", "unsupported"], ids.Select(id => StateOf(f, id)));
        Assert.Null(Setting(f, Reanalysis.CapabilityKey));
        Assert.NotNull(Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(2, await RunAsync(f, analyzer));

        Assert.All(ids, id => Assert.Equal("ok", StateOf(f, id)));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task Concurrent_trash_wins()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        var analyzer = Fresh(f);
        analyzer.After = async (_, a, _) =>
        {
            analyzer.After = null;
            await trash.TrashAsync(id);   // while the pass analyses the stored copy
            return a;
        };

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='trashed' AND decode_state='unsupported' AND phash IS NULL"));
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));   // looked at again next time
        f.AssertConsistent();

        Assert.Equal(1, await RunAsync(f, analyzer));   // from .trash this time

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='trashed' AND decode_state='ok' AND phash IS NOT NULL"));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Concurrent_purge_wins()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        await trash.TrashAsync(id);
        var analyzer = Fresh(f);
        analyzer.After = async (_, a, _) =>
        {
            f.Clock.NowMs += 400L * 24 * 3600 * 1000;
            Assert.Equal(1, await trash.PurgeAsync(Ct));
            return a;
        };

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(0, f.Count("SELECT count(*) FROM files"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
        Assert.Null(f.Session.Thumbs.Get(id, ThumbKind.T256));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task Awaits_between_files()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await UnsupportedPngAsync(f, "a.png", 1);
        await UnsupportedPngAsync(f, "b.png", 2);
        var events = new List<string>();
        var analyzer = Fresh(f);
        analyzer.After = (_, a, _) =>
        {
            events.Add("analyse");
            return Task.FromResult(a);
        };

        Assert.Equal(2, await RunAsync(f, analyzer, async ct =>
        {
            events.Add("between");
            // Nothing of the library is held meanwhile: a files-root move could get in here.
            using var move = await f.Session.Maintenance.EnterExclusiveAsync(ct).WaitAsync(TimeSpan.FromSeconds(10), ct);
        }));

        Assert.Equal(["between", "analyse", "between", "analyse"], events);
    }

    [Fact]
    public async Task Runs_when_reanalysis_is_due_and_clears_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var analyzer = Fresh(f);
        Assert.Equal(0, await RunAsync(f, analyzer));   // stores the capability
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        await SetDueAsync(f);   // as an import does when no SVG render slot was free

        Assert.Equal(1, await RunAsync(f, analyzer));

        Assert.Equal("ok", StateOf(f, id));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task Svg_the_import_found_busy_is_rendered_by_the_next_pass()
    {
        await using var f = await PipelineFixture.CreateAsync();
        Assert.Equal(0, await RunAsync(f, f.Analyzer));   // the capability is stored: only the due flag starts the next pass
        await File.WriteAllTextAsync(f.Src("logo.svg"),
            """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="10"><rect width="10" height="10" fill="red"/></svg>""", Ct);
        f.Analyzer.After = (_, _, _) => Task.FromResult(Unreadable with { Busy = true });   // no SVG render slot free
        var id = await ImportAsync(f, "logo.svg");
        f.Analyzer.After = null;
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(1, await RunAsync(f, f.Analyzer));

        Assert.Equal(1, f.Count($"""
            SELECT count(*) FROM files WHERE id={id} AND decode_state='ok' AND width=20 AND height=10 AND phash IS NOT NULL
               AND pixel_hash IS NULL
            """));
        Assert.NotNull(f.Session.Thumbs.Get(id, ThumbKind.T256));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Busy_again_leaves_reanalysis_due()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        var analyzer = Fresh(f);
        analyzer.After = (_, _, _) => Task.FromResult(Unreadable with { Busy = true });

        Assert.Equal(0, await RunAsync(f, analyzer));   // the capability changed (none was stored), and the file found no slot

        Assert.Equal("unsupported", StateOf(f, id));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(0, await RunAsync(f, analyzer));   // due, and busy again
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));
        Assert.Equal(2, analyzer.Calls);

        analyzer.After = null;
        Assert.Equal(1, await RunAsync(f, analyzer));
        Assert.Equal("ok", StateOf(f, id));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task Due_flag_set_during_a_pass_survives_it()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await UnsupportedPngAsync(f, "a.png", 1);
        var analyzer = Fresh(f);
        await SetDueAsync(f);

        // An import finds no SVG render slot while the pass runs: its file may come after the pass' position.
        Assert.Equal(1, await RunAsync(f, analyzer, _ => SetDueAsync(f)));

        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task Uses_the_library_pixel_limit()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        await f.Session.SaveSettingsAsync(f.Session.Settings with { PixelLimit = 100 });

        Assert.Equal(1, await RunAsync(f, Fresh(f)));

        // Read (its size), but over the pixel limit: no pixel hash, no pHash, as on import.
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND decode_state='ok' AND width=64 AND pixel_hash IS NULL AND phash IS NULL"));
        Assert.Equal(0, f.Count("SELECT count(*) FROM known_hashes WHERE algo='pixel'"));
    }

    private sealed class RecordingMarker(IDecodeMarker inner) : IDecodeMarker
    {
        public List<string> Keys { get; } = [];

        public IDisposable Enter(string key)
        {
            lock (Keys) Keys.Add(key);
            return inner.Enter(key);
        }
    }

    [Fact]
    public async Task Decodes_inside_the_quarantine_marker_of_the_library_copy()
    {
        await using var f = await PipelineFixture.CreateAsync();
        await UnsupportedPngAsync(f, "a.png", 1);
        var trashed = await UnsupportedPngAsync(f, "t.png", 2);
        await new TrashService(f.Session, f.NearMatch).TrashAsync(trashed);
        var marker = new RecordingMarker(new QuarantineMarkers(f.Session.Layout, f.Session.Files));

        Assert.Equal(2, await RunAsync(f, Fresh(f, marker: marker)));

        // A crash leaves this key behind: the next start quarantines that file, and the pass skips it from then on.
        Assert.Contains(f.Session.Layout.StoredPath(Sha(f.Src("a.png")), "png"), marker.Keys);
        Assert.Contains(f.Session.Layout.TrashPath(Sha(f.Src("t.png")), "png"), marker.Keys);
        Assert.Empty(Directory.EnumerateFiles(f.Session.Layout.DecodingDir));
    }

    [Fact]
    public async Task A_failed_analysis_leaves_the_file_and_moves_on()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var broken = await UnsupportedPngAsync(f, "a.png", 1);
        var fine = await UnsupportedPngAsync(f, "b.png", 2);
        var analyzer = Fresh(f);
        analyzer.After = (_, _, _) =>
        {
            analyzer.After = null;
            throw new InvalidOperationException("decoder failed");
        };

        Assert.Equal(1, await RunAsync(f, analyzer));

        Assert.Equal(("unsupported", "ok"), (StateOf(f, broken), StateOf(f, fine)));
        Assert.Equal(analyzer.Capability, Setting(f, Reanalysis.CapabilityKey));
    }

    private sealed class CrashAt(string point) : ICrashPoints
    {
        public void Hit(string p)
        {
            if (p == point) throw new SimulatedCrashException(p);
        }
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

    private const string Logo = """<svg xmlns="http://www.w3.org/2000/svg" width="20" height="10"><rect width="10" height="10" fill="red"/></svg>""";

    [Fact]
    public async Task Busy_svg_held_for_review_is_rendered_after_import_anyway()
    {
        await using var f = await PipelineFixture.CreateAsync();
        Assert.Equal(0, await RunAsync(f, f.Analyzer));   // the capability is stored: only the due flag starts a pass
        await File.WriteAllTextAsync(f.Src("logo.svg"), Logo, Ct);
        await f.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, Sha(f.Src("logo.svg")).ToArray(), KnownHashStatus.Deleted, null, null, null, true), 1);
            return 0;
        }, Ct);
        f.Analyzer.After = (_, _, _) => Task.FromResult(Unreadable with { Busy = true });   // no SVG render slot free
        var held = await f.Import(f.Src("logo.svg"));
        f.Analyzer.After = null;
        Assert.Equal((ImportOutcomeKind.HeldForReview, "previously_deleted"), (held.Kind, held.Reason));

        await RunAsync(f, f.Analyzer);   // while it is held: there is no file to look at yet
        long reviewId;
        using (var c = f.Session.Db.OpenReader()) reviewId = Assert.Single(ImportReviewRepository.List(c)).Id;
        var o = await new ImportReviewActions(f.Session, f.NearMatch).ImportAnywayAsync(reviewId);
        Assert.Equal(ImportOutcomeKind.Imported, o.Kind);
        var id = o.FileId!.Value;
        Assert.Equal("unsupported", StateOf(f, id));
        Assert.NotNull(Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(1, await RunAsync(f, f.Analyzer));

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND decode_state='ok' AND width=20 AND height=10 AND phash IS NOT NULL"));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Busy_import_seen_before_its_move_into_the_store_is_retried()
    {
        await using var f = await PipelineFixture.CreateAsync();
        Assert.Equal(0, await RunAsync(f, f.Analyzer));   // the capability is stored: only the due flag starts a pass
        await File.WriteAllTextAsync(f.Src("logo.svg"), Logo, Ct);
        f.Analyzer.After = (_, _, _) => Task.FromResult(Unreadable with { Busy = true });   // no SVG render slot free
        var inMove = -1;
        // A pass between the import's commit and its move into the store: the row is there, the stored copy is not yet.
        f.Session.Crash = new HookAt(CrashPoint.ImportAfterCommit, () =>
        {
            f.Analyzer.After = null;
            inMove = RunAsync(f, f.Analyzer).GetAwaiter().GetResult();
        });
        var id = await ImportAsync(f, "logo.svg");
        f.Session.Crash = NoCrashPoints.Instance;
        Assert.Equal(0, inMove);
        Assert.Equal("unsupported", StateOf(f, id));
        Assert.NotNull(Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(1, await RunAsync(f, f.Analyzer));

        Assert.Equal("ok", StateOf(f, id));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Trash_caught_mid_move_is_retried()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);   // the row says trashed, the file is still in the store
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new TrashService(f.Session, f.NearMatch).TrashAsync(id));
        f.Session.Crash = NoCrashPoints.Instance;
        var analyzer = Fresh(f);

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal("unsupported", StateOf(f, id));
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));   // not reported missing: looked at again next time

        var sha = Sha(f.Src("a.png"));
        File.Move(f.Session.Layout.StoredPath(sha, "png"), f.Session.Layout.TrashPath(sha, "png"));   // the move finishes
        Assert.Equal(1, await RunAsync(f, analyzer));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='trashed' AND decode_state='ok'"));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }

    [Fact]
    public async Task A_failed_analysis_of_a_file_trashed_meanwhile_is_retried()
    {
        await using var f = await PipelineFixture.CreateAsync();
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        var trash = new TrashService(f.Session, f.NearMatch);
        var analyzer = Fresh(f);
        analyzer.After = async (_, _, _) =>
        {
            analyzer.After = null;
            await trash.TrashAsync(id);   // moved away while it was being read
            throw new IOException("the file went away");
        };

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));
        Assert.Equal(1, await RunAsync(f, analyzer));   // from .trash this time
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='trashed' AND decode_state='ok'"));
    }
    [Fact]
    public async Task Busy_svg_adopted_by_the_library_check_is_rendered_by_the_next_pass()
    {
        await using var f = await PipelineFixture.CreateAsync();
        Assert.Equal(0, await RunAsync(f, f.Analyzer));   // the capability is stored: only the due flag starts a pass
        await File.WriteAllTextAsync(f.Src("logo.svg"), Logo, Ct);
        var sha = Sha(f.Src("logo.svg"));
        var stored = f.Session.Layout.StoredPath(sha, "svg");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(f.Src("logo.svg"), stored);   // in the store with no row: the check adopts it
        f.Analyzer.After = (_, _, _) => Task.FromResult(Unreadable with { Busy = true });   // no SVG render slot free

        await new LibraryCheck(f.Session, f.Pipeline).CheckShardAsync((byte)(sha.A >> 56), Ct);

        f.Analyzer.After = null;
        var id = f.Count($"SELECT id FROM files WHERE sha256=x'{sha.ToHex()}'");
        Assert.Equal("unsupported", StateOf(f, id));
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));

        Assert.Equal(1, await RunAsync(f, f.Analyzer));

        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND decode_state='ok' AND width=20 AND height=10 AND phash IS NOT NULL"));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
        f.AssertConsistent();
    }

    [Fact]
    public async Task Trash_move_landing_between_the_place_checks_is_retried()
    {
        Action<string>? beforeExists = null;
        await using var f = await PipelineFixture.CreateAsync(files: new ExistsHookStore(p => beforeExists?.Invoke(p)));
        var id = await UnsupportedPngAsync(f, "a.png", 1);
        f.Session.Crash = new CrashAt(CrashPoint.TrashAfterDb);   // the row says trashed, the file is still in the store
        await Assert.ThrowsAsync<SimulatedCrashException>(() => new TrashService(f.Session, f.NearMatch).TrashAsync(id));
        f.Session.Crash = NoCrashPoints.Instance;
        var sha = Sha(f.Src("a.png"));
        var (stored, trashed) = (f.Session.Layout.StoredPath(sha, "png"), f.Session.Layout.TrashPath(sha, "png"));
        var moved = 0;
        // The trash's move lands after the pass has looked in .trash and before it looks in the store.
        beforeExists = p =>
        {
            if (p == stored && Interlocked.Exchange(ref moved, 1) == 0) File.Move(stored, trashed);
        };
        var analyzer = Fresh(f);

        Assert.Equal(0, await RunAsync(f, analyzer));

        Assert.Equal(1, moved);
        Assert.Equal("unsupported", StateOf(f, id));
        Assert.Equal("1", Setting(f, SettingsRepository.ReanalysisDueKey));   // not taken for missing: looked at again next time
        beforeExists = null;
        Assert.Equal(1, await RunAsync(f, analyzer));
        Assert.Equal(1, f.Count($"SELECT count(*) FROM files WHERE id={id} AND status='trashed' AND decode_state='ok'"));
        Assert.Null(Setting(f, SettingsRepository.ReanalysisDueKey));
    }
}
