using System.Diagnostics;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Curio.App.Themes;
using Curio.Online.Downloads;
using Curio.Online.Updates;

namespace Curio.App.Services;

/// <summary>Where a theme's optional font stands.</summary>
public enum FontState { Missing, Loading, Ready, Failed }

/// <summary>
/// The fonts that themes offer for download: one file each in <paramref name="folder"/>, fetched only when asked for,
/// used only while it is the pinned one (checked before each load), and loaded from memory, so that the file is never
/// held open. UI thread only; the download itself runs elsewhere.
/// </summary>
public sealed class ThemeFonts(string folder, PinnedDownload download)
{
    // The weights the themes draw text in.
    private static readonly FontWeight[] Weights = [FontWeight.Normal, FontWeight.Medium, FontWeight.SemiBold, FontWeight.Bold];

    private readonly Dictionary<string, (CancellationTokenSource Cancel, Task Fetch, Task Done)> _running = [];
    private readonly Dictionary<string, UpdateProblem> _failed = [];
    private readonly Dictionary<string, FontFamily> _loaded = [];
    private readonly HashSet<string> _unreadable = [];   // the right file, and yet it could not be loaded

    /// <summary>A download began or ended, or a font was removed.</summary>
    public event Action? Changed;

    /// <summary>Whether a font is in memory.</summary>
    internal bool IsLoaded => _loaded.Count > 0;

    public FontState State(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_running.ContainsKey(font.Key)) return FontState.Loading;
        if (_unreadable.Contains(font.Key)) return FontState.Failed;
        // Before a failure of this run: another Curio may have got the file since.
        if (Read(font) is not null) return FontState.Ready;
        return _failed.ContainsKey(font.Key) ? FontState.Failed : FontState.Missing;
    }

    /// <summary>Why the download failed; null when it did not, or when the file is there and cannot be loaded.</summary>
    public UpdateProblem? Problem(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        return _failed.TryGetValue(font.Key, out var problem) ? problem : null;
    }

    /// <summary>
    /// Gets the font. Ends when that is over, well or not (<see cref="State"/> says which); it never fails itself. A
    /// download that runs already is joined.
    /// </summary>
    public Task DownloadAsync(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_running.TryGetValue(font.Key, out var running)) return running.Done;
        _failed.Remove(font.Key);
        _unreadable.Remove(font.Key);
        var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var file = PathOf(font);
        var fetch = Task.Run(() => download.FetchAsync(font.File, file, token), CancellationToken.None);
        var done = new TaskCompletionSource();
        _running[font.Key] = (cancel, fetch, done.Task);
        Changed?.Invoke();
        _ = FinishAsync(font.Key, done);
        return done.Task;
    }

    private async Task FinishAsync(string key, TaskCompletionSource done)
    {
        var (cancel, fetch, _) = _running[key];
        try
        {
            await fetch;
        }
        catch (OperationCanceledException)
        {
            // The user's: nothing to tell.
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The font could not be downloaded: {e.Message} {e.InnerException?.Message}");
            _failed[key] = (e as UpdateException)?.Problem ?? UpdateProblem.Unreadable;
        }

        _running.Remove(key);
        cancel.Dispose();
        try
        {
            Changed?.Invoke();
        }
        finally
        {
            done.SetResult();
        }
    }

    public void Cancel(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_running.TryGetValue(font.Key, out var running)) running.Cancel.Cancel();
    }

    /// <summary>
    /// For the app's exit: cancels what runs and waits, not for long, until its half file is gone. The wait is for the
    /// work off the UI thread, so it may be made on it.
    /// </summary>
    internal void Shutdown()
    {
        foreach (var running in _running.Values) running.Cancel.Cancel();
        Task.WaitAny([Task.WhenAll(_running.Values.Select(r => r.Fetch))], TimeSpan.FromSeconds(2));
    }

    /// <summary>Deletes the font's file. False when it is still there.</summary>
    public bool Remove(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        try
        {
            File.Delete(PathOf(font));
        }
        catch (DirectoryNotFoundException)
        {
            // Gone already.
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The font could not be removed: {e.Message}");
            return false;
        }

        _failed.Remove(font.Key);
        _unreadable.Remove(font.Key);
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// The family to draw with, loaded now if it is not yet; null when there is no font, no file, a wrong one (which is
    /// deleted) or one that cannot be loaded.
    /// </summary>
    internal FontFamily? Open(OptionalFont? font)
    {
        // A file that could not be loaded is not tried again until it is downloaded anew.
        if (font is null || _unreadable.Contains(font.Key) || !File.Exists(PathOf(font))) return null;
        if (_loaded.TryGetValue(font.Key, out var family)) return family;
        if (Read(font) is not { } bytes) return null;
        var faces = new MemoryFontCollection(KeyOf(font.Key));
        try
        {
            foreach (var weight in Weights)
            {
                // A font without a weight axis has one face, which stands for all.
                var pinned = FontWeights.Pin(bytes, (int)weight);
                var face = pinned ?? (byte[])bytes.Clone();
                if (font.LineBox is var (ascent, descent)) FontWeights.SetLineBox(face, ascent, descent);
                var name = faces.Add(face);
                // Avalonia takes a font of a list only under its own name, and says nothing when there is none.
                if (weight == FontWeight.Normal && name != font.Family)
                    throw new InvalidDataException($"The file holds {name}, not {font.Family}.");
                if (pinned is null) break;
            }

            FontManager.Current.AddFontCollection(faces);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The font could not be loaded: {e.Message}");
            _unreadable.Add(font.Key);
            return null;
        }

        return _loaded[font.Key] = new FontFamily($"{faces.Key.AbsoluteUri}#{font.Family}");
    }

    /// <summary>Frees every loaded font but <paramref name="used"/>. Call once nothing draws with the others.</summary>
    internal void KeepOnly(OptionalFont? used)
    {
        foreach (var key in _loaded.Keys.Where(k => k != used?.Key).ToList())
        {
            FontManager.Current.RemoveFontCollection(KeyOf(key));
            _loaded.Remove(key);
        }
    }

    private static Uri KeyOf(string key) => new($"fonts:curio-{key}");

    private string PathOf(OptionalFont font) => Path.Combine(folder, font.Key + ".ttf");

    // The file's bytes when they are the pinned ones. A wrong or cut file is deleted.
    private byte[]? Read(OptionalFont font)
    {
        var path = PathOf(font);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            if (file.Length == font.File.Size)
            {
                var bytes = File.ReadAllBytes(path);
                if (font.File.Matches(bytes)) return bytes;
            }

            File.Delete(path);
            Trace.TraceWarning("The downloaded font was not the expected file and is deleted.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The downloaded font could not be read: {e.Message}");
        }

        return null;
    }

    /// <summary>A collection of faces that are in memory only.</summary>
    private sealed class MemoryFontCollection(Uri key) : FontCollectionBase
    {
        public override Uri Key => key;

        /// <returns>The family's name, as the face says it.</returns>
        public string Add(byte[] font) =>
            TryAddGlyphTypeface(new MemoryStream(font), out var face)
                ? face.FamilyName
                : throw new InvalidDataException("Not a font.");
    }
}
