using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
    private Task _writes = Task.CompletedTask;   // one after the other, in the order asked
    private (string Theme, ThemeMode Mode) _asked;   // what the newest of them writes
    private int _choices;   // counts what was applied or asked to be saved
    private ThemeFonts? _fonts;
    private readonly Lock _lock = new();
    private (string Theme, ThemeMode Mode) _stored;

    private static bool _swapping;
    private static Compositor? _compositor;   // what draws the windows; null until there was one

    // A control applies a new template when it is next measured. A hidden one, a scroll bar or a splitter that is not
    // needed now, would keep the old template and with it the pack that left, so it gets the new one now.
    static ThemeService()
    {
        TemplatedControl.TemplateProperty.Changed.AddClassHandler<TemplatedControl>((control, _) =>
        {
            if (!_swapping || control.IsEffectivelyVisible || !control.GetVisualChildren().Any()) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (control.Template is not null) control.ApplyTemplate();
            });
        });
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) =>
            _compositor = ElementComposition.GetElementVisual(window)?.Compositor ?? _compositor);
    }

    /// <param name="store">Where <see cref="SaveAsync"/> writes; null keeps nothing.</param>
    public ThemeService(Application app, AppSettingsStore? store)
    {
        ArgumentNullException.ThrowIfNull(app);
        (_app, _store) = (app, store);
        Stored = (ThemeList.Default.Key, ThemeMode.System);
        if (!app.Styles.OfType<ThemePack>().Any()) app.Styles.Add(ThemeList.Default.Create());
        app.ActualThemeVariantChanged += (_, _) =>
        {
            // While the mode is System this is Windows changing; Apply raises Changed itself.
            if (!_applying && Mode == ThemeMode.System) Changed?.Invoke();
        };
    }

    /// <summary>The theme or the mode changed, or Windows did while the mode is System.</summary>
    public event Action? Changed;

    /// <summary>Test seam: how many listen.</summary>
    internal int Listeners => Changed?.GetInvocationList().Length ?? 0;

    /// <summary>The fonts that packs offer for download; with none, every pack keeps its own.</summary>
    public ThemeFonts? Fonts
    {
        get => _fonts;
        set
        {
            if (_fonts is { } old)
            {
                old.Changed -= Dress;
                Pack.UseFont(null);
                FreeWhenDrawn(old);
            }

            _fonts = value;
            if (value is null) return;
            value.Changed += Dress;
            Dress();
        }
    }

    /// <summary>The pack that shows.</summary>
    public ThemePack Pack => _app.Styles.OfType<ThemePack>().First();

    public string Theme => Pack.Key;

    public ThemeMode Mode { get; private set; }

    /// <summary>
    /// What the app settings hold: as read at the start, then as last written. It differs from what shows until that is
    /// written, and stays so when a write fails.
    /// </summary>
    public (string Theme, ThemeMode Mode) Stored
    {
        get { lock (_lock) return _stored; }
        private set { lock (_lock) _stored = value; }
    }

    /// <summary>True while a write is under way or waiting for one.</summary>
    public bool Writing => !_writes.IsCompleted;

    public bool IsDark => _app.ActualThemeVariant == ThemeVariant.Dark;

    /// <summary>Test seam: runs before each write, on its thread.</summary>
    internal Action? BeforeWrite { get; set; }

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

        _choices++;
        Changed?.Invoke();
    }

    /// <summary>
    /// Shows what is stored. While writes run, that is what the newest of them stores; once they are over, what did get
    /// stored, unless something else was applied or saved meanwhile. Never
    /// waits.
    /// </summary>
    public void Revert()
    {
        if (!Writing)
        {
            Show(Stored);
            return;
        }

        Show(_asked);
        var choices = _choices;
        _writes = _writes.ContinueWith(
            _ => Dispatcher.UIThread.Post(() =>
            {
                if (choices == _choices) Show(Stored);
            }),
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    /// <summary>Puts the pack's optional font in front when it is there, and takes it out when it is not.</summary>
    internal void Dress()
    {
        if (_fonts is null) return;
        var font = Pack.OptionalFont;
        var family = _fonts.Open(font);
        Pack.UseFont(family);
        FreeWhenDrawn(_fonts);
    }

    // A frame that still draws with a font that left the pack may be on its way, and Avalonia makes a text's picture from
    // the typeface at the first draw. So the font is freed only once the next commit is rendered, and then only if it is
    // still not the one in use.
    private void FreeWhenDrawn(ThemeFonts fonts)
    {
        if (!fonts.IsLoaded) return;
        if (_compositor is not { } compositor)
        {
            // No window was ever open: nothing draws.
            Free();
            return;
        }

        compositor.RequestCompositionBatchCommitAsync().Rendered.ContinueWith(
            _ => Dispatcher.UIThread.Post(Free), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

        void Free() => fonts.KeepOnly(ReferenceEquals(fonts, _fonts) && Pack.WearsFont ? Pack.OptionalFont : null);
    }

    private void Show((string Theme, ThemeMode Mode) what)
    {
        if (what != (Theme, Mode)) Apply(what.Theme, what.Mode);
    }

    /// <summary>
    /// Writes what shows to the app settings, off the UI thread and after any write still under way: a settings file that
    /// another program holds is tried again for a while. Null when written, else why not.
    /// </summary>
    public Task<string?> SaveAsync()
    {
        var (theme, mode) = _asked = (Theme, Mode);
        _choices++;
        var write = _writes.ContinueWith(
            _ =>
            {
                var error = Write(theme, mode);
                if (error is null) Stored = (theme, mode);
                return error;
            },
            CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _writes = write;
        return write;
    }

    /// <summary>
    /// Light when dark shows and dark when light shows, applied now and saved (<see cref="Written"/> ends when that is
    /// over). Nothing in a theme without a light version.
    /// </summary>
    public void Toggle()
    {
        if (!Pack.HasLight) return;   // one version: nothing to turn, and the chosen mode is kept
        Apply(Theme, IsDark ? ThemeMode.Light : ThemeMode.Dark);
        _ = SaveAsync();
    }

    /// <summary>Ends when the writes, and what <see cref="Revert"/> does after them, are under way no more.</summary>
    internal Task Written => _writes;

    private string? Write(string theme, ThemeMode mode)
    {
        try
        {
            BeforeWrite?.Invoke();
            var word = mode switch { ThemeMode.Light => "light", ThemeMode.Dark => "dark", _ => "system" };
            _store?.Update(s => s with { Theme = theme, ThemeMode = word });
            return null;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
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
        Stored = (Theme, Mode);
    }

    // The new pack goes in before the old one leaves, so that no control is ever without its tokens.
    private void Swap(ThemePack next)
    {
        var old = Pack;
        // Before the pack goes in, so that it never shows without its font.
        var family = _fonts?.Open(next.OptionalFont);
        next.UseFont(family);
        _swapping = true;
        try
        {
            _app.Styles.Insert(_app.Styles.IndexOf(old) + 1, next);
            _app.Styles.Remove(old);
        }
        finally
        {
            _swapping = false;
        }

        old.Release();
        if (_fonts is not null) FreeWhenDrawn(_fonts);
    }
}
