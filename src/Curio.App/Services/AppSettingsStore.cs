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

    private readonly object _lock = new();

    /// <summary><c>%LOCALAPPDATA%\Curio\settings.json</c> on Windows; <c>$XDG_DATA_HOME</c> or <c>~/.local/share</c> elsewhere.</summary>
    public static string DefaultPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Curio", "settings.json");

    /// <summary>Test seam: the pause before a file that could not be read is read again.</summary>
    internal Action<TimeSpan> Wait { get; init; } = Thread.Sleep;

    /// <summary>The stored settings, or the defaults when there are none or they are corrupt.</summary>
    public AppSettings Load()
    {
        lock (_lock)
        {
            try
            {
                return Read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"App settings '{path}' cannot be read, defaults are used: {e.Message}");
                return new AppSettings();
            }
        }
    }

    /// <summary>
    /// As <see cref="Load"/>, for who must not take the defaults for what the file says: a file that cannot be read is
    /// tried again for a short while, and then this throws.
    /// </summary>
    public AppSettings LoadOrThrow()
    {
        lock (_lock) return ReadToChange();
    }

    // Throws when there is a file and it cannot be read.
    private AppSettings Read()
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return new AppSettings();
        }

        try
        {
            var settings = JsonSerializer.Deserialize(text, AppJson.Default.AppSettings) ?? throw new JsonException("The file holds null.");
            // The converter also takes numbers, so a hand-edited file can name no value at all.
            return settings.PlayInGrid is { } play && !Enum.IsDefined(play) ? settings with { PlayInGrid = null } : settings;
        }
        catch (JsonException e)
        {
            KeepCorruptCopy(e);
            return new AppSettings();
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
    /// is: defaults written over it would lose what it holds. Throws what that read threw, or like <see cref="Save"/>.
    /// </summary>
    public void Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_lock) Save(change(ReadToChange()));
    }

    private AppSettings ReadToChange()
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return Read();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < ReadAttempts)
            {
                Wait(TimeSpan.FromMilliseconds(50));
            }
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
