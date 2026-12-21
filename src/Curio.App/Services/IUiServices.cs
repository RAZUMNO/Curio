namespace Curio.App.Services;

/// <summary>The dialogs the app asks the user: one confirmation and the file and folder pickers.</summary>
public interface IDialogService
{
    /// <summary>Asks a yes/no question; true when the user confirmed.</summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>The local paths of the picked files (an empty list when cancelled or nothing was picked).</summary>
    Task<IReadOnlyList<string>> PickFilesAsync();

    /// <summary>The local path of the picked folder, or null when cancelled.</summary>
    Task<string?> PickFolderAsync(string title);
}

/// <summary>One button of a toast: <see cref="Run"/> runs when it is pressed, and the toast closes after it.</summary>
public sealed record ToastAction(string Label, Func<Task> Run);

/// <summary>A short message in the bottom-right corner. Toasts with actions stay until acted on or closed.</summary>
public sealed record ToastMessage(string Text, IReadOnlyList<ToastAction> Actions);

/// <summary>Shows toasts. May be called from any thread.</summary>
public interface IToastService
{
    void Show(ToastMessage toast);
}
