using System.Diagnostics;
using TagSystem.Core.Hashing;

namespace TagSystem.Core.Tests;

/// <summary>Runs alone: <see cref="Mixed_file_and_hash_only_entries_report_honest_memory"/> measures the whole process's GC heap.</summary>
[Collection(nameof(ProcessMemoryCollection))]
public class HammingIndexTests
{
    private static Hash256 Sha(int i) => new((ulong)i, 0, 0, 0);

    [Fact]
    public void Finds_nearest_within_limit()
    {
        var idx = new HammingIndex();
        idx.Add(0b1111UL, new PHashRef(1, null));
        idx.Add(0b0000UL, new PHashRef(null, Sha(2)));
        var hit = idx.FindNearest(0b0001UL, maxDistance: 2);
        Assert.Equal(Sha(2), hit!.Value.Ref.Sha256);
        Assert.Null(hit.Value.Ref.FileId);
        Assert.Equal(1, hit.Value.Distance);
        Assert.Null(idx.FindNearest(ulong.MaxValue, maxDistance: 3));
        Assert.True(idx.Remove(Sha(2)));
        Assert.Equal(1, idx.FindNearest(0b0001UL, 4)!.Value.Ref.FileId);
    }

    [Fact]
    public void Hash_only_entries_promote_demote_and_remove_idempotently()
    {
        var idx = new HammingIndex();
        idx.Add(0b0000UL, new PHashRef(null, Sha(7)));
        idx.Promote(Sha(7), 70);
        idx.Promote(Sha(7), 70);
        Assert.Equal(70, idx.FindNearest(0b0001UL, 2)!.Value.Ref.FileId);
        idx.Demote(70, Sha(7));
        idx.Demote(70, Sha(7));
        var r = idx.FindNearest(0b0001UL, 2)!.Value.Ref;
        Assert.Null(r.FileId);
        Assert.Equal(Sha(7), r.Sha256);
        Assert.True(idx.Remove(Sha(7)));
        Assert.False(idx.Remove(Sha(7)));
        Assert.Equal(0, idx.Count);
    }

    [Fact]
    public void Absent_entries_are_no_ops()
    {
        var idx = new HammingIndex();
        idx.Add(5, new PHashRef(1, null));
        idx.Promote(Sha(1), 9);
        idx.Demote(99, Sha(1));
        Assert.False(idx.Remove(Sha(1)));
        Assert.Equal(1, idx.Count);
    }

    [Fact]
    public void Duplicate_hash_only_add_is_ignored_and_slots_are_reused()
    {
        var idx = new HammingIndex();
        idx.Add(1, new PHashRef(null, Sha(1)));
        idx.Add(1, new PHashRef(null, Sha(1)));
        Assert.Equal(1, idx.Count);
        idx.Promote(Sha(1), 5);
        idx.Add(2, new PHashRef(null, Sha(2)));   // reuses the freed side slot
        Assert.Equal(5, idx.FindNearest(1, 0)!.Value.Ref.FileId);
        Assert.Equal(Sha(2), idx.FindNearest(2, 0)!.Value.Ref.Sha256);
    }

    [Fact]
    public void Ref_with_neither_file_nor_sha_is_rejected()
    {
        var idx = new HammingIndex();
        Assert.Throws<ArgumentException>(() => idx.Add(1, new PHashRef(null, null)));
        Assert.Equal(0, idx.Count);
    }

    [Fact]
    public void Ties_go_to_file_entries_then_lower_file_id_then_lower_sha_whatever_the_insert_order()
    {
        // All four are distance 1 from the query.
        (ulong H, PHashRef R)[] entries =
        [
            (0b0010, new PHashRef(null, Sha(3))),
            (0b0100, new PHashRef(null, Sha(2))),
            (0b1000, new PHashRef(20, null)),
            (0b10000, new PHashRef(10, null)),
        ];
        foreach (var order in new[] { new[] { 0, 1, 2, 3 }, new[] { 3, 2, 1, 0 }, new[] { 1, 3, 0, 2 } })
        {
            var idx = new HammingIndex();
            foreach (var i in order) idx.Add(entries[i].H, entries[i].R);
            Assert.Equal(10, idx.FindNearest(0, 1)!.Value.Ref.FileId);
            idx.Remove(Sha(3));                       // swap-removal must not change the rule
            Assert.Equal(10, idx.FindNearest(0, 1)!.Value.Ref.FileId);
        }

        var hashOnly = new HammingIndex();
        hashOnly.Add(0b10, new PHashRef(null, Sha(3)));
        hashOnly.Add(0b100, new PHashRef(null, Sha(2)));
        Assert.Equal(Sha(2), hashOnly.FindNearest(0, 1)!.Value.Ref.Sha256);
    }

    [Fact]
    public void Concurrent_readers_and_writers_stay_consistent()
    {
        var idx = new HammingIndex();
        Parallel.For(0, 8, t =>
        {
            for (var i = 0; i < 2000; i++)
            {
                var id = t * 10_000 + i + 1;
                idx.Add((ulong)id * 2654435761UL, new PHashRef(null, Sha(id)));
                idx.FindNearest((ulong)id, 8);
                idx.Promote(Sha(id), id);
                if (i % 3 == 0) { idx.Demote(id, Sha(id)); idx.Remove(Sha(id)); }
            }
        });
        Assert.Equal(8 * (2000 - 667), idx.Count);
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(-3L)]
    public void Add_rejects_non_positive_file_ids(long id)
    {
        using var idx = new HammingIndex();
        Assert.Throws<ArgumentException>(() => idx.Add(1, new PHashRef(id, null)));
        Assert.Equal(0, idx.Count);
    }

    [Fact]
    public void Load_fills_an_empty_index_and_drops_duplicates()
    {
        using var idx = new HammingIndex();
        idx.Load([(0UL, new PHashRef(1, null)), (1UL, new PHashRef(1, null)), (2UL, new PHashRef(null, Sha(3))), (3UL, new PHashRef(null, Sha(3)))]);
        Assert.Equal(2, idx.Count);
        Assert.Throws<InvalidOperationException>(() => idx.Load([]));
    }

    [Fact]
    public void Add_rejects_a_ref_with_both_or_neither_field()
    {
        using var idx = new HammingIndex();
        Assert.Throws<ArgumentException>(() => idx.Add(1, new PHashRef(5, Sha(5))));
        Assert.Throws<ArgumentException>(() => idx.Add(1, new PHashRef(null, null)));
        Assert.Equal(0, idx.Count);
    }

    [Fact]
    public void Promote_rejects_a_non_positive_file_id()
    {
        using var idx = new HammingIndex();
        idx.Add(0, new PHashRef(null, Sha(1)));
        Assert.Throws<ArgumentException>(() => idx.Promote(Sha(1), 0));
        Assert.Throws<ArgumentException>(() => idx.Demote(0, Sha(1)));
        Assert.Equal(Sha(1), idx.FindNearest(0, 0)!.Value.Ref.Sha256);
    }

    [Fact]
    public void Huge_max_distance_is_clamped_and_negative_is_rejected()
    {
        using var idx = new HammingIndex();
        idx.Add(0UL, new PHashRef(1, null));
        var hit = idx.FindNearest(ulong.MaxValue, int.MaxValue);
        Assert.Equal(1, hit!.Value.Ref.FileId);
        Assert.Equal(64, hit.Value.Distance);
        Assert.Throws<ArgumentOutOfRangeException>(() => idx.FindNearest(0, -1));
    }

    [Fact]
    public void Replayed_add_and_promote_do_not_leave_a_purged_file_behind()
    {
        using var idx = new HammingIndex();
        idx.Add(0UL, new PHashRef(70, null));
        idx.Add(0UL, new PHashRef(70, null));           // replay: no-op
        Assert.Equal(1, idx.Count);
        idx.Demote(70, Sha(7));
        var r = idx.FindNearest(0, 0)!.Value.Ref;
        Assert.Null(r.FileId);
        Assert.Equal(Sha(7), r.Sha256);
        Assert.Equal(1, idx.Count);
    }

    [Fact]
    public void Promote_drops_the_hash_only_entry_when_the_file_is_already_present()
    {
        using var idx = new HammingIndex();
        idx.Add(0UL, new PHashRef(null, Sha(7)));
        idx.Add(0UL, new PHashRef(70, null));
        idx.Promote(Sha(7), 70);
        Assert.Equal(1, idx.Count);
        idx.Demote(70, Sha(7));
        Assert.Equal(1, idx.Count);
        Assert.Equal(Sha(7), idx.FindNearest(0, 0)!.Value.Ref.Sha256);
    }

    [Fact]
    public void Approx_bytes_counts_hash_only_entries()
    {
        using var idx = new HammingIndex(16);
        var before = idx.ApproxBytes;
        for (var i = 1; i <= 1000; i++) idx.Add((ulong)i, new PHashRef(null, Sha(i)));
        Assert.True(idx.ApproxBytes - before >= 1000 * 80, $"{idx.ApproxBytes - before}");
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Scans_500k_quickly()
    {
        var idx = new HammingIndex(500_000);
        var rng = new Random(1);
        idx.Load(Enumerable.Range(1, 500_000).Select(i => ((ulong)rng.NextInt64(), new PHashRef(i, null))));
        idx.FindNearest(42, 8);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++) idx.FindNearest((ulong)rng.NextInt64(), 8);
        var ms = sw.Elapsed.TotalMilliseconds / 20;
        TestContext.Current.SendDiagnosticMessage($"HammingIndex 500k scan: {ms:F2} ms, {idx.ApproxBytes / 1048576.0:F1} MB");
        Assert.True(ms < 5, $"{ms:F2} ms");
        Assert.True(idx.ApproxBytes <= 9_000_000, $"{idx.ApproxBytes} bytes");
    }

    [Fact]
    [Trait("Category", "Performance")]
    public void Mixed_file_and_hash_only_entries_report_honest_memory()
    {
        // 500k entries: 400k stored files plus 100k remembered hashes without a file (purged files).
        static IEnumerable<(ulong, PHashRef)> Entries()
        {
            var rng = new Random(2);
            for (var i = 1; i <= 400_000; i++) yield return ((ulong)rng.NextInt64(), new PHashRef(i, null));
            for (var i = 1; i <= 100_000; i++) yield return ((ulong)rng.NextInt64(), new PHashRef(null, Sha(i)));
        }

        var before = GC.GetTotalMemory(true);
        var idx = new HammingIndex(500_000);
        idx.Load(Entries());
        var measured = GC.GetTotalMemory(true) - before;
        GC.KeepAlive(idx);
        TestContext.Current.SendDiagnosticMessage(
            $"HammingIndex 400k files + 100k hash-only: ApproxBytes {idx.ApproxBytes / 1048576.0:F1} MB, measured {measured / 1048576.0:F1} MB");
        Assert.True(idx.ApproxBytes >= 8_000_000 + 100_000L * 80, $"{idx.ApproxBytes} bytes");
        Assert.InRange(idx.ApproxBytes, measured * 0.7, measured * 1.4);
    }
}
