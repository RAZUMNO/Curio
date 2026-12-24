using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Text;
using Curio.Data.Queries;

namespace Curio.App.ViewModels;

/// <summary>A labelled value of the shown file.</summary>
public sealed record InspectorRow(string Label, string Value);

/// <summary>An arrival name; <see cref="RealType"/> says the file's own extension when the name's differs.</summary>
public sealed record InspectorName(string Name, string? RealType);

/// <summary>A known hash of the shown file.</summary>
public sealed record InspectorHash(string Algorithm, string ShortHex, string Hex, string Status, IAsyncRelayCommand CopyCommand)
{
    public string Title => string.Format(CultureInfo.CurrentCulture, Strings.InspectorHashShort, Algorithm, ShortHex);

    public string CopyName => string.Format(CultureInfo.CurrentCulture, Strings.InspectorCopyName, Algorithm);
}

/// <summary>
/// The Info tab: the details of the one selected file, or how many are selected and how large they are. Reading happens
/// off the UI thread; a newer <see cref="Show"/> cancels the one before, and a late result is dropped where it would be
/// applied. After <see cref="CloseAsync"/> (the library is closing) it does nothing. Public members are for the UI thread.
/// </summary>
public sealed partial class InspectorViewModel : ObservableObject
{
    private const int ShortHexLength = 12;

    private readonly UiContext _ui;
    private readonly Func<long, CancellationToken, Task<FileDetails?>> _details;
    private readonly Func<IReadOnlyList<long>, CancellationToken, Task<long>> _totalSize;
    private readonly TimeZoneInfo _zone;
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _cts;
    private int _version;          // of the latest thing asked for
    private long? _fileId;         // the file shown or being read
    private long[]? _many;         // the selection counted or being summed
    private FileDetails? _shown;   // what the rows were made from
    private bool _closed;

    public InspectorViewModel(LibraryHost host, UiContext ui)
        : this(ui, (id, ct) => FileQueries.GetDetailsAsync(host.Session.Db, id, ct),
            (ids, ct) => FileQueries.GetTotalSizeAsync(host.Session.Db, ids, ct))
    {
        ArgumentNullException.ThrowIfNull(host);
    }

    internal InspectorViewModel(UiContext ui, Func<long, CancellationToken, Task<FileDetails?>> details,
        Func<IReadOnlyList<long>, CancellationToken, Task<long>> totalSize, TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        _details = details;
        _totalSize = totalSize;
        _zone = zone ?? TimeZoneInfo.Local;
        Message = Strings.InspectorEmpty;
    }

    /// <summary>The empty text, the number of selected files, or why nothing can be shown; null while a file shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage), nameof(ShowsMessage))]
    public partial string? Message { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTotal))]
    public partial string? TotalText { get; private set; }

    [ObservableProperty]
    public partial bool HasFile { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDecodeNote))]
    public partial string? DecodeNote { get; private set; }

    [ObservableProperty]
    public partial IReadOnlyList<InspectorRow> Rows { get; private set; } = [];

    /// <summary>The facts under "More".</summary>
    [ObservableProperty]
    public partial IReadOnlyList<InspectorRow> MoreRows { get; private set; } = [];

    /// <summary>Several files are selected: the preview says how many, and the facts are their total size.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsMessage))]
    public partial bool IsSeveral { get; private set; }

    /// <summary>"More" is open. It is kept while the app runs.</summary>
    public bool IsMoreOpen
    {
        get => _ui.IsMoreOpen;
        set => SetProperty(_ui.IsMoreOpen, value, open => _ui.IsMoreOpen = open);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNames))]
    public partial IReadOnlyList<InspectorName> Names { get; private set; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHashes))]
    public partial IReadOnlyList<InspectorHash> Hashes { get; private set; } = [];

    public bool HasMessage => Message is not null;

    /// <summary>The message has a place of its own; a count of files stands in the preview instead.</summary>
    public bool ShowsMessage => HasMessage && !IsSeveral;

    public bool HasTotal => TotalText is not null;

    public bool HasDecodeNote => DecodeNote is not null;

    public bool HasNames => Names.Count > 0;

    public bool HasHashes => Hashes.Count > 0;

    /// <summary>Completes when nothing is being read any more.</summary>
    internal Task Idle => Task.WhenAll(_running);

    /// <summary>
    /// Shows the selection. The selection alone decides what shows: a tile can have the keyboard focus without being
    /// selected (after a Del, or a Ctrl+click), and it is then not the file the user picked. The same file asked for again
    /// is read again (it may have changed); the same selection of several files is not summed again.
    /// </summary>
    public void Show(IReadOnlyList<long> selected, long? focused)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (_closed) return;
        switch (selected.Count)
        {
            case 0:
                Restart();
                _fileId = null;
                _many = null;
                Clear(Strings.InspectorEmpty);
                IsSeveral = false;
                break;
            case 1:
                var id = selected[0];
                var ct = Restart();
                // From one file to another, the facts stay until the new ones are read, so that nothing below them jumps.
                // Their copy buttons no longer copy.
                if (_fileId is null) Clear(null);
                _fileId = id;
                _many = null;
                IsSeveral = false;
                Track(ReadFileAsync(id, _version, ct));
                break;
            default:
                if (_many is not null && _many.AsSpan().SequenceEqual(selected as long[] ?? [.. selected])) return;
                var token = Restart();
                _fileId = null;
                _many = [.. selected];
                Clear(string.Format(CultureInfo.CurrentCulture, Strings.InspectorSelected, selected.Count));
                IsSeveral = true;
                Track(ReadTotalAsync(_many, _version, token));
                break;
        }
    }

    /// <summary>Cancels what is being read and completes when it let go of the library.</summary>
    internal Task CloseAsync()
    {
        _closed = true;
        Restart();
        return Idle;
    }

    private CancellationToken Restart()
    {
        _version++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts.Token;
    }

    private void Track(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(task);
    }

    private void Clear(string? message)
    {
        _shown = null;
        HasFile = false;
        Message = message;
        TotalText = null;
        DecodeNote = null;
        Rows = [];
        MoreRows = [];
        Names = [];
        Hashes = [];
    }

    // Never throws.
    private async Task ReadFileAsync(long id, int version, CancellationToken ct)
    {
        try
        {
            var details = await _details(id, ct).ConfigureAwait(false);
            Post(version, () => Apply(details));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The details of file {id} could not be read: {e}");
            Post(version, () => Clear(Strings.InspectorFailed));
        }
    }

    private async Task ReadTotalAsync(long[] ids, int version, CancellationToken ct)
    {
        try
        {
            var total = await _totalSize(ids, ct).ConfigureAwait(false);
            Post(version, () => TotalText = string.Format(CultureInfo.CurrentCulture, Strings.InspectorTotalSize, Size(total)));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The size of {ids.Length} files could not be read: {e}");
        }
    }

    private void Post(int version, Action action) => _ui.Dispatcher.Post(() =>
    {
        if (version == _version && !_closed) action();
    });

    private void Apply(FileDetails? file)
    {
        if (file is null)
        {
            Clear(Strings.InspectorEmpty);
            return;
        }

        // Unchanged: the panel keeps its scroll position and focus.
        if (_shown is { } shown && Same(shown, file)) return;
        _shown = file;
        Message = null;
        TotalText = null;
        DecodeNote = file.DecodeState switch
        {
            DecodeState.Unsupported => Strings.InspectorUnsupported,
            DecodeState.Quarantined => Strings.GridQuarantinedTooltip,
            _ => null,
        };
        (Rows, MoreRows) = RowsOf(file);
        Names = [.. file.Names.Select(n => NameOf(n, file.Ext))];
        Hashes = [.. file.KnownHashes.Select(h => HashOf(file.Id, h))];
        HasFile = true;
    }

    private static bool Same(FileDetails a, FileDetails b) =>
        a with { Names = b.Names, KnownHashes = b.KnownHashes } == b
        && a.Names.SequenceEqual(b.Names) && a.KnownHashes.SequenceEqual(b.KnownHashes);

    // The six facts that stay in sight, and the rest.
    private (List<InspectorRow>, List<InspectorRow>) RowsOf(FileDetails f)
    {
        var culture = CultureInfo.CurrentCulture;
        var rows = new List<InspectorRow> { new(Strings.InspectorType, TypeOf(f)), new(Strings.InspectorSize, Size(f.Size)) };
        if (f is { Width: { } width, Height: { } height })
            rows.Add(new(Strings.InspectorDimensions, string.Format(culture, Strings.InspectorDimensionsValue, width, height)));
        if (f.DurationMs is { } ms) rows.Add(new(Strings.InspectorDuration, TileBadges.Duration(ms)));
        rows.Add(new(Strings.InspectorImported, Local(f.ImportedAt)));
        rows.Add(new(Strings.InspectorStatus, f.Status switch
        {
            "inbox" => Strings.InspectorStatusInbox,
            "archived" => Strings.InspectorStatusArchived,
            _ => Strings.InspectorStatusTrashed,
        }));
        var more = new List<InspectorRow> { new(Strings.InspectorModified, Local(f.ModifiedAt)) };
        if (f.FrameCount is { } frames and > 1) more.Add(new(Strings.InspectorFrames, frames.ToString("N0", culture)));
        if (f.HasAudio is { } audio) more.Add(new(Strings.InspectorAudio, audio ? Strings.CommonYes : Strings.CommonNo));
        return (rows, more);
    }

    private static string TypeOf(FileDetails f)
    {
        var format = TileBadges.KindOf(f.Mime, f.FrameCount) switch
        {
            TilePlaceholder.Image => Strings.InspectorTypeImage,
            TilePlaceholder.Animation => Strings.InspectorTypeAnimation,
            TilePlaceholder.Vector => Strings.InspectorTypeVector,
            TilePlaceholder.Video => Strings.InspectorTypeVideo,
            _ => Strings.InspectorTypeOther,
        };
        return string.Format(CultureInfo.CurrentCulture, format, f.Ext.ToUpperInvariant());
    }

    // 1024-based, as the search's size: units are.
    internal static string Size(long bytes)
    {
        var (format, unit) = bytes < 1L << 20 ? (Strings.InspectorSizeKb, 1L << 10)
            : bytes < 1L << 30 ? (Strings.InspectorSizeMb, 1L << 20)
            : (Strings.InspectorSizeGb, 1L << 30);
        return string.Format(CultureInfo.CurrentCulture, format, (double)bytes / unit);
    }

    private string Local(long unixMs) =>
        TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(unixMs), _zone).ToString("g", CultureInfo.CurrentCulture);

    private static InspectorName NameOf(FileName name, string ext)
    {
        var shown = NameText.Of(name.Name);
        var own = DisplayText.SplitName(DisplayText.SanitizeName(name.Name)).Extension;
        return new(shown, string.Equals(own, ext, StringComparison.OrdinalIgnoreCase)
            ? null
            : string.Format(CultureInfo.CurrentCulture, Strings.InspectorRealType, ext));
    }

    private InspectorHash HashOf(long file, FileHashRow row)
    {
        var algorithm = row.Algo switch
        {
            "sha256" => Strings.InspectorHashSha256,
            "md5" => Strings.InspectorHashMd5,
            _ => Strings.InspectorHashPixel,
        };
        var status = row.Status switch
        {
            "in_library" => Strings.InspectorHashThisFile,
            "same_pixels" => Strings.InspectorHashSamePixels,
            "replaced" => Strings.InspectorHashReplaced,
            "deleted" => Strings.InspectorHashDeleted,
            _ => Strings.InspectorHashSkipped,
        };
        var hex = row.Hex;
        return new(algorithm, hex[..Math.Min(ShortHexLength, hex.Length)], hex, status, new AsyncRelayCommand(() => _fileId == file ? CopyAsync(hex) : Task.CompletedTask));
    }

    private async Task CopyAsync(string hex)
    {
        try
        {
            await _ui.ClipboardText.SetTextAsync(hex);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Another program can hold the Windows clipboard.
            Trace.TraceWarning($"Copying a hash failed: {e.Message}");
            _ui.Toasts.Show(new ToastMessage(Strings.ToastCopyFailed, []));
        }
    }
}
