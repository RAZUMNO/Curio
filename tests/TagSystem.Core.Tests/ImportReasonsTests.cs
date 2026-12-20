using System.Reflection;
using TagSystem.Core.Import;

namespace TagSystem.Core.Tests;

public class ImportReasonsTests
{
    private const string Source = @"C:\in\a.png";

    [Fact]
    public void A_missing_source_is_source_missing()
    {
        Assert.Equal("source_missing", ImportReasons.ForFailure(new FileNotFoundException("gone", Source), Source));
        Assert.Equal("source_missing", ImportReasons.ForFailure(new FileNotFoundException("gone"), Source));
        Assert.Equal("source_missing", ImportReasons.ForFailure(new DirectoryNotFoundException("no folder"), Source, sourceGone: () => true));
    }

    [Fact]
    public void A_missing_folder_is_an_io_error_while_the_source_is_still_there()
    {
        // Step 0 already reports a missing source; a later missing folder is most likely the library's (.staging, files root).
        var e = new DirectoryNotFoundException("staging folder gone");
        Assert.Equal("io_error: staging folder gone", ImportReasons.ForFailure(e, Source, sourceGone: () => false));
        Assert.Equal("io_error: staging folder gone", ImportReasons.ForFailure(e, Source));
    }

    [Fact]
    public void Only_a_missing_folder_asks_whether_the_source_is_gone()
    {
        var asked = 0;
        bool Gone() { asked++; return true; }
        ImportReasons.ForFailure(new IOException("busy"), Source, Gone);
        ImportReasons.ForFailure(new FileNotFoundException("gone", Source), Source, Gone);
        ImportReasons.ForFailure(new UnauthorizedAccessException("denied"), Source, Gone);
        Assert.Equal(0, asked);
    }

    [Fact]
    public void Another_missing_file_is_an_io_error_with_its_message()
    {
        var e = new FileNotFoundException("staged copy gone", @"D:\lib\files\.staging\x.png");
        Assert.Equal("io_error: staged copy gone", ImportReasons.ForFailure(e, Source));
    }

    [Fact]
    public void A_changed_source_is_source_changed() =>
        Assert.Equal("source_changed", ImportReasons.ForFailure(new SourceChangedException(Source), Source));

    [Fact]
    public void Access_denied_keeps_its_message() =>
        Assert.Equal("access_denied: denied", ImportReasons.ForFailure(new UnauthorizedAccessException("denied"), Source));

    [Fact]
    public void Other_io_errors_keep_their_message() =>
        Assert.Equal("io_error: sharing violation", ImportReasons.ForFailure(new IOException("sharing violation"), Source));

    [Fact]
    public void Anything_else_is_error_with_its_message() =>
        Assert.Equal("error: bad state", ImportReasons.ForFailure(new InvalidOperationException("bad state"), Source));

    [Theory]
    [InlineData("io_error: disk: sector 7", "io_error", "disk: sector 7")]
    [InlineData("near_match", "near_match", null)]
    [InlineData("stored_move_pending: locked", "stored_move_pending", "locked")]
    [InlineData(null, null, null)]
    public void Code_and_detail_split_at_the_first_separator(string? reason, string? code, string? detail)
    {
        Assert.Equal(code, ImportReasons.Code(reason));
        Assert.Equal(detail, ImportReasons.Detail(reason));
    }

    [Fact]
    public void With_detail_joins_with_the_separator()
    {
        Assert.Equal("io_error: boom", ImportReasons.WithDetail(ImportReasons.IoError, "boom"));
        Assert.Equal("error", ImportReasons.WithDetail(ImportReasons.Error, null));
        Assert.Equal("error", ImportReasons.WithDetail(ImportReasons.Error, ""));
    }

    [Fact]
    public void All_lists_every_reason_code_once()
    {
        var codes = typeof(ImportReasons).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string) && f.Name != nameof(ImportReasons.DetailSeparator))
            .Select(f => (string)f.GetRawConstantValue()!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(15, codes.Length);
        Assert.Equal(codes, ImportReasons.All.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_stored_move_pending_prefix_is_its_code_and_the_separator() =>
        Assert.Equal("stored_move_pending: ", ImportOutcome.StoredMovePendingPrefix);
}
