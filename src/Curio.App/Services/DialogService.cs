using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Curio.App.Resources;
using Curio.App.Views;

namespace Curio.App.Services;

/// <summary>
/// The real <see cref="IDialogService"/>: Avalonia's storage provider for the pickers and <see cref="ConfirmDialog"/> for
/// questions. The owner window is read when a dialog opens (the shell builds this before the window exists).
/// </summary>
public sealed class DialogService(Func<Window?> owner, IToastService? toasts = null) : IDialogService
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        var window = owner();
        if (window is null) return false;
        var dialog = new ConfirmDialog(title, message, confirmText);
        return await dialog.ShowDialog<bool>(window);
    }

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var provider = owner()?.StorageProvider;
        if (provider is null) return [];
        var items = await provider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Strings.PickFilesTitle,
            AllowMultiple = true,
        });
        var paths = new List<string>(items.Count);
        var skipped = 0;
        foreach (var item in items)
        {
            if (LocalPath(item) is { } path) paths.Add(path);
            else skipped++;
        }

        if (skipped > 0)
        {
            toasts?.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.ToastFilesSkipped, skipped), []));
        }

        return paths;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        var provider = owner()?.StorageProvider;
        if (provider is null) return null;
        var folders = await provider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
        });
        return folders.Count == 0 ? null : LocalPath(folders[0]);
    }

    // Only items on the local file system have a path the library can use (cloud placeholders, virtual folders have none).
    private static string? LocalPath(IStorageItem item)
    {
        try
        {
            return item.TryGetLocalPath() is { Length: > 0 } path ? path : null;
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            Trace.TraceWarning($"The picked item has no local path: {e.Message}");
            return null;
        }
    }
}
