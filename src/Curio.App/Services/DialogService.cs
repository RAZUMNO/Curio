using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;

namespace Curio.App.Services;

/// <summary>
/// The real <see cref="IDialogService"/>: Avalonia's storage provider for the pickers, <see cref="ConfirmDialog"/> for
/// questions and <see cref="ImportOptionsDialog"/> before an import. The owner window is read when a dialog opens (the shell builds this before the window exists).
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
        return [.. items.Select(AvaloniaClipboardFiles.LocalPath)];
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
        if (folders.Count == 0) return null;
        if (AvaloniaClipboardFiles.LocalPath(folders[0]) is { Length: > 0 } path) return path;
        toasts?.Show(new ToastMessage(Strings.ToastFileSkippedOne, []));
        return null;
    }

    public async Task<bool> ShowImportOptionsAsync(ImportOptionsViewModel vm)
    {
        var window = owner();
        if (window is null || vm.IsCancelled) return false;
        var dialog = new ImportOptionsDialog { DataContext = vm };
        return await dialog.ShowDialog<bool>(window);
    }
}
