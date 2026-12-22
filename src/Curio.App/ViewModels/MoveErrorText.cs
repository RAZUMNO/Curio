using Curio.App.Resources;
using Curio.Data.Maintenance;

namespace Curio.App.ViewModels;

/// <summary>Why a files-root move could not run, as a sentence: <see cref="MoveFilesRoot"/> throws message keys.</summary>
public static class MoveErrorText
{
    private const string Prefix = "move_files_root.";

    /// <summary>
    /// The sentence for an exception's <paramref name="message"/>: a key (an <see cref="ArgumentException"/> adds the
    /// parameter's name after it) gets its own; any other message, such as an I/O error's, is already one.
    /// </summary>
    public static string For(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!message.StartsWith(Prefix, StringComparison.Ordinal)) return message;
        return message.Split(' ', 2)[0] switch
        {
            MoveFilesRoot.InvalidTarget => Strings.MoveErrorInvalid,
            MoveFilesRoot.NestedTarget => Strings.MoveErrorNested,
            MoveFilesRoot.ReservedTarget => Strings.MoveErrorReserved,
            MoveFilesRoot.NetworkTarget => Strings.MoveErrorNetwork,
            MoveFilesRoot.NonEmptyTarget => Strings.MoveErrorNotEmpty,
            MoveFilesRoot.NoSpaceAtTarget => Strings.MoveErrorNoSpace,
            MoveFilesRoot.CleanupPending => Strings.MoveErrorCleanupPending,
            MoveFilesRoot.UnreachableRoot => Strings.MoveErrorUnreachable,
            MoveFilesRoot.LinkedFiles => Strings.MoveErrorLinkedFiles,
            MoveFilesRoot.AlreadySwitched => Strings.MoveErrorAlreadySwitched,
            MoveFilesRoot.TargetNotOurs => Strings.MoveErrorTargetNotOurs,
            MoveFilesRoot.ForeignTarget => Strings.MoveErrorForeignTarget,
            MoveFilesRoot.TargetUnreachable => Strings.MoveErrorTargetUnreachable,
            MoveFilesRoot.OldRootNotWritable => Strings.MoveErrorOldRootNotWritable,
            MoveFilesRoot.FolderNotProven => Strings.MoveErrorFolderNotProven,
            _ => Strings.MoveErrorOther,
        };
    }
}
