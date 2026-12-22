using System.Diagnostics;
using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Thumbs;
using Curio.Data.Library;
using Curio.Data.Thumbs;

namespace Curio.App.ViewModels;

/// <summary>
/// "Make a thumbnail": a time (video) or a frame (animation) chosen with a slider, with a preview of exactly what the
/// thumbnail would show. The preview follows the slider once it rested for a moment; one is decoded at a time, the newest
/// position wins and the one before it is cancelled. "Use this frame" is offered only while the preview shows the slider's
/// position. <see cref="FinishAsync"/> (the window closed) stops the previews and lets a change in hand finish;
/// <see cref="CloseAsync"/> (the library is closing) cancels that too and closes the window. Public members are for the UI
/// thread.
/// </summary>
public sealed partial class MakeThumbnailViewModel : ObservableObject
{
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(150);
    private const long SecondMs = 1000;
    private const long FineMs = 100;
    private const long EndMarginMs = 100;                       // the very end of a video may have no frame
    private const long LongestMs = 10_000L * 3_600 * SecondMs;  // a longer length is nonsense from the file (10,000 hours)

    private readonly LibraryHost _host;
    private readonly ThumbnailService _thumbs;
    private readonly UiContext _ui;
    private readonly long _fileId;
    private readonly CancellationTokenSource _closing = new();
    private readonly SemaphoreSlim _oneDecode = new(1);
    private readonly Lock _lock = new();
    private readonly List<Task> _work = [];
    private CancellationTokenSource? _previewing;
    private long[] _starts = [];   // an animation's frame start times
    private long? _durationMs;
    private long _position;
    private long _shownAt;         // the time the shown preview was rendered at
    private int _version;          // of the latest position asked for
    private int _shownVersion = -1;
    private bool _loaded;
    private bool _applying;
    private bool _dismissed;       // the window is gone: no more previews
    private bool _closed;          // the library is closing

    public MakeThumbnailViewModel(LibraryHost host, UiContext ui, long fileId)
        : this(host, ui, fileId, (host ?? throw new ArgumentNullException(nameof(host))).Thumbs)
    {
    }

    internal MakeThumbnailViewModel(LibraryHost host, UiContext ui, long fileId, ThumbnailService thumbs)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(thumbs);
        _host = host;
        _thumbs = thumbs;
        _ui = ui;
        _fileId = fileId;
        Message = Strings.ThumbLoading;
        UseCommand = new AsyncRelayCommand(() => ApplyAsync(_shownAt), () => CanUse);
        ResetCommand = new AsyncRelayCommand(() => ApplyAsync(null), () => CanReset);
        Track(LoadAsync(_closing.Token));
    }

    /// <summary>The window is to close: the change was made, or the library is closing.</summary>
    public event Action? CloseRequested;

    /// <summary>The file has new stored thumbnails.</summary>
    public event Action<long>? Applied;

    public IAsyncRelayCommand UseCommand { get; }

    public IAsyncRelayCommand ResetCommand { get; }

    public bool IsAnimation { get; private set; }

    /// <summary>The last position: a video's length in milliseconds, or an animation's last frame.</summary>
    public long Maximum { get; private set; }

    public double SliderMaximum => Maximum;

    /// <summary>False when there is only one frame to choose.</summary>
    public bool HasRange => Maximum > 0;

    public bool HasOneFrame => _loaded && Maximum == 0;

    /// <summary>A video's time in milliseconds, or an animation's frame.</summary>
    public long Position
    {
        get => _position;
        set
        {
            var clamped = Math.Clamp(value, 0, Maximum);
            if (!SetProperty(ref _position, clamped)) return;
            OnPropertyChanged(nameof(SliderValue));
            OnPropertyChanged(nameof(PositionText));
            RequestPreview(Debounce);
        }
    }

    public double SliderValue
    {
        get => Position;
        set => Position = (long)Math.Round(value);
    }

    public string PositionText => !HasRange ? ""
        : IsAnimation ? string.Format(CultureInfo.CurrentCulture, Strings.ThumbFrameOf, Position + 1, Maximum + 1)
        : string.Format(CultureInfo.CurrentCulture, Strings.ThumbTimeOf, Time(Position), Time(_durationMs ?? 0));

    [ObservableProperty]
    public partial Bitmap? Preview { get; private set; }

    /// <summary>"Loading…" before the first preview, or that the frame cannot be shown; null while a preview shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    /// <summary>Completes when nothing is being read, rendered or stored.</summary>
    internal Task Idle => WhenIdle();

    private bool CanUse => !_dismissed && !_applying && _shownVersion == _version && Preview is not null;

    private bool CanReset => !_dismissed && !_applying && _loaded;

    /// <summary>One press of an arrow key: a second, a tenth of one when <paramref name="fine"/>, or one frame.</summary>
    public void Step(int direction, bool fine) =>
        Position += Math.Sign(direction) * (IsAnimation ? 1 : fine ? FineMs : SecondMs);

    /// <summary>The window closed: stops the previews and completes when a change in hand is made.</summary>
    internal async Task FinishAsync()
    {
        _dismissed = true;
        _previewing?.Cancel();
        await WhenIdle();
        var shown = Preview;
        Preview = null;
        shown?.Dispose();
        NotifyCommands();
    }

    /// <summary>The library is closing: cancels everything, closes the window and completes when the library is let go.</summary>
    internal Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            _closing.Cancel();
            CloseRequested?.Invoke();
        }

        return FinishAsync();
    }

    private async Task WhenIdle()
    {
        while (true)
        {
            Task[] running;
            lock (_lock)
            {
                _work.RemoveAll(t => t.IsCompleted);
                running = [.. _work];
            }

            if (running.Length == 0) return;
            try
            {
                await Task.WhenAll(running).ConfigureAwait(true);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // Each was handled where it was started; here they are only waited for.
            }
        }
    }

    private void Track(Task task)
    {
        lock (_lock)
        {
            _work.RemoveAll(t => t.IsCompleted);
            _work.Add(task);
        }
    }

    // Never throws.
    private async Task LoadAsync(CancellationToken ct)
    {
        ThumbChoice? choice = null;
        try
        {
            choice = await Task.Run(() => _thumbs.GetChoiceAsync(_fileId, ct), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Make a thumbnail: file {_fileId} could not be read: {e.Message}");
        }

        await PostAsync(() => Offer(choice)).ConfigureAwait(false);
    }

    private void Offer(ThumbChoice? choice)
    {
        if (_dismissed) return;
        if (choice is null)
        {
            Message = WhyNotShown();
            return;
        }

        _loaded = true;
        IsAnimation = choice.IsAnimation;
        _durationMs = choice.DurationMs is { } length ? Math.Min(length, LongestMs) : null;
        if (IsAnimation)
        {
            _starts = Starts(choice.DelaysMs);
            Maximum = Math.Max(0, _starts.Length - 1);
            var at = choice.ThumbTimeMs ?? 0;
            _position = Math.Max(0, Array.FindLastIndex(_starts, s => s <= at));
        }
        else
        {
            Maximum = Math.Max(0, (_durationMs ?? 0) - EndMarginMs);
            _position = Math.Clamp(choice.ThumbTimeMs ?? Core.Import.VideoFrames.AutomaticFrameMs(_durationMs), 0, Maximum);
        }

        // The maximum before the value: a slider clamps a value to the maximum it has.
        foreach (var name in (string[])[nameof(IsAnimation), nameof(Maximum), nameof(SliderMaximum), nameof(HasRange), nameof(HasOneFrame),
                     nameof(Position), nameof(SliderValue), nameof(PositionText)])
        {
            OnPropertyChanged(name);
        }

        NotifyCommands();
        RequestPreview(TimeSpan.Zero);
    }

    // The library's files being away or busy says nothing about the frame.
    private string WhyNotShown()
    {
        if (!_host.Session.FilesRootAvailable) return Strings.ToastFilesUnavailable;
        using var gate = _host.Session.Maintenance.TryEnterShared();
        return gate is null ? Strings.ToastLibraryBusy : Strings.ThumbCannotShow;
    }

    private static long[] Starts(IReadOnlyList<int>? delaysMs)
    {
        if (delaysMs is not { Count: > 0 }) return [0];
        var starts = new long[delaysMs.Count];
        for (var i = 1; i < starts.Length; i++) starts[i] = starts[i - 1] + AnimationTiming.EffectiveDelayMs(delaysMs[i - 1]);
        return starts;
    }

    private void RequestPreview(TimeSpan delay)
    {
        if (_dismissed || !_loaded) return;
        _previewing?.Cancel();
        _previewing?.Dispose();
        _previewing = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var version = ++_version;
        var at = IsAnimation ? _starts[Position] : Position;
        NotifyCommands();
        Track(PreviewAsync(version, at, delay, _previewing.Token));
    }

    // Never throws.
    private async Task PreviewAsync(int version, long atMs, TimeSpan delay, CancellationToken ct)
    {
        Bitmap? bitmap = null;
        try
        {
            if (delay > TimeSpan.Zero) await _ui.Delay(delay, ct).ConfigureAwait(false);
            await _oneDecode.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                bitmap = await Task.Run(async () =>
                {
                    var thumb = await _thumbs.RenderPreviewAsync(_fileId, atMs, ct).ConfigureAwait(false);
                    ct.ThrowIfCancellationRequested();
                    if (thumb is null) return null;
                    using var bytes = new MemoryStream(thumb.Data, writable: false);
                    return new Bitmap(bytes);
                }, ct).ConfigureAwait(false);
            }
            finally
            {
                _oneDecode.Release();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Make a thumbnail: no preview of file {_fileId} at {atMs} ms: {e.Message}");
        }

        await PostAsync(() =>
        {
            if (version != _version || _dismissed)
            {
                bitmap?.Dispose();
                return;
            }

            var before = Preview;
            Preview = bitmap;
            before?.Dispose();
            Message = bitmap is null ? WhyNotShown() : null;
            _shownAt = atMs;
            _shownVersion = version;
            NotifyCommands();
        }).ConfigureAwait(false);
    }

    private Task PostAsync(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Dispatcher.Post(() =>
        {
            try
            {
                action();
            }
            finally
            {
                done.SetResult();
            }
        });
        return done.Task;
    }

    private async Task ApplyAsync(long? thumbTimeMs)
    {
        if (_dismissed || _applying) return;
        _applying = true;
        NotifyCommands();
        var ct = _closing.Token;
        var work = Task.Run(() => _thumbs.ChooseThumbTimeAsync(_fileId, thumbTimeMs, ct), CancellationToken.None);
        Track(work);
        var made = false;
        try
        {
            await work;
            made = true;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (LibraryBusyException)
        {
            Toast(Strings.ToastLibraryBusy);
        }
        catch (FilesRootUnavailableException)
        {
            Toast(Strings.ToastFilesUnavailable);
        }
        catch (FileNotFoundException)
        {
            Toast(Strings.ToastThumbGone);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Make a thumbnail: file {_fileId} could not be changed: {e}");
            Toast(string.Format(CultureInfo.CurrentCulture, Strings.ToastThumbFailed, e.Message));
        }
        finally
        {
            _applying = false;
            NotifyCommands();
        }

        if (!made || _closed) return;
        Applied?.Invoke(_fileId);
        CloseRequested?.Invoke();
    }

    private void Toast(string text)
    {
        if (!_closed) _ui.Toasts.Show(new ToastMessage(text, []));
    }

    private void NotifyCommands()
    {
        UseCommand.NotifyCanExecuteChanged();
        ResetCommand.NotifyCanExecuteChanged();
    }

    // "1:05.3", with hours from one hour on.
    private static string Time(long ms)
    {
        var time = TimeSpan.FromMilliseconds(ms);
        // TimeSpan's h starts again after a day, so the hours are counted apart.
        return time.TotalHours >= 1
            ? ((long)time.TotalHours).ToString(CultureInfo.CurrentCulture) + time.ToString(@"\:mm\:ss\.f", CultureInfo.CurrentCulture)
            : time.ToString(@"m\:ss\.f", CultureInfo.CurrentCulture);
    }
}
