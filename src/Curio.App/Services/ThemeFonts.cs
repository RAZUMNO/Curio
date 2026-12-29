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
/// The fonts that themes offer for download: each a set of files in a folder of its own under
/// <paramref name="folder"/>, fetched only when asked for, used only while all of them are the pinned ones (checked
/// before each load), and loaded from memory byte for byte, so that no file is held open. UI thread only; the download
/// itself runs elsewhere.
/// </summary>
public sealed class ThemeFonts(string folder, PinnedDownload download)
{
    private readonly Dictionary<string, (CancellationTokenSource Cancel, Task Fetch, Task Done)> _running = [];
    private readonly Dictionary<string, UpdateProblem> _failed = [];
    private readonly Dictionary<string, FontFamily> _loaded = [];
    private readonly HashSet<string> _unreadable = [];   // the right files, and yet they could not be loaded

    /// <summary>A download began or ended, or a font was removed.</summary>
    public event Action? Changed;

    /// <summary>Whether a font is in memory.</summary>
    internal bool IsLoaded => _loaded.Count > 0;

    /// <summary>Test seam: how often a font's files were read and checked.</summary>
    internal int Looks { get; private set; }

    public FontState State(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_running.ContainsKey(font.Key)) return FontState.Loading;
        if (_unreadable.Contains(font.Key)) return FontState.Failed;
        // Before a failure of this run: another Curio may have got the file since.
        if (Read(font) is not null) return FontState.Ready;
        return _failed.ContainsKey(font.Key) ? FontState.Failed : FontState.Missing;
    }

    /// <summary>Why the download failed; null when it did not, or when the files are there and cannot be loaded.</summary>
    public UpdateProblem? Problem(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        return _failed.TryGetValue(font.Key, out var problem) ? problem : null;
    }

    /// <summary>
    /// Gets the font: the files of it that are not there. Ends when that is over, well or not (<see cref="State"/> says
    /// which); it never fails itself. A download that runs already is joined.
    /// </summary>
    public Task DownloadAsync(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_running.TryGetValue(font.Key, out var running)) return running.Done;
        _failed.Remove(font.Key);
        _unreadable.Remove(font.Key);
        var cancel = new CancellationTokenSource();
        var token = cancel.Token;
        var fetch = Task.Run(() => FetchMissingAsync(font, token), CancellationToken.None);
        var done = new TaskCompletionSource();
        _running[font.Key] = (cancel, fetch, done.Task);
        Changed?.Invoke();
        _ = FinishAsync(font.Key, done);
        return done.Task;
    }

    // What arrives stays, also when a later file does not: the next download does not ask for it again.
    private async Task FetchMissingAsync(OptionalFont font, CancellationToken ct)
    {
        foreach (var file in SetOf(font))
        {
            var path = PathOf(font, file);
            if (Read(path, file) is null) await download.FetchAsync(file, path, ct);
        }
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

    /// <summary>
    /// Deletes the font's files and what a download that was cut off left of them. The licence goes last, and only when
    /// no font file is left: it stays with the copies. False when one of them is still there.
    /// </summary>
    public bool Remove(OptionalFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        var all = true;
        foreach (var file in font.Files) all &= Delete(PathOf(font, file));
        if (all) all = Delete(PathOf(font, font.Licence));
        DeleteLeftOvers(font);
        _failed.Remove(font.Key);
        _unreadable.Remove(font.Key);
        Changed?.Invoke();
        return all;
    }

    private static bool Delete(string path)
    {
        try
        {
            File.Delete(path);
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

        return true;
    }

    // Half files of a download that did not get to its end, as after a crash. One that another Curio is writing now is
    // held and stays; neither is a font that could not be removed.
    private void DeleteLeftOvers(OptionalFont font)
    {
        var own = Path.Combine(folder, font.Key);
        try
        {
            if (!Directory.Exists(own)) return;
            foreach (var file in SetOf(font))
            {
                foreach (var part in Directory.GetFiles(own, Path.GetFileName(PathOf(font, file)) + ".*.tmp")) Delete(part);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The font's folder could not be looked through: {e.Message}");
        }
    }

    /// <summary>
    /// The family to draw with, loaded now if it is not yet; null when there is no font, a file is missing or wrong (a
    /// wrong one is deleted) or one cannot be loaded.
    /// </summary>
    internal FontFamily? Open(OptionalFont? font)
    {
        // Files that could not be loaded are not tried again until the font is downloaded or removed.
        if (font is null || _unreadable.Contains(font.Key) || !SetOf(font).All(f => File.Exists(PathOf(font, f)))) return null;
        if (_loaded.TryGetValue(font.Key, out var family)) return family;
        if (Read(font) is not { } files) return null;
        var faces = new MemoryFontCollection(KeyOf(font.Key));
        try
        {
            foreach (var bytes in files)
            {
                // Avalonia takes a font of a list only under its own name, and says nothing when there is none.
                var name = faces.Add(bytes);
                if (name != font.Family) throw new InvalidDataException($"A file holds {name}, not {font.Family}.");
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

    private string PathOf(OptionalFont font, PinnedFile file) =>
        Path.Combine(folder, font.Key, Path.GetFileName(file.Address.AbsolutePath));

    // Everything that belongs to the font: the licence first, so that no font file is ever there without it.
    private static IEnumerable<PinnedFile> SetOf(OptionalFont font) => font.Files.Prepend(font.Licence);

    // The font files' bytes when every file of the set is there and the pinned one. Looks at all, so that each wrong one
    // is deleted.
    private byte[][]? Read(OptionalFont font)
    {
        Looks++;
        var files = SetOf(font).Select(file => Read(PathOf(font, file), file)).ToArray();
        return Array.TrueForAll(files, bytes => bytes is not null) ? Array.ConvertAll(files[1..], bytes => bytes!) : null;
    }

    // The file's bytes when they are the pinned ones. A wrong or cut file is deleted.
    private static byte[]? Read(string path, PinnedFile pinned)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return null;
            if (file.Length == pinned.Size)
            {
                var bytes = File.ReadAllBytes(path);
                if (pinned.Matches(bytes)) return bytes;
            }

            File.Delete(path);
            Trace.TraceWarning("A downloaded font file was not the expected one and is deleted.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"A downloaded font file could not be read: {e.Message}");
        }

        return null;
    }

    /// <summary>A collection of faces that are in memory only.</summary>
    private sealed class MemoryFontCollection(Uri key) : FontCollectionBase
    {
        public override Uri Key => key;

        /// <returns>The family's name. A file of one weight may name itself "… Medium"; its typographic name does not.</returns>
        public string Add(byte[] font) =>
            TryAddGlyphTypeface(new MemoryStream(font), out var face)
                ? face.TypographicFamilyName is { Length: > 0 } family ? family : face.FamilyName
                : throw new InvalidDataException("Not a font.");
    }
}
