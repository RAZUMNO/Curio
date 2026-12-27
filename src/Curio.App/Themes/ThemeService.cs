using System.Diagnostics;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using Curio.App.Services;

namespace Curio.App.Themes;

/// <summary>Light or dark; <see cref="System"/> is as Windows is.</summary>
public enum ThemeMode { System, Light, Dark }

/// <summary>
/// Puts a theme pack and a mode into the application and keeps the choice in the app settings. UI thread only.
/// </summary>
public sealed class ThemeService
{
    private readonly Application _app;
    private readonly AppSettingsStore? _store;
    private bool _applying;
    private Task _writes = Task.CompletedTask;
    private int _saves;   // counts what was asked to be saved

    /// <param name="store">Where <see cref="Save"/> writes; null keeps nothing.</param>
    public ThemeService(Application app, AppSettingsStore? store)
    {
        ArgumentNullException.ThrowIfNull(app);
        (_app, _store) = (app, store);
        if (!app.Styles.OfType<ThemePack>().Any()) app.Styles.Add(ThemeList.Default.Create());
        app.ActualThemeVariantChanged += (_, _) =>
        {
            // While the mode is System this is Windows changing; Apply raises Changed itself.
            if (!_applying && Mode == ThemeMode.System) Changed?.Invoke();
        };
    }

    /// <summary>The theme or the mode changed, or Windows did while the mode is System.</summary>
    public event Action? Changed;

    /// <summary>The user's choice was kept: what was written.</summary>
    public event Action<string, ThemeMode>? Saved;

    /// <summary>Test seam: how many listen.</summary>
    internal int Listeners => (Changed?.GetInvocationList().Length ?? 0) + (Saved?.GetInvocationList().Length ?? 0);

    /// <summary>The pack that shows.</summary>
    public ThemePack Pack => _app.Styles.OfType<ThemePack>().First();

    public string Theme => Pack.Key;

    public ThemeMode Mode { get; private set; }

    public bool IsDark => _app.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>Test seam: the themes there are.</summary>
    internal Func<string?, ThemeEntry> Find { get; init; } = ThemeList.Find;

    /// <summary>Shows <paramref name="theme"/> in <paramref name="mode"/> without saving.</summary>
    public void Apply(string theme, ThemeMode mode)
    {
        var entry = Find(theme);
        _applying = true;
        try
        {
            if (entry.Key != Theme) Swap(entry.Create());
            Mode = mode;
            _app.RequestedThemeVariant = !Pack.HasLight ? ThemeVariant.Dark : mode switch
            {
                ThemeMode.Light => ThemeVariant.Light,
                ThemeMode.Dark => ThemeVariant.Dark,
                _ => ThemeVariant.Default,
            };
        }
        finally
        {
            _applying = false;
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// Writes what shows to the app settings, after any write of the theme button still under way. Null when written, else
    /// why not.
    /// </summary>
    public string? Save()
    {
        _writes.Wait();
        var (theme, mode) = (Theme, Mode);
        _saves++;
        var error = Write(theme, mode);
        if (error is null) Saved?.Invoke(theme, mode);
        return error;
    }

    /// <summary>
    /// Light when dark shows and dark when light shows, applied now and saved off the UI thread: a settings file that
    /// another program holds is tried again for a while (<see cref="Written"/> ends when that is over).
    /// </summary>
    public void Toggle()
    {
        Apply(Theme, IsDark ? ThemeMode.Light : ThemeMode.Dark);
        var (theme, mode, save) = (Theme, Mode, ++_saves);
        _writes = _writes.ContinueWith(
            _ =>
            {
                if (Write(theme, mode) is null)
                {
                    // Not if something newer has been saved meanwhile.
                    Dispatcher.UIThread.Post(() => { if (save == _saves) Saved?.Invoke(theme, mode); });
                }
            },
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Ends when the theme button's writes are done.</summary>
    internal Task Written => _writes;

    private string? Write(string theme, ThemeMode mode)
    {
        try
        {
            var word = mode switch { ThemeMode.Light => "light", ThemeMode.Dark => "dark", _ => "system" };
            _store?.Update(s => s with { Theme = theme, ThemeMode = word });
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"The theme could not be saved: {e.Message}");
            return e.Message;
        }
    }

    /// <summary>Shows the stored choice; a word this version does not know means the default.</summary>
    internal void ApplyStored()
    {
        var settings = _store?.Load() ?? new AppSettings();
        Apply(settings.Theme, settings.ThemeMode switch
        {
            "light" => ThemeMode.Light,
            "dark" => ThemeMode.Dark,
            _ => ThemeMode.System,
        });
    }

    // The new pack goes in before the old one leaves, so that no control is ever without its tokens.
    private void Swap(ThemePack next)
    {
        var old = Pack;
        _app.Styles.Insert(_app.Styles.IndexOf(old) + 1, next);
        _app.Styles.Remove(old);
        old.Release();
    }
}
