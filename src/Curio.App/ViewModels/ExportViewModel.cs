using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Export;
using Curio.Data.Export;
using Curio.Data.Import;

namespace Curio.App.ViewModels;

/// <summary>What the export dialog was opened for: the files, in their order, or a folder.</summary>
public sealed record ExportSource(IReadOnlyList<long>? Files, long? Folder);

/// <summary>
/// The export dialog (spec §8.1): the target, the name pattern with a preview, and whether to export. The preview, the size
/// and the checks of the target are read off the UI thread, <see cref="PreviewDelay"/> after the last change; a result that
/// a later change overtook is dropped. <see cref="CloseAsync"/> (the library is closing) closes it and waits for what it
/// still reads. UI thread only.
/// </summary>
public sealed partial class ExportViewModel : ObservableObject
{
    private const int PreviewNames = 5;
    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(200);

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly List<Task> _work = [];
    private CancellationTokenSource _refresh = new();
    private int _generation;
    private bool _something;   // the last preview found files

    public ExportViewModel(LibraryHost host, UiContext ui, ExportSource source)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(source);
        (_host, _ui, Source) = (host, ui, source);
        FreeSpace = host.FreeSpaceAt;
        Pattern = ui.AppSettings.Load().ExportPattern;
        Tokens =
        [
            "{name}", "{rating}", "{number}", "{date}", "{hash}", "{md5}",
            // A built-in token wins over a group of the same name, so such a group is not offered.
            .. host.Tags.Groups.Select(g => g.Name)
                .Where(n => n is not ("" or "name" or "rating" or "number" or "date" or "hash" or "md5"))
                .Select(n => "{" + n + "}"),
        ];
        Refresh();
    }

    public ExportSource Source { get; }

    public bool IsFolder => Source.Folder is not null;

    /// <summary>What can be put into the pattern.</summary>
    public IReadOnlyList<string> Tokens { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial string Target { get; set; } = "";

    [ObservableProperty]
    public partial string Pattern { get; set; }

    [ObservableProperty]
    public partial bool TextFiles { get; set; }

    /// <summary>"Include subfolders", for a folder.</summary>
    [ObservableProperty]
    public partial bool Subfolders { get; set; } = true;

    /// <summary>The first names, below the target.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<string> Preview { get; private set; } = [];

    /// <summary>"12 files, 3.4 MB".</summary>
    [ObservableProperty]
    public partial string? Summary { get; private set; }

    [ObservableProperty]
    public partial string? FreeText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport), nameof(HasPatternError))]
    public partial string? PatternError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport), nameof(HasTargetError))]
    public partial string? TargetError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport), nameof(HasSpaceError))]
    public partial string? SpaceError { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMoving))]
    public partial string? MovingText { get; private set; }

    /// <summary>A change was made whose preview and checks are not shown yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial bool IsPending { get; private set; }

    /// <summary>The export is being started.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    public partial bool IsBusy { get; private set; }

    public bool HasPatternError => PatternError is not null;

    public bool HasTargetError => TargetError is not null;

    public bool HasSpaceError => SpaceError is not null;

    public bool IsMoving => MovingText is not null;

    public bool CanExport => !IsClosed && !IsBusy && !IsPending && _something && Target.Length > 0
        && PatternError is null && TargetError is null && SpaceError is null;

    public bool IsClosed { get; private set; }

    public event Action? Closed;

    /// <summary>The export was enqueued, as this batch.</summary>
    public event Action<long>? Started;

    /// <summary>Test seam: the bytes free where a folder is (worker thread).</summary>
    internal Func<string, long?> FreeSpace { get; set; }

    /// <summary>Test seam: awaited on the worker once a preview was read.</summary>
    internal Func<Task>? Computed { get; set; }

    /// <summary>The reads that have not finished.</summary>
    internal Task Running => Task.WhenAll(_work);

    partial void OnTargetChanged(string value) => Refresh();

    partial void OnPatternChanged(string value) => Refresh();

    partial void OnTextFilesChanged(bool value) => Refresh();

    partial void OnSubfoldersChanged(bool value) => Refresh();

    private readonly OneAtATime _choosing = new();

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task Choose() => _choosing.RunAsync(ChooseFolderAsync);

    private async Task ChooseFolderAsync()
    {
        try
        {
            if (await _ui.Dialogs.PickFolderAsync(Strings.ExportChooseTitle) is { } folder && !IsClosed) Target = folder;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"No folder could be picked: {e}");
            Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message));
        }
    }

    [RelayCommand]
    private void Reset() => Pattern = "{name}";

    public Task ExportAsync()
    {
        if (!CanExport) return Task.CompletedTask;
        var task = StartAsync();
        _work.Add(task);
        return task;
    }

    /// <summary>Closes the dialog without exporting.</summary>
    public void Cancel()
    {
        if (IsClosed) return;
        IsClosed = true;
        _refresh.Cancel();
        Closed?.Invoke();
    }

    /// <summary>Closes the dialog; completes when it has let go of the library.</summary>
    public Task CloseAsync()
    {
        Cancel();
        return Running;
    }

    private ExportRequest Request() => new(Target, Source.Files, Source.Folder, Subfolders, Pattern, TextFiles);

    private void Refresh()
    {
        if (IsClosed) return;
        // At once: Export must never start with a pattern that the job cannot read.
        PatternError = PatternProblemText(Pattern);
        _refresh.Cancel();
        _refresh = new CancellationTokenSource();
        var generation = ++_generation;
        IsPending = true;
        _work.RemoveAll(t => t.IsCompleted);
        _work.Add(RefreshAsync(generation, Request(), _refresh.Token));
    }

    private async Task RefreshAsync(int generation, ExportRequest request, CancellationToken ct)
    {
        try
        {
            await _ui.Delay(PreviewDelay, ct).ConfigureAwait(false);
            var found = await Task.Run(() => ReadAsync(request, ct), ct).ConfigureAwait(false);
            _ui.Dispatcher.Post(() => Show(generation, found));
        }
        catch (OperationCanceledException)
        {
            // overtaken or closed
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Export: the preview could not be made: {e}");
            _ui.Dispatcher.Post(() =>
            {
                if (generation != _generation || IsClosed) return;
                _something = false;
                Preview = [];
                Summary = Strings.ExportPreviewFailed;
                IsPending = false;
            });
        }
    }

    // Worker thread.
    private async Task<Found> ReadAsync(ExportRequest request, CancellationToken ct)
    {
        var problem = request.Target.Length == 0 ? null : _host.CheckExportTarget(request.Target);
        var preview = await _host.Exports.PreviewAsync(request, PreviewNames, ct).ConfigureAwait(false);
        var free = request.Target.Length == 0 || problem is not null ? null : FreeSpace(request.Target);
        var moving = _host.IsMovingFiles;
        if (Computed is { } computed) await computed().ConfigureAwait(false);
        return new Found(problem, preview, free, moving);
    }

    private void Show(int generation, Found found)
    {
        if (generation != _generation || IsClosed) return;
        var (problem, preview, free, moving) = found;
        _something = preview.Files > 0;
        Preview = preview.Names;
        Summary = preview.Files == 0 ? Strings.ExportNothing
            : string.Format(CultureInfo.CurrentCulture, preview.Files == 1 ? Strings.ExportFilesOne : Strings.ExportFilesMany,
                preview.Files, InspectorViewModel.Size(preview.Bytes));
        TargetError = TargetText(problem);
        FreeText = free is { } bytes
            ? string.Format(CultureInfo.CurrentCulture, Strings.ExportFree, InspectorViewModel.Size(bytes))
            : null;
        SpaceError = free is { } left && left < preview.Bytes + DiskFull.ReserveBytes ? Strings.ExportNoSpace : null;
        MovingText = moving ? Strings.ExportAfterMove : null;
        IsPending = false;
        OnPropertyChanged(nameof(CanExport));
    }

    private async Task StartAsync()
    {
        IsBusy = true;
        try
        {
            Remember();
            var start = await _host.ExportAsync(Request());
            if (IsClosed) return;
            if (start.Problem is { } problem)
            {
                TargetError = TargetText(problem);
                return;
            }

            Started?.Invoke(start.BatchId!.Value);
            Toast(start.Wait switch
            {
                ExportWait.Running => Strings.ExportStartsAfterRunning,
                ExportWait.Move => Strings.ExportStartsAfterMove,
                ExportWait.FilesFolder => Strings.ExportStartsAfterFilesFolder,
                ExportWait.Database => Strings.ExportStartsAfterDatabase,
                _ => Strings.ExportStarted,
            });
            Cancel();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The export could not be started: {e}");
            if (!IsClosed) Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void Remember()
    {
        try
        {
            _ui.AppSettings.Update(s => s with { ExportPattern = Pattern });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The setting could not be saved: {e.Message}");
        }
    }

    private string? PatternProblemText(string pattern)
    {
        var groups = _host.Tags.Groups.Select(g => g.Name).ToHashSet(StringComparer.Ordinal);
        if (NamePattern.Parse(pattern, groups).Error is not { } error) return null;
        var format = error.Problem switch
        {
            NamePatternProblem.Empty => Strings.ExportPatternEmpty,
            NamePatternProblem.UnknownToken => Strings.ExportPatternUnknown,
            NamePatternProblem.UnclosedToken => Strings.ExportPatternUnclosedToken,
            NamePatternProblem.UnclosedBracket => Strings.ExportPatternUnclosedBracket,
            NamePatternProblem.StrayBracket => Strings.ExportPatternStray,
            NamePatternProblem.NestedBracket => Strings.ExportPatternNested,
            _ => Strings.ExportPatternTooLong,
        };
        return string.Format(CultureInfo.CurrentCulture, format, error.Text);
    }

    private static string? TargetText(ExportTargetProblem? problem) => problem switch
    {
        null => null,
        ExportTargetProblem.Missing => Strings.ExportTargetMissing,
        ExportTargetProblem.NotAFolder => Strings.ExportTargetNotAFolder,
        ExportTargetProblem.InsideLibrary => Strings.ExportTargetInLibrary,
        _ => Strings.ExportTargetTooLong,
    };

    private void Toast(string text) => _ui.Toasts.Show(new ToastMessage(text, []));

    private sealed record Found(ExportTargetProblem? Problem, ExportPreview Preview, long? Free, bool Moving);
}
