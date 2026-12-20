using System.Text.Json;
using TagSystem.Core.Import;
using TagSystem.Core.Jobs;

namespace TagSystem.Core.Tests;

public class ImportReportTests
{
    private static (string, ImportJobResult) R(string path, string kind, string? reason = null, long? fileId = null, string original = "None") =>
        (path, new ImportJobResult(kind, reason, fileId, original));

    [Fact]
    public void Every_kind_is_counted()
    {
        var results = Enum.GetNames<ImportOutcomeKind>().Select((k, i) => R($"f{i}", k)).ToList();
        results.Add(R("again", "Imported"));

        var report = ImportReport.Build(results);

        Assert.Equal(results.Count, report.Total);
        Assert.Equal(2, report.ByKind[ImportOutcomeKind.Imported]);
        Assert.All(Enum.GetValues<ImportOutcomeKind>().Where(k => k != ImportOutcomeKind.Imported), k => Assert.Equal(1, report.ByKind[k]));
    }

    [Fact]
    public void An_unknown_kind_counts_as_failed()
    {
        var report = ImportReport.Build([R("a", "SomethingNew")]);

        Assert.Equal(1, report.ByKind[ImportOutcomeKind.Failed]);
        Assert.Equal("Failed", Assert.Single(report.Problems).Kind);
    }

    [Fact]
    public void Every_original_action_but_none_is_counted()
    {
        var actions = Enum.GetNames<OriginalAction>();
        var report = ImportReport.Build(actions.Select((a, i) => R($"f{i}", "Imported", original: a)));

        Assert.False(report.Originals.ContainsKey(OriginalAction.None));
        Assert.All(Enum.GetValues<OriginalAction>().Where(a => a != OriginalAction.None), a => Assert.Equal(1, report.Originals[a]));
    }

    [Fact]
    public void A_permanent_delete_is_never_counted_as_kept()
    {
        var report = ImportReport.Build([R("a", "Imported", original: "DeletedPermanently")]);

        Assert.Equal(1, report.Originals[OriginalAction.DeletedPermanently]);
        Assert.Equal([OriginalAction.DeletedPermanently], report.Originals.Keys);
        Assert.Equal(new ImportReportLine("a", "Imported", null, "DeletedPermanently"), Assert.Single(report.Problems));
    }

    [Fact]
    public void Problems_list_failed_skipped_held_and_kept_originals_in_input_order()
    {
        var report = ImportReport.Build(
        [
            R("ok", "Imported", fileId: 1, original: "Recycled"),
            R("held", "HeldForReview", "near_match", 2),
            R("dup", "AlreadyInLibrary", fileId: 1),
            R("kept", "SamePixels", fileId: 1, original: "KeptTooBigForRecycleBin"),
            R("bad", "Failed", "io_error: locked"),
            R("skip", "Skipped", "ignored"),
            R("inside", "Imported", fileId: 3, original: "KeptInsideLibrary"),
            R("exists", "OriginalExists", fileId: 4),
        ]);

        Assert.Equal(
        [
            new ImportReportLine("held", "HeldForReview", "near_match", "None"),
            new ImportReportLine("kept", "SamePixels", null, "KeptTooBigForRecycleBin"),
            new ImportReportLine("bad", "Failed", "io_error: locked", "None"),
            new ImportReportLine("skip", "Skipped", "ignored", "None"),
            new ImportReportLine("inside", "Imported", null, "KeptInsideLibrary"),
        ], report.Problems);
    }

    [Fact]
    public void In_trash_holds_list_their_file_ids_once_each()
    {
        var report = ImportReport.Build(
        [
            R("a", "HeldForReview", "in_trash", 5, "KeptLibraryCopyInTrash"),
            R("b", "HeldForReview", "in_trash", 5, "KeptLibraryCopyInTrash"),
            R("c", "HeldForReview", "already_held", 6, "KeptLibraryCopyInTrash"),
            R("d", "HeldForReview", "in_trash"),                               // purged before the hold committed
            R("e", "HeldForReview", "near_match", 7),
            R("f", "AlreadyInLibrary", null, 8, "KeptLibraryCopyInTrash"),     // trashed after it resolved: no hold
            R("g", "HeldForReview", "in_trash", 3),
        ]);

        Assert.Equal([5L, 6L, 3L], report.InTrashFileIds);
    }

    [Fact]
    public void A_large_trashed_reimport_lists_each_file_id_once_in_first_seen_order()
    {
        // Ids in descending order, each seen twice: once early, once again after all of them.
        const int n = 20_000;
        var ids = Enumerable.Range(1, n).Select(i => (long)(n + 1 - i)).ToArray();
        var results = ids.Concat(ids).Select(id => R($"p{id}", "HeldForReview", "in_trash", id, "KeptLibraryCopyInTrash"));

        var report = ImportReport.Build(results);

        Assert.Equal(2 * n, report.Total);
        Assert.Equal(ids, report.InTrashFileIds);
    }

    [Fact]
    public void An_empty_batch_is_an_empty_report()
    {
        var report = ImportReport.Build([]);

        Assert.Equal(0, report.Total);
        Assert.Empty(report.ByKind);
        Assert.Empty(report.Originals);
        Assert.Empty(report.Problems);
        Assert.Empty(report.InTrashFileIds);
    }

    [Fact]
    public void From_jobs_reads_each_finished_jobs_result_and_source_path()
    {
        static string Payload(string path) => JsonSerializer.Serialize(new ImportJobPayload(path, Path.GetFileName(path), true), JobJson.Default.ImportJobPayload);
        JobRecord[] jobs =
        [
            new(1, "import", Payload(@"C:\in\a.png"), JobState.Done, new ImportJobResult("Imported", null, 1, "KeptRecycleBinOff").ToJson(), 0, 1, null, 9),
            new(2, "import", Payload(@"C:\in\b.png"), JobState.Failed, null, 0, 1, "boom", 9),
            new(3, "import", Payload(@"C:\in\c.png"), JobState.Cancelled, null, 0, 0, null, 9),
            new(4, "import", Payload(@"C:\in\d.png"), JobState.Queued, null, 0, 0, null, 9),
            new(5, "import", Payload(@"C:\in\e.png"), JobState.Done, "SamePixels", 0, 1, null, 9),
        ];

        var report = ImportReport.FromJobs(jobs);

        Assert.Equal(4, report.Total);
        Assert.Equal(
        [
            new ImportReportLine(@"C:\in\a.png", "Imported", null, "KeptRecycleBinOff"),
            new ImportReportLine(@"C:\in\b.png", "Failed", "error: boom", "None"),
            new ImportReportLine(@"C:\in\c.png", "Skipped", "cancelled", "None"),
        ], report.Problems);
        Assert.Equal(1, report.ByKind[ImportOutcomeKind.SamePixels]);
    }

    [Fact]
    public void From_jobs_names_an_unreadable_payload_with_an_empty_path()
    {
        JobRecord job = new(1, "import", "not json", JobState.Failed, null, 0, 1, "boom", 9);

        Assert.Equal("", Assert.Single(ImportReport.FromJobs([job]).Problems).SourcePath);
    }
}
