using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.Core.Text;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Core.Folders;

namespace Curio.App.ViewModels;

/// <summary>
/// The import options dialog: it opens while the scan still runs, shows the count and what the user should know, and holds
/// the "send originals to the Recycle Bin" choice. Nothing is saved until <see cref="Remember"/>. UI thread only.
/// </summary>
public sealed partial class ImportOptionsViewModel : ObservableObject
{
    private readonly AppSettingsStore _settings;
    private readonly CancellationTokenSource _cancel = new();
    private readonly TaskCompletionSource _scanFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _error;
    private readonly FolderNode? _openFolder;

    public ImportOptionsViewModel(AppSettingsStore settings, FolderNode? openFolder = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        _openFolder = openFolder;
        var stored = settings.Load();
        DeleteOriginals = stored.DeleteOriginals;
        RecreateFolders = stored.RecreateFolders;
        PutInto = openFolder is not null;
    }

    /// <summary>"Recreate folders in Curio", remembered.</summary>
    [ObservableProperty]
    public partial bool RecreateFolders { get; set; }

    /// <summary>A folder was chosen or dropped, which the scan tells.</summary>
    public bool OffersRecreate => Scan is { HasFolders: true };

    /// <summary>"Put into &lt;folder&gt;": on whenever it is offered, and not remembered.</summary>
    [ObservableProperty]
    public partial bool PutInto { get; set; }

    /// <summary>A folder was open when the import was asked for.</summary>
    public bool OffersPutInto => _openFolder is not null;

    public string PutIntoText => _openFolder is null ? ""
        : string.Format(CultureInfo.CurrentCulture, Strings.ImportPutInto, DisplayText.SanitizeName(_openFolder.Name));

    /// <summary>The folder the files go into or below; null: as if none were open.</summary>
    public long? Into => PutInto ? _openFolder?.Id : null;

    /// <summary>Raised once, when the import is cancelled; the dialog closes.</summary>
    public event Action? Cancelled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText))]
    public partial int FoundCount { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(CanImport))]
    public partial bool Scanning { get; private set; } = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeNotes))]
    public partial bool DeleteOriginals { get; set; }

    /// <summary>The finished scan, or null.</summary>
    public ImportScan? Scan { get; private set; }

    public CancellationToken CancellationToken => _cancel.Token;

    public bool IsCancelled => _cancel.IsCancellationRequested;

    /// <summary>Completes when the scan finished, failed or was cancelled.</summary>
    public Task ScanFinished => _scanFinished.Task;

    public bool CanImport => !Scanning && !IsCancelled && Scan is { Files.Count: > 0 };

    public string CountText => Scanning
        ? FoundCount == 1 ? Strings.ImportScanningOne : string.Format(CultureInfo.CurrentCulture, Strings.ImportScanning, FoundCount)
        : FoundCount == 1
            ? Strings.ImportFoundOne
            : string.Format(CultureInfo.CurrentCulture, Strings.ImportFound, FoundCount);

    /// <summary>Why some originals will stay where they are; only while they would be recycled.</summary>
    public IReadOnlyList<string> VolumeNotes
    {
        get
        {
            if (!DeleteOriginals || Scan is not { } scan) return [];
            var notes = new List<string>(3);
            if (scan.VolumeStates.ContainsKey(RecycleVolumeState.NoRecycleBin)) notes.Add(Strings.ImportNoteNoRecycleBin);
            if (scan.VolumeStates.ContainsKey(RecycleVolumeState.TurnedOff)) notes.Add(Strings.ImportNoteRecycleBinOff);
            if (scan.VolumeStates.ContainsKey(RecycleVolumeState.Unknown)) notes.Add(Strings.ImportNoteRecycleUnknown);
            return notes;
        }
    }

    /// <summary>Unreadable folders, links left alone, files that are the library's own, or why the scan failed.</summary>
    public IReadOnlyList<string> ProblemLines
    {
        get
        {
            var lines = new List<string>(4);
            if (_error is not null) lines.Add(_error);
            if (Scan is { UnreadableFolders: var folders and > 0 })
            {
                lines.Add(folders == 1 ? Strings.ImportUnreadableOne
                    : string.Format(CultureInfo.CurrentCulture, Strings.ImportUnreadable, folders));
            }

            if (Scan is { SkippedLinks: var links and > 0 })
            {
                lines.Add(links == 1 ? Strings.ImportSkippedLinksOne
                    : string.Format(CultureInfo.CurrentCulture, Strings.ImportSkippedLinks, links));
            }

            if (Scan is { InsideLibrary: var inside and > 0 })
            {
                lines.Add(inside == 1 ? Strings.ImportInsideLibraryOne
                    : string.Format(CultureInfo.CurrentCulture, Strings.ImportInsideLibrary, inside));
            }

            return lines;
        }
    }

    /// <summary>The running count; a report that arrives after the scan finished is ignored.</summary>
    public void ReportFound(int count)
    {
        if (Scanning) FoundCount = count;
    }

    public void Complete(ImportScan scan)
    {
        ArgumentNullException.ThrowIfNull(scan);
        if (!Scanning) return;
        Scan = scan;
        Scanning = false;
        FoundCount = scan.Files.Count;
        Finish();
    }

    public void Fail(string message)
    {
        if (!Scanning) return;
        _error = string.Format(CultureInfo.CurrentCulture, Strings.ImportScanFailed, DisplayText.SanitizeName(message));
        Scanning = false;
        Finish();
    }

    /// <summary>Stops the scan and closes the dialog. Safe to call twice.</summary>
    public void Cancel()
    {
        if (IsCancelled) return;
        _cancel.Cancel();
        Scanning = false;
        Finish();
        Cancelled?.Invoke();
    }

    /// <summary>
    /// Saves the checkbox for the next import and returns the value saved, which is the one the import must use.
    /// </summary>
    public bool Remember()
    {
        var delete = DeleteOriginals;
        try
        {
            var settings = _settings.Load();
            var recreate = OffersRecreate ? RecreateFolders : settings.RecreateFolders;
            if (settings.DeleteOriginals != delete || settings.RecreateFolders != recreate)
                _settings.Save(settings with { DeleteOriginals = delete, RecreateFolders = recreate });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The import option could not be saved: {e.Message}");
        }

        return delete;
    }

    private void Finish()
    {
        OnPropertyChanged(nameof(VolumeNotes));
        OnPropertyChanged(nameof(ProblemLines));
        OnPropertyChanged(nameof(OffersRecreate));
        OnPropertyChanged(nameof(CanImport));
        _scanFinished.TrySetResult();
    }
}
