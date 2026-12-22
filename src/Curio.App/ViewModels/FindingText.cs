using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Library;
using Curio.Core.Text;
using Curio.Data.Maintenance;
using Curio.Data.Repositories;

namespace Curio.App.ViewModels;

/// <summary>
/// The words for a finding: what was found and what Curio did about it, per kind and detail
/// (<see cref="LibraryCheck"/> and <see cref="MoveFilesRoot"/> write them). Never shows a key or a row id.
/// </summary>
public static class FindingText
{
    public static string Title(string kind) => kind switch
    {
        LibraryCheck.Missing => Strings.CheckTitleMissing,
        LibraryCheck.HashMismatch => Strings.CheckTitleChanged,
        LibraryCheck.CheckFailed => Strings.CheckTitleOther,
        LibraryCheck.UnknownInTrash => Strings.CheckTitleTrash,
        MoveFilesRoot.LeftoversFinding => Strings.CheckTitleLeftovers,
        _ => Strings.CheckTitleUnknown,
    };

    public static string Explain(Finding f)
    {
        ArgumentNullException.ThrowIfNull(f);
        return f.Kind switch
        {
            LibraryCheck.Missing when f.FileId is null && Starts(f.Detail, LibraryCheck.HeldCopyOf) => Strings.CheckReviewCopyMissing,
            LibraryCheck.Missing => Strings.CheckMissing,
            LibraryCheck.HashMismatch => f.FileId is null ? Strings.CheckNameMismatch : Strings.CheckChanged,
            LibraryCheck.UnknownInTrash => Strings.CheckUnknownInTrash,
            MoveFilesRoot.LeftoversFinding => Strings.CheckLeftovers,
            LibraryCheck.CheckFailed => Failed(f),
            _ => Strings.CheckUnknownProblem,
        };
    }

    private static string Failed(Finding f)
    {
        var detail = f.Detail;
        if (Starts(detail, LibraryCheck.FilesRootUnreachable)) return Strings.CheckRootUnreachable;
        if (Starts(detail, LibraryCheck.DuplicateOf)) return Strings.CheckDuplicate;
        if (detail == LibraryCheck.StagedUnderAnotherExtension) return Strings.CheckStagedOtherExtension;
        if (detail == LibraryCheck.AlreadyHeld) return Strings.CheckAlreadyHeld;
        if (detail == LibraryCheck.FolderNotProven) return Strings.CheckFolderNotProven;
        if (detail == LibraryCheck.SetAsideAfterRestore) return Strings.CheckSetAside;
        if (detail == LibraryCheck.DangerousExtension) return Strings.CheckDangerous;
        // What is left is the message of an error (or the database's own answer): about the database, a folder or a file.
        var format = f.FileId is not null ? Strings.CheckFileFailed
            : f.Path is null ? Strings.CheckDatabaseDamaged
            : LibraryLayout.TryParseStoreName(Path.GetFileName(f.Path), out _, out _) ? Strings.CheckFileFailed
            : Strings.CheckFolderUnreadable;
        return string.Format(CultureInfo.CurrentCulture, format, DisplayText.SanitizeName((detail ?? "").ReplaceLineEndings("; ")));
    }

    private static bool Starts(string? detail, string prefix) => detail?.StartsWith(prefix, StringComparison.Ordinal) == true;
}
