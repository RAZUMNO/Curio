using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Folders;
using Curio.Core.Text;

namespace Curio.App.ViewModels;

/// <summary>
/// Every way to import into the open library: Add files…, Add folder…, Ctrl+V and drag and drop all end in the options
/// dialog and, when it is accepted, one batch of jobs. After <see cref="CloseAsync"/> (the library is closing) none of
/// them does anything. UI thread only.
/// </summary>
public sealed partial class ImportCommandsViewModel : ObservableObject
{
    private readonly UiContext _ui;
    private readonly RightPaneViewModel _rightPane;
    private readonly ImportSources _sources;
    private readonly JobsViewModel? _jobs;
    private ImportOptionsViewModel? _options;
    private Task _enqueuing = Task.CompletedTask;
    private bool _choosing;
    private bool _closed;

    public ImportCommandsViewModel(LibraryHost host, UiContext ui, RightPaneViewModel rightPane, JobsViewModel? jobs = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(rightPane);
        _ui = ui;
        _rightPane = rightPane;
        _sources = new ImportSources(host);
        _jobs = jobs;
    }

    /// <summary>The folder the page shows, which an import offers to put its files into; null: none.</summary>
    internal Func<FolderNode?>? OpenFolder { get; set; }

    [RelayCommand]
    private Task AddFiles() => ImportAsync(_ui.Dialogs.PickFilesAsync);

    [RelayCommand]
    private Task AddFolder() => ImportAsync(async () =>
        await _ui.Dialogs.PickFolderAsync(Strings.ImportFolderTitle) is { } folder ? [folder] : []);

    [RelayCommand]
    private Task Paste() => ImportAsync(_ui.Clipboard.GetFilesAsync);

    /// <summary>
    /// Imports <paramref name="paths"/> (files and folders) through the options dialog. An empty string stands for an item
    /// that has no local path.
    /// </summary>
    public Task ImportPathsAsync(IReadOnlyList<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return ImportAsync(() => Task.FromResult(paths));
    }

    /// <summary>
    /// The library is closing: cancels an open dialog and its scan, turns the entry points off, and completes when a batch
    /// that is already being enqueued is in.
    /// </summary>
    public Task CloseAsync()
    {
        _closed = true;
        _options?.Cancel();
        return _enqueuing;
    }

    // One choice at a time: a picker or a dialog that is open makes further requests do nothing.
    private async Task ImportAsync(Func<Task<IReadOnlyList<string>>> choose)
    {
        if (_closed || _choosing) return;
        _choosing = true;
        ImportScan scan;
        bool delete, recreate;
        long? into;
        try
        {
            var open = OpenFolder?.Invoke();   // the folder that was open when the user asked
            var paths = await choose();
            if (_closed) return;
            var usable = paths.Where(p => !string.IsNullOrEmpty(p)).ToArray();
            ToastSkipped(paths.Count - usable.Length);
            if (usable.Length == 0) return;

            var options = new ImportOptionsViewModel(_ui.AppSettings, open);
            _options = options;
            _ = ScanAsync(options, usable);
            var accepted = await _ui.Dialogs.ShowImportOptionsAsync(options);
            if (!accepted || _closed || !options.CanImport)
            {
                options.Cancel();
                return;
            }

            scan = options.Scan!;
            delete = options.Remember();
            (recreate, into) = (options.RecreateFolders, options.Into);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            _options?.Cancel();
            Failed(e, Strings.ToastImportFailed);
            return;
        }
        finally
        {
            _options = null;
            _choosing = false;
        }

        var enqueue = EnqueueAsync(scan, delete, recreate, into);
        _enqueuing = Task.WhenAll(_enqueuing, enqueue);
        await enqueue;
    }

    // Never throws: nothing waits for it after a cancel.
    private async Task ScanAsync(ImportOptionsViewModel options, IReadOnlyList<string> paths)
    {
        try
        {
            // Progress<T> posts to the thread that creates it: the UI thread.
            options.Complete(await _sources.ScanAsync(paths, new Progress<int>(options.ReportFound), options.CancellationToken));
        }
        catch (OperationCanceledException)
        {
            // the dialog was closed
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Import: the scan failed: {e}");
            options.Fail(e.Message);
        }
    }

    private async Task EnqueueAsync(ImportScan scan, bool delete, bool recreate, long? into)
    {
        try
        {
            await _sources.EnqueueAsync(scan, delete, _jobs is null ? null : _jobs.TrackEnqueue, recreate, into);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Jobs go in slices: those before the failure run, so the Jobs tab is shown all the same.
            Failed(e, Strings.ToastImportPartial);
        }

        _rightPane.SelectedTab = RightPaneTab.Jobs;
    }

    private void Failed(Exception e, string format)
    {
        Trace.TraceWarning($"Import failed: {e}");
        _ui.Toasts.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, format, DisplayText.SanitizeName(e.Message)), []));
    }

    private void ToastSkipped(int skipped)
    {
        if (skipped <= 0) return;
        var text = skipped == 1 ? Strings.ToastFileSkippedOne : string.Format(CultureInfo.CurrentCulture, Strings.ToastFilesSkipped, skipped);
        _ui.Toasts.Show(new ToastMessage(text, []));
    }
}
