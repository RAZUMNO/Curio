using System.Diagnostics;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.Core.Import;
using Curio.Core.Text;
using Curio.Core.Thumbs;
using Curio.Data.Queries;

namespace Curio.App.ViewModels;

/// <summary>What the preview is of.</summary>
public enum PreviewState { Nothing, One, Several }

/// <summary>
/// The picture and the name of the selected file, or how many are selected. From one file to another the name and the
/// picture change together, so that nothing blinks; a picture that takes long leaves the mat under the new name. The small
/// thumbnail shows as soon as it is read; the large one replaces it once the selection has rested, so that a held arrow key makes none. Videos and
/// animations show a still: their thumbnails. Reading and decoding happen off the UI thread; a newer selection cancels
/// the one before, and a late picture is let go unseen. The bitmaps are its own: one is disposed as soon as another has
/// taken its place. Public members are for the UI thread.
/// </summary>
public sealed partial class PreviewViewModel : ObservableObject
{
    private static readonly TimeSpan Rest = TimeSpan.FromMilliseconds(150);

    /// <summary>How long the file before stays while the new one's picture is read, once its name is known.</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(100);

    private readonly UiContext _ui;
    private readonly Func<long, CancellationToken, Task<TileInfo?>> _info;
    private readonly Func<long, ThumbKind, CancellationToken, Task<EncodedThumb?>> _thumb;
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _cts;
    private Task _loading = Task.CompletedTask;
    private int _version;      // of the latest thing asked for
    private long? _fileId;     // the file shown or being read
    private long? _shownId;    // the file whose name and picture are on screen: the one before, while the next is read
    private long[] _stackIds = [];   // the files whose pictures are stacked
    private bool _large;       // its large picture is shown
    private bool _closed;
    private bool _onScreen = true;

    public PreviewViewModel(LibraryHost host, UiContext ui)
        : this(ui, async (id, ct) => (await FileQueries.GetTilesAsync(host.Session.Db, [id], ct).ConfigureAwait(false)).FirstOrDefault(),
            (id, kind, ct) => host.Thumbs.GetAsync(id, kind, ct))
    {
        ArgumentNullException.ThrowIfNull(host);
    }

    /// <param name="info">Called on a worker thread, as <paramref name="thumb"/> is.</param>
    internal PreviewViewModel(UiContext ui, Func<long, CancellationToken, Task<TileInfo?>> info,
        Func<long, ThumbKind, CancellationToken, Task<EncodedThumb?>> thumb)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        _info = info;
        _thumb = thumb;
    }

    [ObservableProperty]
    public partial PreviewState State { get; private set; }

    /// <summary>The one selected file's picture; null while it is read, and for a file without one.</summary>
    [ObservableProperty]
    public partial Bitmap? Picture { get; private set; }

    /// <summary>The longest side of the file itself, past which its picture is not enlarged; 0 when there is no such limit.</summary>
    [ObservableProperty]
    public partial int LongestSide { get; private set; }

    /// <summary>The icon of a file that has no picture (a key of the theme's icons), else null.</summary>
    [ObservableProperty]
    public partial string? PlaceholderIcon { get; private set; }

    /// <summary>The file's first name with its ending.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasName), nameof(ShortName))]
    public partial string? FileName { get; private set; }

    /// <summary>The name without its ending, for a theme that shows it apart; the whole name when nothing is left.</summary>
    public string? ShortName => FileName is { } name && DisplayText.SplitName(name).Stem is var stem
        && !string.IsNullOrWhiteSpace(stem) ? stem : FileName;

    /// <summary>The file's ending in capitals ("GIF"), by what it is stored as; null when it has none.</summary>
    [ObservableProperty]
    public partial string? Kind { get; private set; }

    /// <summary>The pictures of several selected files: the first three, less those that have none.</summary>
    [ObservableProperty]
    public partial IReadOnlyList<Bitmap> Stack { get; private set; } = [];

    /// <summary>"40 files" while several are selected.</summary>
    [ObservableProperty]
    public partial string? CountText { get; private set; }

    public bool HasName => FileName is not null;

    internal ThemeService Themes => _ui.Themes;

    /// <summary>How a bitmap is let go (tests record it).</summary>
    internal Action<Bitmap> Release { get; init; } = b => b.Dispose();

    /// <summary>Completes when nothing is being read any more.</summary>
    internal Task Idle => Task.WhenAll(_running);

    /// <summary>
    /// Whether the preview can be seen: while it cannot, no picture is read, so that none is made for nobody. What was
    /// asked meanwhile is read when it comes back.
    /// </summary>
    public bool IsOnScreen
    {
        get => _onScreen;
        set
        {
            if (_onScreen == value) return;
            _onScreen = value;
            if (_closed) return;
            if (value) Load();
            else Cancel();
        }
    }

    /// <summary>Shows the selection. The same file asked for again keeps its picture; only its name is read again.</summary>
    public void Show(IReadOnlyList<long> selected, long? focused)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (_closed) return;
        if (selected.Count != 1)
        {
            // Only the first three, however many there are.
            long[] stack = [.. Enumerable.Range(0, Math.Min(selected.Count, 3)).Select(i => selected[i])];
            var same = stack.Length > 0 && stack.AsSpan().SequenceEqual(_stackIds);
            if (!same) Forget();
            State = selected.Count == 0 ? PreviewState.Nothing : PreviewState.Several;
            CountText = selected.Count == 0 ? null : GridViewModel.Count(selected.Count);
            if (same) return;
            _stackIds = stack;
            Load();
            return;
        }

        if (_fileId == selected[0])
        {
            if (_loading.IsCompleted) Load();
            return;
        }

        // From one file in sight to another, what shows stays until the new one is there.
        if (State == PreviewState.One && _onScreen && _fileId is not null)
        {
            Cancel();
            _large = false;
        }
        else Forget();

        _fileId = selected[0];
        CountText = null;
        State = PreviewState.One;
        Load();
    }

    /// <summary>The file has a new thumbnail: the picture shown stays until the new one is there.</summary>
    public void Refresh(long fileId)
    {
        if (_closed || _fileId != fileId && !_stackIds.Contains(fileId)) return;
        _large = false;
        Load();
    }

    /// <summary>Tries again for a file that showed no picture (the files folder is back).</summary>
    public void Reload()
    {
        if (_closed || _large) return;
        Load();
    }

    /// <summary>Lets go of the pictures, and completes when what was being read let go of the library.</summary>
    public Task CloseAsync()
    {
        _closed = true;
        Forget();
        return Idle;
    }

    private void Cancel()
    {
        _version++;
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _loading = Task.CompletedTask;
    }

    private void Forget()
    {
        Cancel();
        _fileId = null;
        _shownId = null;
        _stackIds = [];
        SetStack([]);
        _large = false;
        SetPicture(null);
        PlaceholderIcon = null;
        FileName = null;
        Kind = null;
        LongestSide = 0;
    }

    // Reads what is asked for, if anybody can see it.
    private void Load()
    {
        if (!_onScreen || _fileId is null && _stackIds.Length == 0) return;
        Cancel();
        _cts = new CancellationTokenSource();
        _loading = _fileId is { } id ? LoadAsync(id, _version, _large, _shownId != id && FileName is not null, _cts.Token) : LoadStackAsync(_stackIds, _version, _cts.Token);
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(_loading);
    }

    // Never throws. With "holds", another file is on screen and stays until this one's picture is read.
    private async Task LoadAsync(long id, int version, bool shown, bool holds, CancellationToken ct)
    {
        try
        {
            var rest = Wait(Rest, ct);
            var info = await Task.Run(() => _info(id, ct), ct).ConfigureAwait(false);
            if (info is null)
            {
                Post(version, () => Unshow(id));
                return;
            }

            var icon = $"Placeholder{TileBadges.PlaceholderFor(info)}Geometry";
            var name = info.Name is { } first ? NameText.Of(first) : null;
            var kind = info.Ext is { Length: > 0 } ext ? ext.ToUpperInvariant() : null;
            // A drawing has no size of its own to stop at.
            var longest = TileBadges.KindOf(info.Mime, info.FrameCount) == TilePlaceholder.Vector
                ? 0
                : Math.Max(info.Width ?? 0, info.Height ?? 0);
            void Name()
            {
                var other = _shownId != id;
                _shownId = id;
                FileName = name;
                Kind = kind;
                LongestSide = longest;
                if (!other) return;
                PlaceholderIcon = null;
                SetPicture(null);
            }

            if (info.State != DecodeState.Ok)
            {
                Post(version, () =>
                {
                    Name();
                    SetPicture(null);
                    PlaceholderIcon = icon;
                });
                return;
            }

            // The large picture already shows: a reading of the same file changes only its name.
            if (shown)
            {
                Post(version, Name);
                return;
            }

            if (!holds) Post(version, Name);
            var reading = ReadAsync(id, ThumbKind.T256, ct);
            if (holds && await Task.WhenAny(reading, Wait(Hold, ct)).ConfigureAwait(false) != reading) Post(version, Name);
            if (await reading.ConfigureAwait(false) is not { } small)
            {
                Post(version, () =>
                {
                    Name();
                    if (Picture is null) PlaceholderIcon = icon;
                });
                return;
            }

            Offer(version, small, large: false, () =>
            {
                _shownId = id;
                FileName = name;
                Kind = kind;
                LongestSide = longest;
            });
            await rest.ConfigureAwait(false);
            if (await ReadAsync(id, ThumbKind.T768, ct).ConfigureAwait(false) is { } large) Offer(version, large, large: true);
        }
        catch (Exception e) when (e is not OutOfMemoryException && ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The preview of file {id} could not be read: {e.Message}");
            Post(version, () => Unshow(id));
        }
    }

    // A wait whose end nobody may look at.
    private Task Wait(TimeSpan time, CancellationToken ct)
    {
        var wait = _ui.Delay(time, ct);
        _ = wait.ContinueWith(t => t.Exception, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);   // observed, also when it is never awaited
        return wait;
    }

    // Nothing is known of the file: what is left of the one before does not stand for it.
    private void Unshow(long id)
    {
        if (_shownId == id) return;
        _shownId = null;
        FileName = null;
        Kind = null;
        LongestSide = 0;
        PlaceholderIcon = null;
        SetPicture(null);
    }

    // Never throws. The small thumbnails of the files, shown together once all are read.
    private async Task LoadStackAsync(long[] ids, int version, CancellationToken ct)
    {
        var pictures = new List<Bitmap>();
        try
        {
            string? icon = null;
            foreach (var id in ids)
            {
                var info = await Task.Run(() => _info(id, ct), ct).ConfigureAwait(false);
                if (info is null) continue;
                icon ??= $"Placeholder{TileBadges.PlaceholderFor(info)}Geometry";
                if (info.State == DecodeState.Ok && await ReadAsync(id, ThumbKind.T256, ct).ConfigureAwait(false) is { } picture)
                    pictures.Add(picture);
            }

            _ui.Dispatcher.Post(() =>
            {
                if (version != _version || _closed)
                {
                    foreach (var picture in pictures) picture.Dispose();   // nothing ever showed them
                    return;
                }

                PlaceholderIcon = pictures.Count == 0 ? icon : null;
                SetStack(pictures);
            });
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException && ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The preview of {ids.Length} files could not be read: {e.Message}");
        }

        foreach (var picture in pictures) picture.Dispose();
    }

    private Task<Bitmap?> ReadAsync(long id, ThumbKind kind, CancellationToken ct) => Task.Run(async () =>
    {
        if (await _thumb(id, kind, ct).ConfigureAwait(false) is not { } thumb) return null;
        ct.ThrowIfCancellationRequested();
        using var stream = new MemoryStream(thumb.Data, writable: false);
        return new Bitmap(stream);
    }, ct);

    private void Offer(int version, Bitmap picture, bool large, Action? with = null) => _ui.Dispatcher.Post(() =>
    {
        if (version != _version || _closed)
        {
            picture.Dispose();   // nothing ever showed it
            return;
        }

        with?.Invoke();
        _large = large;
        PlaceholderIcon = null;
        SetPicture(picture);
    });

    private void Post(int version, Action action) => _ui.Dispatcher.Post(() =>
    {
        if (version == _version && !_closed) action();
    });

    private void SetStack(IReadOnlyList<Bitmap> stack)
    {
        var old = Stack;
        if (old.Count == 0 && stack.Count == 0) return;
        Stack = stack;
        foreach (var picture in old) Release(picture);
    }

    // The new one is bound before the old one goes; a frame already being drawn holds its own reference.
    private void SetPicture(Bitmap? picture)
    {
        var old = Picture;
        Picture = picture;
        if (old is not null && !ReferenceEquals(old, picture)) Release(old);
    }
}
