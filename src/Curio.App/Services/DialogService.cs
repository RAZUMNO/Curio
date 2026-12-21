using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Curio.App.Resources;
using Curio.App.Views;

namespace Curio.App.Services;

/// <summary>
/// The app's <see cref="IDialogService"/>: the platform's folder and file pickers, and the small confirm window
/// <see cref="ConfirmDialog"/>. Paths come from <see cref="IStorageItem.TryGetLocalPath"/>; an item without one (a cloud
/// placeholder that cannot be resolved) is skipped and counted in <see cref="Skipped"/>, and the caller turns that count into
/// a toast.
/// </summary>
public sealed class DialogService : IDialogService
{
    /// <summary>How many of the picked items had no local path and were skipped.</summary>
    public int Skipped { get; private set; }

    /// <summary>
    /// Asks in a small window that is modal to the main window, so nothing behind it can be pressed twice while it is up.
    /// </summary>
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var owner = CurrentWindow() ?? throw new InvalidOperationException(Strings.CommonNoWindow);
        return await ConfirmDialog.AskAsync(owner, title, message, confirmText);
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var storage = Storage();
        var items = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.OpenFilesTitle,
            AllowMultiple = true,
        });
        return LocalPaths(items);
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var storage = Storage();
        var items = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = title, AllowMultiple = false });
        return LocalPaths(items).FirstOrDefault();
    }

    private IStorageProvider Storage() =>
        (TopLevel.GetTopLevel(CurrentWindow() ?? throw new InvalidOperationException(Strings.CommonNoWindow))
            ?? throw new InvalidOperationException(Strings.CommonNoWindow)).StorageProvider;

    private IReadOnlyList<string> LocalPaths(IReadOnlyList<IStorageItem> items)
    {
        var paths = new List<string>(items.Count);
        var skipped = 0;
        foreach (var item in items)
        {
            if (item.TryGetLocalPath() is { } path) paths.Add(path);
            else skipped++;
        }

        Skipped = skipped;
        return paths;
    }

    private static Window? CurrentWindow() =>
        Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop
            ? desktop.MainWindow
            : null;
}