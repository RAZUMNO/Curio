using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>What stands in an empty grid.</summary>
/// <param name="Picture">A key of <see cref="Themes.TokenKeys.Pictures"/>.</param>
/// <param name="OffersAdd">The buttons that add files stand under the text.</param>
public sealed record EmptyState(string Picture, string Title, string? Hint = null, bool OffersAdd = false)
{
    /// <summary>A null reason is the demo library's.</summary>
    public static EmptyState For(EmptyReason? reason, bool importing) => reason switch
    {
        EmptyReason.NoMatch => new("EmptySearchGeometry", Strings.EmptyNoMatch),
        EmptyReason.TrashEmpty => new("EmptyTrashGeometry", Strings.EmptyTrash),
        EmptyReason.InboxEmpty => importing ? new("EmptyInboxGeometry", Strings.EmptyImporting)
            : new("EmptyInboxGeometry", Strings.EmptyInbox, OffersAdd: true),
        EmptyReason.EmptyFolder => importing ? new("EmptyFolderGeometry", Strings.EmptyImporting)
            : new("EmptyFolderGeometry", Strings.EmptyFolder, Strings.EmptyFolderHint),
        not null when importing => new("EmptyLibraryGeometry", Strings.EmptyImporting),
        EmptyReason.NoFilesHere => new("EmptyLibraryGeometry", Strings.EmptyNoFilesHere, Strings.EmptyNoFilesHereHint, true),
        _ => new("EmptyLibraryGeometry", Strings.EmptyLibrary, Strings.EmptyLibraryHint, true),
    };
}
