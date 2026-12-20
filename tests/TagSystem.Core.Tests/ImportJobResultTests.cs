using TagSystem.Core.Import;
using TagSystem.Core.Jobs;

namespace TagSystem.Core.Tests;

public class ImportJobResultTests
{
    [Fact]
    public void An_outcome_becomes_json_with_its_kind_reason_file_and_original()
    {
        var result = ImportJobResult.From(new ImportOutcome(ImportOutcomeKind.HeldForReview, 42, "in_trash", OriginalAction.KeptLibraryCopyInTrash));

        Assert.Equal("""{"Kind":"HeldForReview","Reason":"in_trash","FileId":42,"Original":"KeptLibraryCopyInTrash"}""", result.ToJson());
    }

    [Fact]
    public void Json_round_trips()
    {
        var result = new ImportJobResult("Failed", "io_error: locked", null, "None");

        Assert.Equal(result, ImportJobResult.Parse(result.ToJson()));
    }

    [Fact]
    public void An_m1a_outcome_reads_as_its_kind_without_a_reason()
    {
        Assert.Equal(new ImportJobResult("Imported", null, null, "None"), ImportJobResult.Parse("Imported"));
        Assert.Equal(new ImportJobResult("Skipped", null, null, "None"), ImportJobResult.Parse("Skipped"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("imported")]
    [InlineData("3")]
    [InlineData("Bogus")]
    [InlineData("{not json")]
    [InlineData("""{"Kind":"Nope","Reason":null,"FileId":null,"Original":"None"}""")]
    [InlineData("""{"Reason":"x"}""")]
    [InlineData("[]")]
    public void Anything_else_reads_as_failed_without_an_outcome(string? outcome) =>
        Assert.Equal(new ImportJobResult("Failed", "no_outcome", null, "None"), ImportJobResult.Parse(outcome));

    [Theory]
    [InlineData("SomethingNew")]
    [InlineData("1")]
    [InlineData(null)]
    public void An_unknown_original_action_reads_as_none(string? original)
    {
        var json = $$"""{"Kind":"Imported","Reason":null,"FileId":7,"Original":{{(original is null ? "null" : $"\"{original}\"")}}}""";

        Assert.Equal(new ImportJobResult("Imported", null, 7, "None"), ImportJobResult.Parse(json));
    }

    private static JobRecord Job(JobState state, string? outcome = null, string? error = null) =>
        new(1, "import", "{}", state, outcome, 0, 1, error, 3);

    [Fact]
    public void A_done_job_reads_its_outcome()
    {
        var json = new ImportJobResult("Imported", null, 9, "Recycled").ToJson();

        Assert.Equal(new ImportJobResult("Imported", null, 9, "Recycled"), ImportJobResult.FromJob(Job(JobState.Done, json)));
    }

    [Fact]
    public void A_failed_job_is_failed_with_its_error()
    {
        Assert.Equal(new ImportJobResult("Failed", "error: boom", null, "None"), ImportJobResult.FromJob(Job(JobState.Failed, error: "boom")));
        Assert.Equal(new ImportJobResult("Failed", "error", null, "None"), ImportJobResult.FromJob(Job(JobState.Failed)));
    }

    [Fact]
    public void A_cancelled_job_is_skipped_as_cancelled() =>
        Assert.Equal(new ImportJobResult("Skipped", "cancelled", null, "None"), ImportJobResult.FromJob(Job(JobState.Cancelled)));

    [Theory]
    [InlineData(JobState.Queued)]
    [InlineData(JobState.Running)]
    public void An_unfinished_job_has_no_result(JobState state) => Assert.Null(ImportJobResult.FromJob(Job(state)));
}
