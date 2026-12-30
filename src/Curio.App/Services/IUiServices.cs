namespace Curio.App.Services;

/// <summary>The dialogs the app asks the user: a confirmation, the file and folder pickers and the import options.</summary>
public interface IDialogService
{
    /// <summary>Asks a yes/no question; true when the user confirmed.</summary>
    /// <param name="cancelByDefault">Enter answers no: for a question whose yes cannot be undone.</param>
    Task<bool> ConfirmAsync(string title, string message, string confirmText, bool cancelByDefault = false, bool danger = false);

    /// <summary>The question about a theme's font; true when the user asked for the download. Esc is the other answer.</summary>
    Task<bool> AskFontAsync(FontQuestion question);

    /// <summary>
    /// The local paths of the picked files (an empty list when cancelled or nothing was picked). An item without a local
    /// path is an empty string, so that the caller can say how many were skipped.
    /// </summary>
    Task<IReadOnlyList<string>> PickFilesAsync();

    /// <summary>The local path of the picked folder, or null when cancelled.</summary>
    Task<string?> PickFolderAsync(string title);

    /// <summary>The import options dialog; true when the user chose Import.</summary>
    Task<bool> ShowImportOptionsAsync(ViewModels.ImportOptionsViewModel vm);

    /// <summary>Rename, add synonym or add parent; completes when the window closed: true when the change was made.</summary>
    Task<bool> ShowTagNameAsync(ViewModels.TagNameDialogViewModel vm);

    /// <summary>A folder's name; completes when the window closed: true when the change was made.</summary>
    Task<bool> ShowFolderNameAsync(ViewModels.FolderNameViewModel vm);

    /// <summary>"Add to folder"; completes when the window closed: true when something was chosen.</summary>
    Task<bool> ShowFolderPickerAsync(ViewModels.FolderPickerViewModel vm);

    /// <summary>The export dialog; completes when it closed.</summary>
    Task ShowExportAsync(ViewModels.ExportViewModel vm);

    /// <summary>"Clear unused tags": true to delete the ticked ones.</summary>
    Task<bool> ShowUnusedTagsAsync(ViewModels.UnusedTagsViewModel vm);

    /// <summary>The "Restore a backup" window: the chosen file, or null when cancelled.</summary>
    Task<Curio.Data.Library.BackupFile?> PickBackupAsync(ViewModels.RestoreBackupViewModel vm);

    /// <summary>Shows the settings window; completes when it closed.</summary>
    Task ShowSettingsAsync(ViewModels.SettingsViewModel vm);

    /// <summary>The "Make a thumbnail" window; completes when it closed.</summary>
    Task ShowMakeThumbnailAsync(ViewModels.MakeThumbnailViewModel vm);

    /// <summary>The "Locate folder" window; completes when it closed.</summary>
    Task ShowRelocateAsync(ViewModels.RelocateViewModel vm);

    /// <summary>Shows the progress of a files-root move; completes when the window closed.</summary>
    Task ShowMoveProgressAsync(ViewModels.MoveFilesRootViewModel vm);
}

/// <summary>What <see cref="IDialogService.AskFontAsync"/> shows: a yes/no question with a link to the licence.</summary>
public sealed record FontQuestion(
    string Title, string Message, string ConfirmText, string CancelText, string LinkText, Func<Task> OpenLink);

/// <summary>One button of a toast: <see cref="Run"/> runs when it is pressed, and the toast closes after it.</summary>
public sealed record ToastAction(string Label, Func<Task> Run)
{
    /// <summary>The toast stays after this button: what it offers is still on offer.</summary>
    public bool KeepsMessage { get; init; }
}

/// <summary>A short message, shown beside the title. Toasts with actions stay until acted on or closed.</summary>
public sealed record ToastMessage(string Text, IReadOnlyList<ToastAction> Actions)
{
    /// <summary>A finished import's report: it waits for Undo and failure toasts, and a newer report replaces it.</summary>
    public bool IsReport { get; init; }

    /// <summary>
    /// News that can wait (a new version is ready): it shows only while nothing else does, any other toast takes its
    /// place at once, it comes back after it and never hides by itself. There is at most one: the newest replaces the older.
    /// </summary>
    public bool IsNews { get; init; }
}

/// <summary>Shows toasts. May be called from any thread.</summary>
public interface IToastService
{
    void Show(ToastMessage toast);
}

/// <summary>
/// A toast service that can say whether a toast is still to be seen, and take it away: for an offer (Undo) that is only good
/// while its toast is.
/// </summary>
public interface IToastTracker
{
    /// <summary>True while the toast is on screen or waits for its turn.</summary>
    bool IsPending(ToastMessage toast);

    void Withdraw(ToastMessage toast);
}
