using System.Reflection;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Library;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.App.Tests;

public class FindingTextTests
{
    private static readonly string Sha = new('a', 64);
    private static readonly string StorePath = Path.Combine("files", "aa", Sha + ".png");
    private static readonly string Folder = Path.Combine("files", "aa");

    private static Finding F(string kind, long? file = null, string? path = null, string? detail = null) => new(1, kind, file, path, detail);

    private static string Fmt(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    // One finding for every public constant of the two classes that write findings.
    private static Dictionary<string, Finding> Samples() => new()
    {
        [nameof(LibraryCheck.Missing)] = F(LibraryCheck.Missing, 1, StorePath),
        [nameof(LibraryCheck.HashMismatch)] = F(LibraryCheck.HashMismatch, 1, StorePath, Sha),
        [nameof(LibraryCheck.UnknownInTrash)] = F(LibraryCheck.UnknownInTrash, null, StorePath),
        [nameof(LibraryCheck.CheckFailed)] = F(LibraryCheck.CheckFailed, 1, StorePath, "Access is denied."),
        [nameof(LibraryCheck.Trashed)] = null!,   // a row status, not a finding
        [nameof(LibraryCheck.StagedUnderAnotherExtension)] = F(LibraryCheck.CheckFailed, 1, StorePath, LibraryCheck.StagedUnderAnotherExtension),
        [nameof(LibraryCheck.DuplicateOf)] = F(LibraryCheck.CheckFailed, null, StorePath, LibraryCheck.DuplicateOf + "7"),
        [nameof(LibraryCheck.FilesRootUnreachable)] = F(LibraryCheck.CheckFailed, null, "files" + Path.DirectorySeparatorChar, LibraryCheck.FilesRootUnreachable),
        [nameof(LibraryCheck.HeldCopyOf)] = F(LibraryCheck.Missing, null, StorePath, LibraryCheck.HeldCopyOf + "3"),
        [nameof(LibraryCheck.ContentMismatch)] = F(LibraryCheck.HashMismatch, null, StorePath, LibraryCheck.ContentMismatch),
        [nameof(LibraryCheck.AlreadyHeld)] = F(LibraryCheck.CheckFailed, null, StorePath, LibraryCheck.AlreadyHeld),
        [nameof(LibraryCheck.DangerousExtension)] = F(LibraryCheck.CheckFailed, null, StorePath, LibraryCheck.DangerousExtension),
        [nameof(LibraryCheck.FolderNotProven)] = F(LibraryCheck.CheckFailed, null, StorePath, LibraryCheck.FolderNotProven),
        [nameof(LibraryCheck.SetAsideAfterRestore)] = F(LibraryCheck.CheckFailed, null, StorePath, LibraryCheck.SetAsideAfterRestore),
        [nameof(LibraryCheck.TagCountsWrong)] = F(LibraryCheck.TagCountsWrong, detail: "3,2"),
        [nameof(MoveFilesRoot.LeftoversFinding)] = F(MoveFilesRoot.LeftoversFinding, detail: "old"),
    };

    [Fact]
    public void Every_kind_has_text()
    {
        var constants = typeof(LibraryCheck).GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => f.Name)
            .Append(typeof(MoveFilesRoot).GetField(nameof(MoveFilesRoot.LeftoversFinding))!.Name).Order().ToList();
        var samples = Samples();

        Assert.Equal(samples.Keys.Order(), constants);
        var findings = samples.Values.Where(f => f is not null).ToList();
        var texts = findings.Select(FindingText.Explain).ToList();
        Assert.All(texts, t => Assert.False(string.IsNullOrWhiteSpace(t)));
        Assert.DoesNotContain(Strings.CheckUnknownProblem, texts);
        Assert.Equal(texts.Count, texts.Distinct().Count());
        Assert.All(findings, f => Assert.NotEqual(Strings.CheckTitleUnknown, FindingText.Title(f.Kind)));
        Assert.Equal(6, findings.Select(f => FindingText.Title(f.Kind)).Distinct().Count());
        // Neither the internal keys nor the database's row ids are ever shown.
        Assert.All(texts, t => Assert.DoesNotContain("_", t.Replace(Sha, "")));
    }

    [Theory]
    [InlineData("3,2", "Tag counts were wrong on 3 files and 2 tags. Fixed.")]
    [InlineData("1,1", "Tag counts were wrong on 1 file and 1 tag. Fixed.")]
    [InlineData("0,1", "Tag counts were wrong on 1 tag. Fixed.")]
    [InlineData("1200,0", "Tag counts were wrong on 1,200 files. Fixed.")]
    public void Repaired_tag_counts_are_told_in_words(string detail, string text)
    {
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        try
        {
            Assert.Equal(text, FindingText.Explain(F(LibraryCheck.TagCountsWrong, detail: detail)));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Check_failed_details()
    {
        Assert.Equal("The files folder could not be reached; the check will run again when it can.",
            FindingText.Explain(F("check_failed", null, "root/", "files_root_unreachable")));
        Assert.Equal(Strings.CheckRootUnreachable, FindingText.Explain(F("check_failed", null, "root/", "files_root_unreachable: The network name is gone.")));
        Assert.Equal(Fmt(Strings.CheckFolderUnreadable, "Access is denied."), FindingText.Explain(F("check_failed", null, Folder, "Access is denied.")));
        Assert.Equal(Fmt(Strings.CheckFileFailed, "Access is denied."), FindingText.Explain(F("check_failed", null, StorePath, "Access is denied.")));
        Assert.Equal(Fmt(Strings.CheckFileFailed, "Access is denied."), FindingText.Explain(F("check_failed", 1, StorePath, "Access is denied.")));
        Assert.Equal(Fmt(Strings.CheckDatabaseDamaged, "row 3 missing"), FindingText.Explain(F("check_failed", detail: "row 3 missing")));
        Assert.Equal(Strings.CheckStagedOtherExtension, FindingText.Explain(F("check_failed", 1, StorePath, "staged_under_another_extension")));
        Assert.Equal(Strings.CheckDuplicate, FindingText.Explain(F("check_failed", null, StorePath, "duplicate_of:12")));
        Assert.Equal(Strings.CheckReviewCopyMissing, FindingText.Explain(F("missing", null, StorePath, "import_review:4")));
        Assert.Equal(Strings.CheckMissing, FindingText.Explain(F("missing", 1, StorePath)));
        Assert.Equal(Strings.CheckUnknownProblem, FindingText.Explain(F("something_new")));
    }

    [Fact]
    public void Move_leftovers_cleanup_text()
    {
        var text = FindingText.Explain(F("move_leftovers", detail: "D:\\old"));

        Assert.StartsWith("The old files folder still holds copies; you can delete it yourself once you've checked the new one.", text);
        // The old folder may hold the only good copy of a file: the text must say so before anyone deletes it.
        Assert.Contains("its good copy may be in the old folder", text);
    }
}
