using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using SkiaSharp;

namespace Curio.App.Services;

/// <summary>Where preview loops come from. Called on a worker thread; null: the file has none.</summary>
public interface ILoopSource
{
    Task<byte[]?> GetLoopAsync(long fileId, CancellationToken ct);
}

/// <summary>The loops of the open library: the stored one, else made now.</summary>
public sealed class LibraryLoopSource(LibraryHost host) : ILoopSource
{
    public async Task<byte[]?> GetLoopAsync(long fileId, CancellationToken ct) =>
        (await host.Thumbs.GetAsync(fileId, ThumbKind.Loop, ct).ConfigureAwait(false))?.Data;
}

/// <summary>
/// Plays the preview loops of the tiles on screen, on one timer at 10 frames a second. A tile that stayed visible for a
/// moment has its loop read (a few at a time, none while the grid scrolls or stills load); its frames are then decoded off
/// the UI thread, one at a time, into a bitmap of its own that is copied to the one the tile draws on the UI thread. A
/// frame that is not ready by the next tick is passed over. The two buffers of every playing tile together stay within the
/// budget; tiles beyond it stay still. Buffers and decoder are freed as soon as the tile is hidden, or when its running
/// decode ends. With nothing to play, or the window minimized, the timer stops.
/// Every member is for the UI thread.
/// </summary>
public sealed class PreviewPlayer(ILoopSource loops, IUiDispatcher ui, IPlaybackClock clock, long frameBudgetBytes = 64L << 20)
{
    private const int MaxLoading = 4;
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Dwell = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ScrollPause = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);

    // The visible tiles, and the same in the order they arrived (the order their loops are read in).
    private readonly Dictionary<FileTile, Entry> _visible = new(ReferenceEqualityComparer.Instance);
    private readonly List<Entry> _order = [];
    private readonly Dictionary<long, DateTime> _failed = [];   // files that gave no loop, and when to ask again
    private readonly List<Task> _running = [];
    private IDisposable? _timer;
    private PlayInGrid _mode = PlayInGrid.GifsAndVideos;
    private DateTime _scrollUntil;
    private bool _scrolling;
    private bool _minimized;
    private bool _full;    // a loop did not fit the budget: nothing more is read until a buffer is freed
    private bool _closed;
    private int _loading;

    /// <summary>Runs work off the UI thread (tests run it inline, or hold it).</summary>
    internal Func<Func<Task>, Task> Work { get; set; } = Task.Run;

    /// <summary>True while loops must not be asked for (still thumbnails are loading: they come first).</summary>
    internal Func<bool> HoldRequests { get; set; } = () => false;

    /// <summary>The bytes of the decoded frame buffers that exist now.</summary>
    public long DecodedBytes { get; private set; }

    /// <summary>What plays. Applies at once.</summary>
    public PlayInGrid Mode
    {
        set
        {
            if (_mode == value) return;
            _mode = value;
            foreach (var entry in _order.ToArray())
            {
                if (entry.State is State.Loading or State.Playing && !Allowed(entry.Tile)) Restart(entry);
            }

            _full = false;
            UpdateTimer();
        }
    }

    /// <summary>A minimized window plays nothing.</summary>
    public bool WindowMinimized
    {
        set
        {
            _minimized = value;
            UpdateTimer();
        }
    }

    /// <summary>The tile came into view.</summary>
    public void Visible(FileTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (_closed || _visible.ContainsKey(tile)) return;
        Add(tile, clock.UtcNow);
        UpdateTimer();
    }

    /// <summary>The tile left the view, or shows nothing any more.</summary>
    public void Hidden(FileTile tile)
    {
        ArgumentNullException.ThrowIfNull(tile);
        if (!_visible.TryGetValue(tile, out var entry)) return;
        Drop(entry);
        UpdateTimer();
    }

    /// <summary>The grid moved: every tile shows its still until it has rested for 200 ms.</summary>
    public void ScrollActivity()
    {
        _scrollUntil = clock.UtcNow + ScrollPause;
        if (_scrolling) return;
        _scrolling = true;
        foreach (var entry in _order) entry.Tile.PreviewFrame = null;
    }

    /// <summary>Asks again for the loops of the files that had none (the files folder is back).</summary>
    public void Reload()
    {
        _failed.Clear();
        foreach (var entry in _order.ToArray())
        {
            if (entry.State == State.None) entry.State = State.Waiting;
        }

        UpdateTimer();
    }

    /// <summary>The library is closing: nothing plays any more; completes when the running reads and decodes ended.</summary>
    public Task CloseAsync()
    {
        if (!_closed)
        {
            _closed = true;
            foreach (var entry in _order.ToArray()) Drop(entry);
            _failed.Clear();
            UpdateTimer();
        }

        return Task.WhenAll(_running.ToArray());
    }

    private void Add(FileTile tile, DateTime since)
    {
        var entry = new Entry(tile, since);
        _visible.Add(tile, entry);
        _order.Add(entry);
        tile.PropertyChanged += OnTileChanged;
    }

    // Frees what the entry holds, now or (while a worker uses it) when that worker is done.
    private void Drop(Entry entry)
    {
        _visible.Remove(entry.Tile);
        _order.Remove(entry);
        entry.Tile.PropertyChanged -= OnTileChanged;
        entry.Released = true;
        entry.Cancel.Cancel();
        entry.Tile.PreviewFrame = null;
        if (!entry.Decoding) Free(entry);
    }

    // The tile stays in view and starts over; what was in flight for it is dropped.
    private void Restart(Entry entry)
    {
        var (tile, since) = (entry.Tile, entry.Since);
        Drop(entry);
        Add(tile, since);
    }

    private void Free(Entry entry)
    {
        if (entry.Decoder is null) return;
        DecodedBytes -= entry.Bytes;
        entry.Decoder.Dispose();
        entry.Canvas?.Dispose();
        entry.Frame?.Dispose();   // what was drawn of it keeps its own reference until the next render
        (entry.Decoder, entry.Canvas, entry.Frame, entry.Bytes) = (null, null, null, 0);
        _full = false;
    }

    private void OnTileChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileTile.Info)) UpdateTimer();
    }

    private bool Allowed(FileTile tile)
    {
        if (_mode == PlayInGrid.Off || tile.Info is not { State: DecodeState.Ok } info) return false;
        var video = info.Mime.StartsWith("video/", StringComparison.Ordinal);
        if (!video && !(info.FrameCount > 1)) return false;   // a still has no loop
        return _mode == PlayInGrid.GifsAndVideos || string.Equals(info.Ext, "gif", StringComparison.OrdinalIgnoreCase);
    }

    private bool Wanted(Entry entry, DateTime now) =>
        entry.State == State.Waiting && Allowed(entry.Tile)
        && !(_failed.TryGetValue(entry.Tile.Id, out var again) && now < again);

    private void UpdateTimer()
    {
        var now = clock.UtcNow;
        var needed = !_closed && !_minimized
            && _order.Any(e => e.State is State.Playing or State.Loading || (!_full && Wanted(e, now)));
        if (needed) _timer ??= clock.Every(Period, Tick);
        else
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    private void Tick()
    {
        if (_closed || _minimized) return;
        var now = clock.UtcNow;
        if (_scrolling)
        {
            if (now < _scrollUntil) return;
            _scrolling = false;
            foreach (var entry in _order)
            {
                if (entry.State == State.Playing && entry.Current >= 0) entry.Tile.PreviewFrame = entry.Frame;
            }
        }

        foreach (var entry in _order)
        {
            if (entry.State != State.Playing || entry.Decoding) continue;
            var due = entry.FrameAt(now);
            if (due != entry.Current) Decode(entry, due);
        }

        Pump();
        UpdateTimer();
    }

    private void Pump()
    {
        if (_closed || _minimized || _scrolling || _loading >= MaxLoading || HoldRequests()) return;
        var now = clock.UtcNow;
        foreach (var entry in _order.ToArray())
        {
            if (_full || _loading >= MaxLoading) return;
            if (!entry.Released && now - entry.Since >= Dwell && Wanted(entry, now)) Request(entry);
        }
    }

    private void Request(Entry entry)
    {
        entry.State = State.Loading;
        _loading++;
        var (id, ct) = (entry.Tile.Id, entry.Cancel.Token);
        Track(Work(async () =>
        {
            WebpFrameDecoder? decoder = null;
            try
            {
                if (await loops.GetLoopAsync(id, ct).ConfigureAwait(false) is { } bytes) decoder = new WebpFrameDecoder(bytes);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: no preview loop for file {id}: {e.Message}");
            }

            ui.Post(() => Loaded(entry, decoder));
        }));
    }

    private void Loaded(Entry entry, WebpFrameDecoder? decoder)
    {
        _loading--;
        if (entry.Released)
        {
            decoder?.Dispose();
        }
        else if (decoder is null || decoder.FrameCount < 2)
        {
            decoder?.Dispose();
            GiveUp(entry);
        }
        else if (2L * decoder.Width * decoder.Height * 4 is var bytes && DecodedBytes + bytes > frameBudgetBytes)
        {
            decoder.Dispose();
            entry.State = State.Waiting;
            _full = true;
        }
        else
        {
            entry.Start(decoder, bytes, clock.UtcNow);
            DecodedBytes += bytes;
            Decode(entry, 0);
        }

        Pump();
        UpdateTimer();
    }

    private void GiveUp(Entry entry)
    {
        entry.State = State.None;
        _failed[entry.Tile.Id] = clock.UtcNow + RetryAfter;
    }

    // Decodes on a worker, in order from the frame the canvas holds, so that each frame finds what it blends onto.
    private void Decode(Entry entry, int target)
    {
        entry.Decoding = true;
        var (decoder, canvas, from) = (entry.Decoder!, entry.Canvas!, entry.Current < target ? entry.Current + 1 : 0);
        Track(Work(() =>
        {
            var ok = false;
            try
            {
                for (var i = from; i <= target && !entry.Released; i++) decoder.Decode(i, canvas);
                ok = true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: the preview loop of file {entry.Tile.Id} stops: {e.Message}");
            }

            ui.Post(() => Decoded(entry, target, ok));
            return Task.CompletedTask;
        }));
    }

    // The canvas is at rest now: nothing writes it until this has copied it.
    private void Decoded(Entry entry, int frame, bool ok)
    {
        entry.Decoding = false;
        if (entry.Released)
        {
            Free(entry);
        }
        else if (!ok)
        {
            entry.Tile.PreviewFrame = null;
            Free(entry);
            GiveUp(entry);
        }
        else
        {
            entry.Current = frame;
            using (var pixels = entry.Canvas!.PeekPixels())
            using (var locked = entry.Frame!.Lock())   // the lock the renderer takes too
            {
                pixels.ReadPixels(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    locked.Address, locked.RowBytes);
            }

            if (!_scrolling)
            {
                if (ReferenceEquals(entry.Tile.PreviewFrame, entry.Frame)) entry.Tile.FrameChanged();
                else entry.Tile.PreviewFrame = entry.Frame;
            }
        }

        UpdateTimer();
    }

    private void Track(Task task)
    {
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(task);
    }

    private enum State { Waiting, Loading, Playing, None }

    private sealed class Entry(FileTile tile, DateTime since)
    {
        private long[] _ends = [];   // when each frame's time is over, from the start of the loop
        private DateTime _started;
        private volatile bool _released;

        public FileTile Tile { get; } = tile;
        public DateTime Since { get; } = since;
        public CancellationTokenSource Cancel { get; } = new();
        public State State { get; set; }
        public bool Released { get => _released; set => _released = value; }
        public bool Decoding { get; set; }
        public WebpFrameDecoder? Decoder { get; set; }
        public SKBitmap? Canvas { get; set; }
        public WriteableBitmap? Frame { get; set; }
        public long Bytes { get; set; }

        /// <summary>The frame the canvas and the bitmap hold; -1 before the first.</summary>
        public int Current { get; set; } = -1;

        public void Start(WebpFrameDecoder decoder, long bytes, DateTime now)
        {
            State = State.Playing;
            Decoder = decoder;
            Bytes = bytes;
            Current = -1;
            _started = now;
            Canvas = new SKBitmap(new SKImageInfo(decoder.Width, decoder.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            Frame = new WriteableBitmap(new PixelSize(decoder.Width, decoder.Height), new Vector(96, 96), PixelFormat.Bgra8888,
                AlphaFormat.Premul);
            _ends = new long[decoder.FrameCount];
            long end = 0;
            for (var i = 0; i < _ends.Length; i++) _ends[i] = end += AnimationTiming.EffectiveDelayMs(decoder.DelayMs(i));
        }

        /// <summary>The frame on screen at <paramref name="now"/>; half a tick of slack, as the timer is not exact.</summary>
        public int FrameAt(DateTime now)
        {
            var at = ((long)(now - _started).TotalMilliseconds + (long)Period.TotalMilliseconds / 2) % _ends[^1];
            var i = 0;
            while (_ends[i] <= at) i++;
            return i;
        }
    }
}
