using Curio.App.Services;

namespace Curio.App.Services;

/// <summary>
/// The questions the app asks the user and the pickers it opens (spec §10: keyboard first, no modal spinners, nothing that
/// blocks the UI thread). Implemented by <see cref="DialogService"/> in the app; the tests use a fake.
/// </summary>
public interface IDialogService
{
    /// <summary>
    /// Asks <paramref name="message"/> with a <paramref name="confirmText"/> button and a Cancel button, and returns whether
    /// the user confirmed. Runs on the UI thread.
    /// </summary>
    Task<bool> ConfirmAsync(string title, string message, string confirmText);

    /// <summary>
    /// Opens the file picker (several files at once) and returns the paths it chose, empty when it was cancelled. An item
    /// without a local path (a cloud placeholder that cannot be resolved) is skipped and counted for the toast the caller
    /// shows.
    /// </summary>
    Task<IReadOnlyList<string>> PickFilesAsync();

    /// <summary>Opens the folder picker with <paramref name="title"/> and returns the chosen path, null when it was cancelled.</summary>
    Task<string?> PickFolderAsync(string title);
}

/// <summary>
/// Shows a short message over the library (bottom-right). Implemented by <see cref="ToastService"/>; the tests use a fake.
/// </summary>
public interface IToastService
{
    /// <summary>Raised on the UI thread when a toast is shown; the shell's host subscribes and shows it.</summary>
    event Action<ToastMessage>? ToastShown;

    /// <summary>
    /// Queues <paramref name="toast"/>. Safe from any thread: the implementation posts to the UI dispatcher. A toast without
    /// actions hides after a while; one with actions stays until it is acted on or closed.
    /// </summary>
    void Show(ToastMessage toast);
}

/// <summary>One message and what the user can do about it. An empty <paramref name="Actions"/> hides by itself.</summary>
/// <param name="Text">The sentence, already localized.</param>
/// <param name="Actions">What the user can do; each runs once and closes the toast.</param>
public sealed record ToastMessage(string Text, IReadOnlyList<ToastAction> Actions);

/// <summary>One button of a <see cref="ToastMessage"/>. <paramref name="Run"/> returns its task so the toast can wait for it.</summary>
public sealed record ToastAction(string Label, Func<Task> Run);