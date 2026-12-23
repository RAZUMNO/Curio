using Microsoft.Data.Sqlite;
using Curio.Core.Jobs;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Data.Library;
using Curio.Data.Repositories;
using Curio.Data.Sql;
using Curio.Media.Files;

namespace Curio.Data.Tests;

public class RepositoriesTests
{
    internal static NewFile Sample(int seed, Hash256? pixel = null, ulong? phash = 0xF0F0UL) => new(
        new Hash256((ulong)seed, 1, 2, 3), new Md5Hash((ulong)seed, 9), "png", 1234, "image/png",
        64, 48, null, 1, null, phash, pixel, pixel is null ? null : "libvips/8.18.3/pngload", DecodeState.Ok, 1000, 3);

    private static Task<LibrarySession> NewSession(TempDir tmp) =>
        LibrarySession.CreateAsync(tmp.Path, new FakeClock(7), new FileStore());

    private static Task<T> Run<T>(LibrarySession s, Func<SqliteConnection, SqliteTransaction, T> work) =>
        s.Db.Writer.RunAsync(work, TestContext.Current.CancellationToken);

    // The Jobs panel looks often: it does not read an export's list of ids each time.
    [Fact]
    public async Task The_status_of_a_batch_comes_without_the_payload()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var jobs = new JobStore(s.Db, s.Clock);
        var id = await jobs.AddAsync("export", "a long payload", 1, 5);
        await jobs.SetStateAsync(id, JobState.Running);
        await jobs.SetStateAsync(id, JobState.Failed, error: "disk_full");

        var status = await jobs.FirstStatusOfBatchAsync(5);

        Assert.Equal(new JobRecord(id, "export", "", JobState.Failed, null, 1, 1, "disk_full", 5), status);
        Assert.Null(await jobs.FirstStatusOfBatchAsync(6));
    }

    [Fact]
    public async Task Upsert_sets_status_changed_at_only_when_status_changes()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var h = new byte[32];
        h[0] = 9;
        KnownHash Row(KnownHashStatus st) => new(HashAlgo.Sha256, h, st, null, null, null, false);
        long? ChangedAt()
        {
            using var c = s.Db.OpenReader();
            return c.Cmd("SELECT status_changed_at FROM known_hashes WHERE algo='sha256' AND hash=$h").P("$h", h).RunScalar() is long v ? v : null;
        }

        await Run(s, (c, tx) => { KnownHashesRepository.Upsert(c, tx, Row(KnownHashStatus.InLibrary), 100); return 0; });
        Assert.Equal(100L, ChangedAt());                                   // insert
        await Run(s, (c, tx) => { KnownHashesRepository.Upsert(c, tx, Row(KnownHashStatus.InLibrary), 200); return 0; });
        Assert.Equal(100L, ChangedAt());                                   // same status: the old time stays
        await Run(s, (c, tx) => { KnownHashesRepository.Upsert(c, tx, Row(KnownHashStatus.Deleted), 300); return 0; });
        Assert.Equal(300L, ChangedAt());                                   // new status
        await Run(s, (c, tx) => { KnownHashesRepository.UpsertUnlessHeld(c, tx, Row(KnownHashStatus.Deleted), 400); return 0; });
        Assert.Equal(300L, ChangedAt());                                   // same status through the other upsert
        await Run(s, (c, tx) => { KnownHashesRepository.UpsertUnlessHeld(c, tx, Row(KnownHashStatus.Ignored), 500); return 0; });
        Assert.Equal(500L, ChangedAt());

        // A row written before 0002 (no time) that keeps its status keeps "unknown".
        await Run(s, (c, tx) => c.Cmd("UPDATE known_hashes SET status_changed_at = NULL", tx).RunNonQuery());
        await Run(s, (c, tx) => { KnownHashesRepository.Upsert(c, tx, Row(KnownHashStatus.Ignored), 600); return 0; });
        Assert.Null(ChangedAt());
    }

    [Fact]
    public async Task Set_thumb_time_and_reset()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(1), 7));
        (long? Time, long Modified) Read()
        {
            using var c = s.Db.OpenReader();
            var time = FilesRepository.GetThumbSource(c, null, id)!.ThumbTimeMs;
            return (time, (long)c.Cmd("SELECT modified_at FROM files WHERE id=$id").P("$id", id).RunScalar()!);
        }

        await FilesRepository.SetThumbTimeAsync(s.Db, id, 4200, 100);
        Assert.Equal((4200L, 100L), Read());
        await FilesRepository.SetThumbTimeAsync(s.Db, id, 0, 150);
        Assert.Equal((0L, 150L), Read());                       // the first frame, chosen, is not "automatic"
        await FilesRepository.SetThumbTimeAsync(s.Db, id, null, 200);
        Assert.Equal(((long?)null, 200L), Read());
    }

    [Fact]
    public async Task Files_round_trip_and_unique_sha()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var f = Sample(1, new Hash256(5, 5, 5, 5)) with { DurationMs = 4321, FrameCount = 17, HasAudio = true };
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, f, 7));
        using var r = s.Db.OpenReader();
        var row = FilesRepository.GetBySha(r, null, f.Sha256)!;
        Assert.Equal(id, row.Id);
        Assert.Equal(f.Sha256, row.Sha256);
        Assert.Equal("png", row.Ext);
        Assert.Equal(1234L, row.Size);
        Assert.Equal(1000L, row.DiskMtime);
        Assert.Equal(f.PixelHash, row.PixelHash);
        Assert.Equal("libvips/8.18.3/pngload", row.PixelHashDecoder);
        Assert.Equal(0xF0F0UL, row.PHash);
        Assert.Equal("inbox", row.Status);
        Assert.Null(row.RestoreStatus);
        Assert.Null(row.TrashedAt);
        Assert.Equal(3L, (long)r.Cmd("SELECT motw_zone FROM files WHERE id=$i").P("$i", id).RunScalar()!);
        Assert.Equal("ok", (string)r.Cmd("SELECT decode_state FROM files WHERE id=$i").P("$i", id).RunScalar()!);
        using (var cmd = r.Cmd("SELECT md5, mime, width, height, duration_ms, frame_count, has_audio FROM files WHERE id=$i").P("$i", id))
        using (var rd = cmd.ExecuteReader())
        {
            Assert.True(rd.Read());
            Assert.Equal(f.Md5.ToArray(), (byte[])rd.GetValue(0));
            Assert.Equal("image/png", rd.GetString(1));
            Assert.Equal(64L, rd.GetInt64(2));
            Assert.Equal(48L, rd.GetInt64(3));
            Assert.Equal(4321L, rd.GetInt64(4));
            Assert.Equal(17L, rd.GetInt64(5));
            Assert.Equal(1L, rd.GetInt64(6));
        }

        var e = await Assert.ThrowsAsync<SqliteException>(() => Run(s, (c, tx) => FilesRepository.Insert(c, tx, f, 8)));
        Assert.Equal(19, e.SqliteErrorCode);
    }

    [Fact]
    public async Task Nullable_columns_stay_null()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var f = Sample(3, null, null) with { Width = null, Height = null, FrameCount = null, MotwZone = null };
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, f, 7));
        using var r = s.Db.OpenReader();
        var row = FilesRepository.GetById(r, null, id)!;
        Assert.Null(row.PixelHash);
        Assert.Null(row.PixelHashDecoder);
        Assert.Null(row.PHash);
        Assert.Null(row.RestoreStatus);
        Assert.Null(row.TrashedAt);
        using var cmd = r.Cmd("SELECT width, height, duration_ms, frame_count, has_audio, motw_zone FROM files WHERE id=$i").P("$i", id);
        using var rd = cmd.ExecuteReader();
        Assert.True(rd.Read());
        for (var i = 0; i < 6; i++) Assert.True(rd.IsDBNull(i), $"column {i}");
        Assert.Null(FilesRepository.GetById(r, null, id + 100));
    }

    [Fact]
    public async Task HasAudio_and_other_optional_values_round_trip_through_review()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var a = Sample(4, new Hash256(1, 1, 1, 1)) with { HasAudio = true, DurationMs = 5000, FrameCount = 12, DecodeState = DecodeState.Unsupported, MotwZone = 3 };
        var b = Sample(5, null, null) with { HasAudio = false, Width = null, Height = null, FrameCount = null, MotwZone = null };
        var match = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(99), 1));
        var ida = await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "near_match", "a", a, "a.png", "C:\\x\\a.png", match, null, 4), 1));
        var idb = await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "previously_deleted", "b", b, "b.png", null, null, new byte[32], null), 1));
        using var r = s.Db.OpenReader();
        var ga = ImportReviewRepository.Get(r, null, ida)!;
        // DiskMtime is not stored for a held item (documented): 0. Zone and decode state round-trip.
        Assert.Equal(a with { DiskMtime = 0 }, ga.File);
        Assert.Equal(3, ga.File.MotwZone);
        Assert.Equal(DecodeState.Unsupported, ga.File.DecodeState);
        Assert.Equal("C:\\x\\a.png", ga.SourcePath);
        Assert.Equal(4, ga.Distance);
        Assert.Equal(match, ga.MatchFileId);
        var gb = ImportReviewRepository.Get(r, null, idb)!;
        Assert.Equal(b with { DiskMtime = 0 }, gb.File);
        Assert.Null(gb.File.MotwZone);
        Assert.Equal(DecodeState.Ok, gb.File.DecodeState);
        Assert.Null(gb.SourcePath);
        Assert.Null(gb.Distance);
        Assert.Null(gb.MatchFileId);
        Assert.Equal(new byte[32], gb.MatchHash);
        Assert.Equal(["a", "b"], ImportReviewRepository.StagedNames(r).Order());
        Assert.Equal(2, ImportReviewRepository.List(r).Count);
        await Run(s, (c, tx) => { ImportReviewRepository.Delete(c, tx, ida); return 0; });
        Assert.Null(ImportReviewRepository.Get(r, null, ida));
    }

    [Fact]
    public async Task A_deleted_review_id_is_never_given_to_a_newer_item()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var first = await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "in_trash", "a", Sample(1), "a.png", null, null, null, null), 1));
        await Run(s, (c, tx) => { ImportReviewRepository.Delete(c, tx, first); return 0; });   // the highest id ends (Discard, Skip, ...)

        var second = await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "in_trash", "b", Sample(2), "b.png", null, null, null, null), 1));

        // A review action still holding the old id must find its item gone, never act on the newer one.
        Assert.True(second > first, $"review id {first} was given again");
        using var r = s.Db.OpenReader();
        Assert.Null(ImportReviewRepository.Get(r, null, first));
    }

    [Fact]
    public async Task Phash_with_top_bit_set_round_trips_exactly()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        const ulong top = 0xFD708CF959025C63UL;
        var f = Sample(6, null, top);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, f, 7));
        var h = new byte[32]; h[0] = 7;
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.Deleted, null, null, top, false), 7);
            return 0;
        });
        var rid = await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx,
            new ReviewItem(0, "near_match", "t", Sample(8, null, top), "t.png", null, null, null, null), 7));
        using var r = s.Db.OpenReader();
        Assert.Equal(top, FilesRepository.GetById(r, null, id)!.PHash);
        Assert.Equal((long)unchecked((long)top), (long)r.Cmd("SELECT phash FROM files WHERE id=$i").P("$i", id).RunScalar()!);
        Assert.True((long)r.Cmd("SELECT phash FROM files WHERE id=$i").P("$i", id).RunScalar()! < 0);
        Assert.Equal(top, KnownHashesRepository.Get(r, null, HashAlgo.Sha256, h)!.PHash);
        Assert.Equal(top, ImportReviewRepository.Get(r, null, rid)!.File.PHash);
        Assert.All(KnownHashesRepository.LoadPHashes(r).ToList(), e => Assert.Equal(top, e.PHash));
    }

    [Fact]
    public async Task ListShard_returns_only_the_shard_including_the_last_one()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        // Hash256.A is the big-endian first 8 bytes, so the top byte of A is the first byte of the hash.
        static Hash256 H(byte first, ulong low) => new((ulong)first << 56, 0, 0, low);
        await Run(s, (c, tx) =>
        {
            foreach (var (first, low) in new (byte, ulong)[] { (0x00, 1), (0x00, 2), (0x01, 3), (0xFE, 4), (0xFF, 5), (0xFF, 6) })
                FilesRepository.Insert(c, tx, Sample(1) with { Sha256 = H(first, low), Md5 = new Md5Hash(low, low) }, 7);
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Equal(2, FilesRepository.ListShard(r, null, 0x00).Count);
        Assert.Single(FilesRepository.ListShard(r, null, 0x01));
        Assert.Empty(FilesRepository.ListShard(r, null, 0x02));
        Assert.Single(FilesRepository.ListShard(r, null, 0xFE));
        Assert.Equal(2, FilesRepository.ListShard(r, null, 0xFF).Count);
    }

    [Fact]
    public async Task Status_and_mtime_updates_apply_and_restore_nulls()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(10), 7));
        await Run(s, (c, tx) =>
        {
            FilesRepository.SetStatus(c, tx, id, "trashed", "inbox", 500, 9);
            FilesRepository.UpdateDiskMtime(c, tx, id, 4242);
            return 0;
        });
        using var r = s.Db.OpenReader();
        var row = FilesRepository.GetById(r, null, id)!;
        Assert.Equal(("trashed", "inbox", 500L, 4242L), (row.Status, row.RestoreStatus, row.TrashedAt, row.DiskMtime));
        Assert.Equal(9L, (long)r.Cmd("SELECT modified_at FROM files WHERE id=$i").P("$i", id).RunScalar()!);
        await Run(s, (c, tx) => { FilesRepository.SetStatus(c, tx, id, "archived", null, null, 10); return 0; });
        row = FilesRepository.GetById(r, null, id)!;
        Assert.Equal("archived", row.Status);
        Assert.Null(row.RestoreStatus);
        Assert.Null(row.TrashedAt);
    }

    [Fact]
    public async Task Repositories_share_one_writer_transaction_and_roll_back_together()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run<int>(s, (c, tx) =>
        {
            var id = FilesRepository.Insert(c, tx, Sample(11), 7);
            FileNamesRepository.Add(c, tx, id, "x.png", "import", 7);
            throw new InvalidOperationException("boom");
        }));
        using var r = s.Db.OpenReader();
        Assert.Equal(0L, (long)r.Cmd("SELECT count(*) FROM files").RunScalar()!);
        Assert.Equal(0L, (long)r.Cmd("SELECT count(*) FROM file_names").RunScalar()!);
    }

    [Fact]
    public async Task Names_are_deduplicated_capped_and_searchable()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(2), 7));
        await Run(s, (c, tx) =>
        {
            FileNamesRepository.Add(c, tx, id, "東京タワーの夜景.jpg", "import", 7);
            FileNamesRepository.Add(c, tx, id, "東京タワーの夜景.jpg", "import", 8);
            FileNamesRepository.Add(c, tx, id, new string('a', 2000), "import", 9);
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Equal(2L, (long)r.Cmd("SELECT count(*) FROM file_names").RunScalar()!);
        Assert.Equal(1024L, (long)r.Cmd("SELECT max(length(name)) FROM file_names").RunScalar()!);
        Assert.Equal(1L, (long)r.Cmd("SELECT count(*) FROM file_names_fts WHERE file_names_fts MATCH '\"タワー\"'").RunScalar()!);
        Assert.Equal(7L, (long)r.Cmd("SELECT first_seen FROM file_names WHERE name LIKE '東京%'").RunScalar()!);
    }

    [Fact]
    public void Name_truncation_never_splits_a_surrogate_pair()
    {
        var astral = "\U0001F600"; // two UTF-16 chars
        var splitAtEnd = new string('a', 1023) + astral + "tail"; // high surrogate is char 1024
        var t = FileNamesRepository.Truncate(splitAtEnd);
        Assert.Equal(1023, t.Length);
        Assert.False(char.IsHighSurrogate(t[^1]));

        var fits = new string('a', 1022) + astral + "tail"; // pair occupies chars 1023-1024
        Assert.Equal(1024, FileNamesRepository.Truncate(fits).Length);
        Assert.EndsWith(astral, FileNamesRepository.Truncate(fits), StringComparison.Ordinal);

        Assert.Equal("short", FileNamesRepository.Truncate("short"));
        Assert.Equal(1024, FileNamesRepository.Truncate(new string('b', 1024)).Length);
    }

    [Fact]
    public async Task Same_name_from_another_source_is_a_separate_row()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(12), 7));
        await Run(s, (c, tx) =>
        {
            FileNamesRepository.Add(c, tx, id, "n.png", "import", 7);
            FileNamesRepository.Add(c, tx, id, "n.png", "download", 7);
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Equal(2L, (long)r.Cmd("SELECT count(*) FROM file_names").RunScalar()!);
    }

    [Fact]
    public async Task Known_hash_upsert_keeps_first_seen_and_phash_load_filters()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var h = new byte[32]; h[0] = 1;
        var g = new byte[32]; g[0] = 2;
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.InLibrary, null, null, 5UL, false), 100);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.Deleted, null, null, 5UL, true), 200);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, g, KnownHashStatus.Ignored, null, null, 6UL, false), 300);
            return 0;
        });
        var held = Sample(9);                                     // a newcomer waiting in Import review
        await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx,
            new ReviewItem(0, "near_match", "held.png", held, "held.png", null, null, h, 3), 400));
        using var r = s.Db.OpenReader();
        var k = KnownHashesRepository.Get(r, null, HashAlgo.Sha256, h)!;
        Assert.Equal(KnownHashStatus.Deleted, k.Status);
        Assert.True(k.DoNotReimport);
        Assert.Equal(100L, (long)r.Cmd("SELECT first_seen FROM known_hashes WHERE hash=$h").P("$h", h).RunScalar()!);
        var loaded = KnownHashesRepository.LoadPHashes(r).ToList();
        Assert.Equal(3, loaded.Count);
        Assert.Contains(loaded, e => e.PHash == 5UL && e.Ref == new PHashRef(null, Hash256.FromBytes(h)));
        Assert.Contains(loaded, e => e.PHash == 6UL && e.Ref == new PHashRef(null, Hash256.FromBytes(g)));   // skipped files stay in the scan
        Assert.Contains(loaded, e => e.PHash == 0xF0F0UL && e.Ref == new PHashRef(null, held.Sha256));
        Assert.Equal("held.png", ImportReviewRepository.HeldStagedName(r, null, held.Sha256.ToArray()));
        Assert.Null(ImportReviewRepository.HeldStagedName(r, null, g));
    }

    [Fact]
    public async Task LoadPHashes_emits_library_files_as_file_entries_and_feeds_HammingIndex()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        byte[] B(byte b) { var x = new byte[32]; x[0] = b; return x; }
        var fileId = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(20, null, 0xAAUL), 7));
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(1), KnownHashStatus.InLibrary, fileId, null, 0xAAUL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(2), KnownHashStatus.Deleted, null, null, 0xBBUL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(3), KnownHashStatus.Replaced, null, null, 0xCCUL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(4), KnownHashStatus.SamePixels, null, null, 0xDDUL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(5), KnownHashStatus.Ignored, null, null, 0xEEUL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, B(6)[..16], KnownHashStatus.InLibrary, fileId, null, 0x11UL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, B(7), KnownHashStatus.Deleted, null, null, 0x22UL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, B(8), KnownHashStatus.Deleted, null, null, null, false), 1);
            return 0;
        });
        await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx,
            new ReviewItem(0, "near_match", "no-phash", Sample(30, null, null), "x.png", null, null, null, null), 1));
        using var r = s.Db.OpenReader();
        var loaded = KnownHashesRepository.LoadPHashes(r).ToList();
        Assert.Equal(3, loaded.Count);
        Assert.Contains(loaded, e => e.PHash == 0xAAUL && e.Ref == new PHashRef(fileId, null));
        Assert.Contains(loaded, e => e.PHash == 0xBBUL && e.Ref == new PHashRef(null, Hash256.FromBytes(B(2))));
        Assert.Contains(loaded, e => e.PHash == 0xEEUL && e.Ref == new PHashRef(null, Hash256.FromBytes(B(5))));

        using var index = new HammingIndex();
        index.Load(KnownHashesRepository.LoadPHashes(r));
        Assert.Equal(3, index.Count);
    }

    [Fact]
    public async Task Upsert_keeps_existing_phash_when_new_one_is_null()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var h = new byte[32]; h[0] = 9;
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.InLibrary, null, null, 77UL, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, h, KnownHashStatus.Deleted, null, null, null, false), 2);
            return 0;
        });
        using var r = s.Db.OpenReader();
        var k = KnownHashesRepository.Get(r, null, HashAlgo.Sha256, h)!;
        Assert.Equal(77UL, k.PHash);
        Assert.Null(k.FileId);
        Assert.Null(k.ReplacedByFileId);
        Assert.Null(KnownHashesRepository.Get(r, null, HashAlgo.Md5, new byte[16]));
    }

    [Fact]
    public async Task Upsert_unless_held_never_takes_a_hash_from_a_live_holder()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        byte[] B(byte b) { var x = new byte[32]; x[0] = b; return x; }
        var holder = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(40), 7));
        var newcomer = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, Sample(41), 7));
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, B(1), KnownHashStatus.InLibrary, holder, null, null, false), 1);   // a live holder
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, B(2), KnownHashStatus.Deleted, null, null, null, true), 2);         // a remembered deletion
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Pixel, B(3), KnownHashStatus.InLibrary, null, null, null, false), 3);      // its file row is gone
            for (byte b = 1; b <= 4; b++)
                KnownHashesRepository.UpsertUnlessHeld(c, tx, new KnownHash(HashAlgo.Pixel, B(b), KnownHashStatus.InLibrary, newcomer, null, null, false), 50);
            return 0;
        });

        using var r = s.Db.OpenReader();
        using var cmd = r.Cmd("SELECT status, file_id, do_not_reimport, first_seen FROM known_hashes WHERE algo='pixel' ORDER BY hash");
        using var rows = cmd.ExecuteReader();
        var got = new List<(string, long, long, long)>();
        while (rows.Read()) got.Add((rows.GetString(0), rows.GetInt64(1), rows.GetInt64(2), rows.GetInt64(3)));
        Assert.Equal(
        [
            ("in_library", holder, 0L, 1L),     // left on its holder
            ("in_library", newcomer, 0L, 2L),   // taken over, first_seen kept
            ("in_library", newcomer, 0L, 3L),
            ("in_library", newcomer, 0L, 50L),  // inserted
        ], got);
    }

    [Fact]
    public async Task UpsertMd5_keeps_a_row_recorded_for_other_bytes()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var first = Sample(50);
        var second = Sample(51) with { Md5 = first.Md5 };   // other bytes forced to the same MD5: no real collision needed
        byte[] md5 = first.Md5.ToArray(), deleted = new Md5Hash(52, 9).ToArray();
        var (id1, id2) = await Run(s, (c, tx) => (FilesRepository.Insert(c, tx, first, 7), FilesRepository.Insert(c, tx, second, 7)));
        var written = await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, md5, KnownHashStatus.InLibrary, id1, null, null, false), 1);
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Md5, deleted, KnownHashStatus.Deleted, null, null, null, true), 2);
            return (KnownHashesRepository.UpsertMd5(c, tx, new KnownHash(HashAlgo.Md5, md5, KnownHashStatus.InLibrary, id2, null, null, false), second.Sha256, 3),
                KnownHashesRepository.UpsertMd5(c, tx, new KnownHash(HashAlgo.Md5, deleted, KnownHashStatus.InLibrary, id2, null, null, false), second.Sha256, 4));
        });

        Assert.Equal((false, true), written);
        using var r = s.Db.OpenReader();
        var kept = KnownHashesRepository.Get(r, null, HashAlgo.Md5, md5)!;
        Assert.Equal((KnownHashStatus.InLibrary, (long?)id1), (kept.Status, kept.FileId));   // the first row stays
        var taken = KnownHashesRepository.Get(r, null, HashAlgo.Md5, deleted)!;
        Assert.Equal((KnownHashStatus.InLibrary, (long?)id2), (taken.Status, taken.FileId)); // a row naming no file is updated
    }

    [Fact]
    public async Task Unknown_database_text_throws_a_clear_exception()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        Assert.Throws<InvalidDataException>(() => KnownHashesRepository.StatusFromDb("bogus"));
        Assert.Throws<InvalidDataException>(() => KnownHashesRepository.AlgoFromDb("sha1"));
        Assert.Throws<InvalidDataException>(() => FilesRepository.DecodeStateFromDb("weird"));
        Assert.Throws<ArgumentOutOfRangeException>(() => KnownHashesRepository.ToDb((KnownHashStatus)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => KnownHashesRepository.ToDb((HashAlgo)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => FilesRepository.ToDb((DecodeState)99));
        Assert.Equal(KnownHashStatus.SamePixels, KnownHashesRepository.StatusFromDb(KnownHashesRepository.ToDb(KnownHashStatus.SamePixels)));
        Assert.Equal(DecodeState.Quarantined, FilesRepository.DecodeStateFromDb(FilesRepository.ToDb(DecodeState.Quarantined)));

        // A row with an unknown status cannot be written past the CHECK constraint, so a read of one cannot happen
        // unless the schema is bypassed; here we bypass the CHECK to prove Get surfaces the problem.
        var h = new byte[32]; h[0] = 3;
        await Run(s, (c, tx) =>
        {
            c.Cmd("PRAGMA ignore_check_constraints=ON", tx).RunNonQuery();
            c.Cmd("INSERT INTO known_hashes(algo, hash, status, first_seen) VALUES('sha256', $h, 'bogus', 1)", tx).P("$h", h).RunNonQuery();
            c.Cmd("PRAGMA ignore_check_constraints=OFF", tx).RunNonQuery();
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Throws<InvalidDataException>(() => KnownHashesRepository.Get(r, null, HashAlgo.Sha256, h));
    }

    [Fact]
    public async Task Review_staged_names_are_unique()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var item = new ReviewItem(0, "near_match", "dup.png", Sample(40), "a.png", null, null, null, null);
        await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, item, 1));
        var e = await Assert.ThrowsAsync<SqliteException>(() => Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, item, 2)));
        Assert.Equal(19, e.SqliteErrorCode);
    }

    [Fact]
    public async Task HeldStagedName_finds_the_first_row_by_id_and_null_for_unknown()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var f = Sample(41);
        await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "near_match", "z-first.png", f, "a.png", null, null, null, null), 1));
        await Run(s, (c, tx) => ImportReviewRepository.Add(c, tx, new ReviewItem(0, "near_match", "a-second.png", f, "b.png", null, null, null, null), 2));
        using var r = s.Db.OpenReader();
        Assert.Equal("z-first.png", ImportReviewRepository.HeldStagedName(r, null, f.Sha256.ToArray()));
        Assert.Null(ImportReviewRepository.HeldStagedName(r, null, Sample(42).Sha256.ToArray()));
    }

    [Fact]
    public async Task LoadPHashes_throws_on_an_oversized_sha256_blob()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        await Run(s, (c, tx) =>
        {
            c.Cmd("INSERT INTO known_hashes(algo, hash, status, phash, first_seen) VALUES('sha256', $h, 'deleted', 5, 1)", tx)
                .P("$h", new byte[33]).RunNonQuery();
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Throws<ArgumentException>(() => KnownHashesRepository.LoadPHashes(r).ToList());
    }

    [Fact]
    public async Task LoadPHashes_skips_an_in_library_row_whose_file_was_deleted()
    {
        using var tmp = new TempDir();
        await using var s = await NewSession(tmp);
        var f = Sample(43);
        var id = await Run(s, (c, tx) => FilesRepository.Insert(c, tx, f, 1));
        await Run(s, (c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, f.Sha256.ToArray(), KnownHashStatus.InLibrary, id, null, 0xF0F0UL, false), 1);
            return 0;
        });
        using var r = s.Db.OpenReader();
        Assert.Single(KnownHashesRepository.LoadPHashes(r));
        await Run(s, (c, tx) => c.Cmd("DELETE FROM files WHERE id=$i", tx).P("$i", id).RunNonQuery());
        Assert.Empty(KnownHashesRepository.LoadPHashes(r));
    }

    [Theory]
    [InlineData(null, 2L << 30)]
    [InlineData(1L << 30, 1L << 30)]
    [InlineData(256L << 20, 256L << 20)]
    [InlineData(64L << 30, 64L << 30)]
    [InlineData((256L << 20) - 1, 2L << 30)]
    [InlineData((64L << 30) + 1, 2L << 30)]
    [InlineData(0L, 2L << 30)]
    [InlineData(-5L, 2L << 30)]
    public async Task Thumb_cache_cap_defaults_and_bounds(long? saved, long expected)
    {
        using var tmp = new TempDir();
        await using (var s = await NewSession(tmp))
        {
            Assert.Equal(2L << 30, s.Settings.ThumbCacheCapBytes);
            if (saved is { } v) await s.SaveSettingsAsync(s.Settings with { ThumbCacheCapBytes = v });
            Assert.Equal(expected, s.Settings.ThumbCacheCapBytes);
        }

        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(7), new FileStore());
        Assert.Equal(expected, again.Settings.ThumbCacheCapBytes);
    }

    [Theory]
    [InlineData("garbage")]
    [InlineData("1")]
    [InlineData("99999999999999999999")]
    public async Task Thumb_cache_cap_stored_out_of_range_loads_the_default(string raw)
    {
        using var tmp = new TempDir();
        await using (var s = await NewSession(tmp))
            await Run(s, (c, tx) => c.Cmd("INSERT INTO settings(key, value) VALUES('thumb_cache_cap', $v)", tx).P("$v", raw).RunNonQuery());
        await using var again = await LibrarySession.OpenAsync(tmp.Path, new FakeClock(7), new FileStore());
        Assert.Equal(2L << 30, again.Settings.ThumbCacheCapBytes);
    }
}
