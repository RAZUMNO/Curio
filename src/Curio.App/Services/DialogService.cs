using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Data.Library;

namespace Curio.App.Services;

/// <summary>
/// The real <see cref="IDialogService"/>: Avalonia's storage provider for the pickers, <see cref="ConfirmDialog"/> for
/// questions and <see cref="ImportOptionsDialog"/> before an import. The owner window is read when a dialog opens (the shell builds this before the window exists).
/// </summary>
public sealed class DialogService(Func<Window?> owner, IToastService? toasts = null) : IDialogService
{
    public async Task<bool> ConfirmAsync(string title, string message, string confirmText, bool cancelByDefault = false, bool danger = false)
    {
        var window = Top();
        if (window is null) return false;
        var dialog = new ConfirmDialog(title, message, confirmText, cancelByDefault, danger);
        return await dialog.ShowDialog<bool>(window);
    }

    public async Task<bool> AskFontAsync(FontQuestion question) =>
        Top() is { } window && await new ConfirmDialog(question).ShowDialog<bool>(window);

    public async Task<IReadOnlyList<string>> PickFilesAsync()
    {
        var provider = Top()?.StorageProvider;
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
        var provider = Top()?.StorageProvider;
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

    public async Task<bool> ShowTagNameAsync(TagNameDialogViewModel vm) =>
        Top() is { } window && !vm.IsClosed && await new TagNameDialog { DataContext = vm }.ShowDialog<bool>(window);

    public async Task<bool> ShowFolderNameAsync(FolderNameViewModel vm) =>
        Top() is { } window && !vm.IsClosed && await new TagNameDialog { DataContext = vm }.ShowDialog<bool>(window);

    public async Task<bool> ShowFolderPickerAsync(FolderPickerViewModel vm) =>
        Top() is { } window && !vm.IsClosed && await new FolderPickerDialog { DataContext = vm }.ShowDialog<bool>(window);

    public async Task ShowExportAsync(ExportViewModel vm)
    {
        if (Top() is { } window && !vm.IsClosed) await new ExportDialog { DataContext = vm }.ShowDialog(window);
    }

    public async Task<bool> ShowUnusedTagsAsync(UnusedTagsViewModel vm) =>
        Top() is { } window && !vm.IsClosed && await new UnusedTagsDialog { DataContext = vm }.ShowDialog<bool>(window);

    public async Task<BackupFile?> PickBackupAsync(RestoreBackupViewModel vm) =>
        Top() is { } window ? await new RestoreBackupDialog { DataContext = vm }.ShowDialog<BackupFile?>(window) : null;

    public async Task ShowSettingsAsync(SettingsViewModel vm)
    {
        if (Top() is { } window) await new SettingsWindow { DataContext = vm }.ShowDialog(window);
    }

    public async Task ShowMakeThumbnailAsync(MakeThumbnailViewModel vm)
    {
        if (Top() is { } window) await new MakeThumbnailWindow { DataContext = vm }.ShowDialog(window);
    }

    public async Task ShowRelocateAsync(RelocateViewModel vm)
    {
        if (Top() is { } window) await new RelocateDialog { DataContext = vm }.ShowDialog(window);
    }

    public async Task ShowMoveProgressAsync(MoveFilesRootViewModel vm)
    {
        if (Top() is { } window) await new MoveFilesRootDialog { DataContext = vm }.ShowDialog(window);
    }

    // The dialog on top, so that a question or a picker asked from a dialog belongs to it.
    private Window? Top()
    {
        var window = owner();
        while (window is not null && window.OwnedWindows.LastOrDefault(w => w.IsVisible) is { } child) window = child;
        return window;
    }

    public async Task<bool> ShowImportOptionsAsync(ImportOptionsViewModel vm)
    {
        var window = owner();
        if (window is null || vm.IsCancelled) return false;
        var dialog = new ImportOptionsDialog { DataContext = vm };
        return await dialog.ShowDialog<bool>(window);
    }
}
