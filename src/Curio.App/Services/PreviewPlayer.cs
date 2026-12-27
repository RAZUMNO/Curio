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

    /// <summary>The stored loop, without making one; null: none is stored.</summary>
    Task<byte[]?> GetStoredLoopAsync(long fileId, CancellationToken ct);

    /// <summary>Forgets a stored loop that turned out to be damaged, so that it is made again when next asked for.</summary>
    Task DiscardAsync(long fileId, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The loops of the open library: the stored one, else made now.</summary>
public sealed class LibraryLoopSource(LibraryHost host) : ILoopSource
{
    public async Task<byte[]?> GetLoopAsync(long fileId, CancellationToken ct) =>
        (await host.Thumbs.GetAsync(fileId, ThumbKind.Loop, ct).ConfigureAwait(false))?.Data;

    public Task<byte[]?> GetStoredLoopAsync(long fileId, CancellationToken ct) =>
        Task.FromResult(host.Thumbs.GetStored(fileId, ThumbKind.Loop)?.Data);

    public Task DiscardAsync(long fileId, CancellationToken ct) => host.Session.Thumbs.DeleteAsync(fileId, [ThumbKind.Loop]);
}

/// <summary>
/// Plays the preview loops of the tiles on screen, on one timer at 10 frames a second, also while the grid scrolls (unless
/// <see cref="PlayWhileScrolling"/> is off: then tiles hold their picture, and no loop is read, until the grid has rested
/// for 200 ms). A tile that stayed visible for 300 ms has its loop read (a few at a time, none while stills load), so a
/// scroll shows moving tiles and a fling starts nothing for the tiles that rush past. While the grid scrolls only stored
/// loops are read: a loop still to be made is made once the grid rests, and one being made when a scroll starts goes on,
/// without counting against the reads of the scroll. Its frames are then decoded off the
/// UI thread, a few tiles at a time, into a bitmap of its own that is copied to the one the tile draws on the UI thread. A
/// frame that is not ready by the next tick is passed over. The two buffers of every playing tile together stay within the
/// budget; tiles beyond it stay still. Buffers and decoder are freed as soon as the tile is hidden, or when its running
/// decode ends. With nothing to play, or the window minimized, the timer stops.
/// Every member is for the UI thread.
/// </summary>
public sealed class PreviewPlayer(ILoopSource loops, IUiDispatcher ui, IPlaybackClock clock, long frameBudgetBytes = 64L << 20)
{
    private const int MaxLoading = 4;
    private const int MaxDecoding = 4;
    private static readonly TimeSpan Period = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan Dwell = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan ScrollPause = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Stall = TimeSpan.FromMilliseconds(500);   // a longer gap between ticks was a pause

    // The visible tiles, and the same in the order they arrived (the order their loops are read in).
    private readonly Dictionary<FileTile, Entry> _visible = new(ReferenceEqualityComparer.Instance);
    private readonly List<Entry> _order = [];
    private readonly Dictionary<long, DateTime> _failed = [];   // files that gave no loop, and when to ask again
    private readonly List<Task> _running = [];
    private readonly Queue<(Entry Entry, int Target)> _decodes = new();   // waiting for a turn
    private readonly HashSet<long> _discarded = [];   // files whose damaged loop was thrown away
    private IDisposable? _timer;
    private PlayInGrid _mode = PlayInGrid.GifsAndVideos;
    private DateTime _scrollUntil;
    private bool _minimized;
    private bool _playWhileScrolling = true;
    private bool _held;    // a scroll stopped the pictures: the clock is taken up again when it is over
    private bool _full;    // a loop did not fit the budget: nothing more is read until a buffer is freed
    private bool _closed;
    private int _loading;          // loops being read or made
    private int _storedLoading;    // those of them that only read a stored one
    private int _active;   // decodes running
    private DateTime _lastTick;
    private int _framesDecoded;

    /// <summary>Runs work off the UI thread (tests run it inline, or hold it).</summary>
    internal Func<Func<Task>, Task> Work { get; set; } = Task.Run;

    /// <summary>True while loops must not be asked for (still thumbnails are loading: they come first; the grid's owner says which).</summary>
    internal Func<bool> HoldRequests { get; set; } = () => false;

    /// <summary>Makes a tile's two frame buffers (tests make it fail).</summary>
    internal Func<int, int, (SKBitmap Canvas, WriteableBitmap Frame)> Allocate { get; set; } = NewBuffers;

    /// <summary>Test seam: called by the worker that is about to decode.</summary>
    internal Action? Decoding { get; set; }

    /// <summary>How many frames were decoded so far (tests).</summary>
    internal int FramesDecoded => Volatile.Read(ref _framesDecoded);

    /// <summary>The bytes of the decoded frame buffers that exist now.</summary>
    public long DecodedBytes { get; private set; }

    /// <summary>What plays. Applies at once.</summary>
    public PlayInGrid Mode
    {
        get => _mode;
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

    /// <summary>Whether tiles go on playing while the grid scrolls. Applies at once.</summary>
    public bool PlayWhileScrolling
    {
        get => _playWhileScrolling;
        set
        {
            if (_playWhileScrolling == value) return;
            _playWhileScrolling = value;
            var now = clock.UtcNow;
            if (Holding(now))
            {
                _held = true;
            }
            else if (_held)
            {
                _held = false;
                Resume(now);
            }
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

    /// <summary>Tiles the grid said are in view.</summary>
    internal IReadOnlyCollection<FileTile> InView => _visible.Keys;

    /// <summary>How many those are (tests).</summary>
    internal int InViewCount => _visible.Count;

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

    /// <summary>
    /// The grid moved. Without <see cref="PlayWhileScrolling"/>, tiles hold their picture and no new loop is read until it
    /// has rested for 200 ms.
    /// </summary>
    public void ScrollActivity()
    {
        _scrollUntil = clock.UtcNow + ScrollPause;
        if (!_playWhileScrolling) _held = true;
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
        if (!entry.Running) Free(entry);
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
        if (needed)
        {
            if (_timer is null)
            {
                _lastTick = now;
                Resume(now);
                _timer = clock.Every(Period, Tick);
            }
        }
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
        var stalled = now - _lastTick > Stall;
        _lastTick = now;
        var holding = Holding(now);
        if (stalled || (_held && !holding)) Resume(now);
        _held = holding;
        // Stills come first: a loop still being read or made gives its turn up and is asked for again afterwards. Not one
        // that was being made when a scroll began: it is in nobody's way, and ending it would lose the work.
        if (HoldRequests())
        {
            var scrolling = !holding && now < _scrollUntil;
            foreach (var entry in _order.ToArray())
            {
                if (entry.State == State.Loading && (entry.StoredOnly || !scrolling)) Restart(entry);
            }
        }

        foreach (var entry in _order)
        {
            if (holding || entry.State != State.Playing || entry.Decoding) continue;
            var due = entry.FrameAt(now);
            if (due == entry.Shown) continue;
            if (due == entry.Current) Present(entry);   // made already, when a scroll kept it off the screen
            else Decode(entry, due);
        }

        Pump();
        UpdateTimer();
    }

    // After a pause every loop goes on from the frame it shows: the frames of the meantime are not caught up on.
    private void Resume(DateTime now)
    {
        foreach (var entry in _order)
        {
            if (entry.State != State.Playing) continue;
            entry.Rebase(now);
            // The frame being decoded is not the one held yet: the clock is set again from it when it lands.
            entry.RebaseOnLanding = entry.Decoding;
        }
    }

    private bool Holding(DateTime now) => !_playWhileScrolling && now < _scrollUntil;

    private void Pump()
    {
        if (_closed || _minimized || HoldRequests()) return;
        var now = clock.UtcNow;
        if (Holding(now)) return;
        var scrolling = now < _scrollUntil;
        foreach (var entry in _order.ToArray())
        {
            // While the grid scrolls, loops being made do not count: their slots are free for the stored ones.
            if (_full || (scrolling ? _storedLoading : _loading) >= MaxLoading) return;
            if (scrolling && entry.NotStored) continue;
            if (!entry.Released && now - entry.Since >= Dwell && Wanted(entry, now)) Request(entry, storedOnly: scrolling);
        }
    }

    private void Request(Entry entry, bool storedOnly)
    {
        entry.State = State.Loading;
        entry.StoredOnly = storedOnly;
        entry.NotStored = false;
        _loading++;
        if (storedOnly) _storedLoading++;
        var (id, ct) = (entry.Tile.Id, entry.Cancel.Token);
        Track(Work(async () =>
        {
            WebpFrameDecoder? decoder = null;
            var damaged = false;
            var notStored = false;
            try
            {
                var read = storedOnly ? loops.GetStoredLoopAsync(id, ct) : loops.GetLoopAsync(id, ct);
                if (await read.ConfigureAwait(false) is { } bytes) decoder = new WebpFrameDecoder(bytes);
                else notStored = storedOnly;
            }
            catch (InvalidDataException e)
            {
                damaged = true;
                Trace.TraceWarning($"Grid: the preview loop of file {id} is damaged: {e.Message}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: no preview loop for file {id}: {e.Message}");
            }

            ui.Post(() =>
            {
                if (damaged) Discard(id);
                Loaded(entry, decoder, notStored);
            });
        }));
    }

    private void Loaded(Entry entry, WebpFrameDecoder? decoder, bool notStored)
    {
        _loading--;
        if (entry.StoredOnly) _storedLoading--;
        if (entry.Released)
        {
            decoder?.Dispose();
        }
        else if (notStored)
        {
            entry.State = State.Waiting;   // not a failure: it is made once the grid rests
            entry.NotStored = true;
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
            try
            {
                var (canvas, frame) = Allocate(decoder.Width, decoder.Height);
                entry.Start(decoder, canvas, frame, bytes, clock.UtcNow);
                DecodedBytes += bytes;
                if (!Holding(clock.UtcNow)) Decode(entry, 0);   // else by the first tick after the scroll
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: no buffers for the preview loop of file {entry.Tile.Id}: {e.Message}");
                decoder.Dispose();
                GiveUp(entry);
            }
        }

        Pump();
        UpdateTimer();
    }

    private void GiveUp(Entry entry)
    {
        entry.State = State.None;
        _failed[entry.Tile.Id] = clock.UtcNow + RetryAfter;
    }

    private static (SKBitmap, WriteableBitmap) NewBuffers(int width, int height)
    {
        var canvas = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        try
        {
            return (canvas, new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul));
        }
        catch
        {
            canvas.Dispose();
            throw;
        }
    }

    // A stored loop that cannot be read is thrown away, once for each file, so that a later request makes it anew.
    private void Discard(long fileId)
    {
        if (_closed || !_discarded.Add(fileId)) return;
        Track(Work(async () =>
        {
            try
            {
                await loops.DiscardAsync(fileId, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Grid: the damaged preview loop of file {fileId} stays: {e.Message}");
            }
        }));
    }

    private void Decode(Entry entry, int target)
    {
        entry.Decoding = true;
        _decodes.Enqueue((entry, target));
        StartDecodes();
    }

    // Decodes on a worker, in order from the frame the canvas holds, so that each frame finds what it blends onto.
    private void StartDecodes()
    {
        while (_active < MaxDecoding && _decodes.TryDequeue(out var next))
        {
            var (entry, target) = next;
            if (entry.Released) continue;   // freed when it was dropped
            if (Holding(clock.UtcNow))
            {
                // Nothing is decoded during the scroll: asked for again after it.
                entry.Decoding = false;
                entry.RebaseOnLanding = false;
                continue;
            }

            entry.Running = true;
            _active++;
            var (decoder, canvas, from) = (entry.Decoder!, entry.Canvas!, entry.Current < target ? entry.Current + 1 : 0);
            Track(Work(() =>
            {
                var ok = false;
                try
                {
                    Decoding?.Invoke();
                    for (var i = from; i <= target && !entry.Released; i++)
                    {
                        decoder.Decode(i, canvas);
                        Interlocked.Increment(ref _framesDecoded);
                    }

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
    }

    // The canvas is at rest now: nothing writes it until this has copied it.
    private void Decoded(Entry entry, int frame, bool ok)
    {
        entry.Decoding = false;
        entry.Running = false;
        _active--;
        var rebase = entry.RebaseOnLanding;
        entry.RebaseOnLanding = false;
        if (entry.Released)
        {
            Free(entry);
        }
        else if (!ok)
        {
            entry.Tile.PreviewFrame = null;
            Free(entry);
            GiveUp(entry);
            Discard(entry.Tile.Id);
        }
        else
        {
            entry.Current = frame;
            // During a scroll the picture stays as it is; the canvas keeps the frame for after it.
            if (!Holding(clock.UtcNow))
            {
                Present(entry);
                if (rebase) entry.Rebase(clock.UtcNow);
            }
        }

        StartDecodes();
        UpdateTimer();
    }

    // Copies the canvas, which no worker is writing now, to the bitmap the tile draws.
    private static void Present(Entry entry)
    {
        using (var pixels = entry.Canvas!.PeekPixels())
        using (var locked = entry.Frame!.Lock())   // the lock the renderer takes too
        {
            pixels.ReadPixels(new SKImageInfo(pixels.Width, pixels.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                locked.Address, locked.RowBytes);
        }

        entry.Shown = entry.Current;
        if (ReferenceEquals(entry.Tile.PreviewFrame, entry.Frame)) entry.Tile.FrameChanged();
        else entry.Tile.PreviewFrame = entry.Frame;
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

        /// <summary>The running load only reads a stored loop.</summary>
        public bool StoredOnly { get; set; }

        /// <summary>A scroll found no stored loop: none is asked for again until the grid rests.</summary>
        public bool NotStored { get; set; }
        public bool Released { get => _released; set => _released = value; }
        /// <summary>A decode waits for its turn or runs.</summary>
        public bool Decoding { get; set; }

        /// <summary>A pause ended while a decode was in flight.</summary>
        public bool RebaseOnLanding { get; set; }

        /// <summary>A worker is using the buffers now.</summary>
        public bool Running { get; set; }
        public WebpFrameDecoder? Decoder { get; set; }
        public SKBitmap? Canvas { get; set; }
        public WriteableBitmap? Frame { get; set; }
        public long Bytes { get; set; }

        /// <summary>The frame the canvas holds; -1 before the first.</summary>
        public int Current { get; set; } = -1;

        /// <summary>The frame the bitmap holds, that is, the one on screen; -1 before the first.</summary>
        public int Shown { get; set; } = -1;

        public void Start(WebpFrameDecoder decoder, SKBitmap canvas, WriteableBitmap frame, long bytes, DateTime now)
        {
            var ends = new long[decoder.FrameCount];
            long end = 0;
            for (var i = 0; i < ends.Length; i++) ends[i] = end += AnimationTiming.EffectiveDelayMs(decoder.DelayMs(i));
            State = State.Playing;
            Decoder = decoder;
            Bytes = bytes;
            (Current, Shown) = (-1, -1);
            _started = now;
            (Canvas, Frame, _ends) = (canvas, frame, ends);
        }

        /// <summary>Sets the clock so that the frame due at <paramref name="now"/> is the one on screen.</summary>
        public void Rebase(DateTime now) => _started = now - TimeSpan.FromMilliseconds(Shown > 0 ? _ends[Shown - 1] : 0);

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
