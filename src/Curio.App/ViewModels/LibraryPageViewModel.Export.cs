using CommunityToolkit.Mvvm.Input;
using Curio.App.Services;

namespace Curio.App.ViewModels;

/// <summary>"Export…" from the grid (the selection) and from a folder's menu.</summary>
public sealed partial class LibraryPageViewModel
{
    private ExportViewModel? _export;

    private void StartExport(GridViewModel grid, FolderTreeViewModel folders)
    {
        var command = new RelayCommand(() => _ = ShowExportAsync(new ExportSource(grid.SelectedIds(), null)),
            () => !grid.IsTrashView && grid.Selection.Count > 0);
        grid.ExportCommand = command;
        grid.Selection.SelectionChanged += (_, _) => command.NotifyCanExecuteChanged();
        grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GridViewModel.IsTrashView)) command.NotifyCanExecuteChanged();
        };
        folders.ExportRequested += folder => _ = ShowExportAsync(new ExportSource(null, folder));
    }

    /// <summary>Shows the export dialog; completes when it closed.</summary>
    internal async Task ShowExportAsync(ExportSource source)
    {
        if (Host is not { } host || _export is not null || _closing.IsCancellationRequested) return;
        var export = _export = new ExportViewModel(host, Ui, source);
        export.Started += batch =>
        {
            Jobs?.ExportStarted(batch);
            RightPane.SelectedTab = RightPaneTab.Jobs;
        };
        try
        {
            await Ui.Dialogs.ShowExportAsync(export);
        }
        finally
        {
            await export.CloseAsync();
            _export = null;
        }
    }

    /// <summary>The library is closing: closes the export dialog and waits for what it does.</summary>
    internal Task CloseExportAsync() => _export?.CloseAsync() ?? Task.CompletedTask;
}
