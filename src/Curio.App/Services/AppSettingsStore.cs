using System.Diagnostics;
using System.Text.Json;

namespace Curio.App.Services;

/// <summary>
/// <see cref="AppSettings"/> as one JSON file. A missing file gives the defaults. A file that cannot be understood (cut
/// off by a crash, edited by hand) gives the defaults too and is kept as <c>settings.corrupt.json</c> beside it, so
/// nothing is lost silently. A save writes a temporary file, flushes it and replaces the settings file with it, so the
/// file is always the old settings or the new, never half of either.
/// </summary>
public sealed class AppSettingsStore(string path)
{
    private const int ReadAttempts = 5;
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(50);

    private readonly object _lock = new();
    private AppSettings? _known;   // what the file held when it last held something

    /// <summary><c>%LOCALAPPDATA%\Curio\settings.json</c> on Windows; <c>$XDG_DATA_HOME</c> or <c>~/.local/share</c> elsewhere.</summary>
    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Curio", "settings.json");

    /// <summary>Test seam: the pause before a file that could not be read is read again.</summary>
    internal Action<TimeSpan> Wait { get; init; } = Thread.Sleep;

    /// <summary>
    /// The stored settings. When the file is gone, corrupt or cannot be read, what it held last, as <see cref="Update"/>
    /// takes it, so that who compares before writing sees what a write would start from; else the defaults.
    /// </summary>
    public AppSettings Load()
    {
        lock (_lock)
        {
            try
            {
                return Stored() ?? _known ?? new AppSettings();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"App settings '{path}' cannot be read: {e.Message}");
                return _known ?? new AppSettings();
            }
        }
    }

    /// <summary>
    /// What the file says, for who must not take the defaults for it: null when there is no file or it is corrupt. A
    /// missing file is tried again for a short while, because another window may be replacing it. Throws when there is a
    /// file and it cannot be read.
    /// </summary>
    public AppSettings? LoadStored()
    {
        for (var attempt = 1; ; attempt++)
        {
            lock (_lock)
            {
                try
                {
                    if (Stored() is { } stored) return stored;
                    if (attempt == ReadAttempts) return null;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ReadAttempts)
                {
                    // Tried again.
                }
            }

            // Outside the lock: the UI thread must not wait out another one's pauses.
            Wait(Pause);
        }
    }

    // Null when there is no file or it is corrupt. Throws when there is a file and it cannot be read.
    private AppSettings? Stored()
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            var settings = JsonSerializer.Deserialize(text, AppJson.Default.AppSettings) ?? throw new JsonException("The file holds null.");
            DropWhatCannotBeWritten(settings);
            return _known = settings;
        }
        catch (JsonException e)
        {
            KeepCorruptCopy(e);
            return null;
        }
    }

    // An unknown entry with text that is no text (half of a surrogate pair) can be read but not written: every save would
    // fail.
    private static void DropWhatCannotBeWritten(AppSettings settings)
    {
        if (settings.Unknown is not { } unknown) return;
        foreach (var (name, value) in unknown)
        {
            try
            {
                using var writer = new Utf8JsonWriter(Stream.Null);
                value.WriteTo(writer);
            }
            catch (InvalidOperationException)
            {
                unknown.Remove(name);
            }
        }
    }

    /// <summary>Saves <paramref name="settings"/>; the previous file stays as it was when this throws.</summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_lock)
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            var temp = path + ".tmp";
            try
            {
                using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    JsonSerializer.Serialize(stream, settings, AppJson.Default.AppSettings);
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(path)) File.Replace(temp, path, destinationBackupFileName: null);
                else File.Move(temp, path);
                _known = settings;
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* the next save overwrites it */ }
                throw;
            }
        }
    }

    /// <summary>
    /// Saves the stored settings with <paramref name="change"/> made to them, in one step, so that no other save comes
    /// between the read and the write. A file that cannot be read is tried again for a short while and then left as it
    /// is: defaults written over it would lose what it holds. When the file is gone or corrupt, the change is made to what
    /// it held last, so that no switch goes back to its default. Throws what that read threw, or like <see cref="Save"/>.
    /// </summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        for (var attempt = 1; ; attempt++)
        {
            lock (_lock)
            {
                AppSettings? stored = null;
                var read = false;
                try
                {
                    stored = Stored();
                    read = true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ReadAttempts)
                {
                    // Tried again.
                }

                if (read)
                {
                    Save(change(stored ?? _known ?? new AppSettings()));
                    return;
                }
            }

            Wait(Pause);
        }
    }

    private void KeepCorruptCopy(JsonException cause)
    {
        var corrupt = Path.ChangeExtension(path, ".corrupt.json");
        try
        {
            File.Move(path, corrupt, overwrite: true);
            Trace.TraceWarning($"App settings '{path}' are corrupt ({cause.Message}); defaults are used and the file is kept as '{corrupt}'.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"App settings '{path}' are corrupt ({cause.Message}) and could not be kept as '{corrupt}': {e.Message}");
        }
    }
}
