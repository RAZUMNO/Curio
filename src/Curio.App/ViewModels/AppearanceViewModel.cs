using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.Online.Updates;

namespace Curio.App.ViewModels;

/// <summary>One choice of "Light or dark".</summary>
public sealed record ModeOption(ThemeMode Value, string Text)
{
    /// <summary>What a screen reader calls the segment.</summary>
    public override string ToString() => Text;
}

/// <summary>
/// The Appearance section of Settings. A choice shows as soon as it is made; <see cref="KeepAsync"/> stores it and
/// <see cref="Undo"/> goes back to <see cref="ThemeService.Stored"/>, which the header's theme button can change meanwhile.
/// The font the picked theme offers is downloaded and removed here at once, whatever becomes of the choice.
/// UI thread only; <see cref="Leave"/> lets go of the theme service and the fonts.
/// </summary>
public sealed partial class AppearanceViewModel : ObservableObject
{
    private readonly ThemeService _themes;
    private readonly ThemeFonts? _fonts;
    private readonly IWebPages _pages;
    private readonly IToastService? _toasts;
    private readonly AppSettingsStore? _settings;
    private FontState? _state;   // read once for each change: it reads and checks the files
    private bool _notRemoved;
    private bool _left;

    /// <param name="settings">Where it is noted that the font needs no question any more; null notes nothing.</param>
    public AppearanceViewModel(ThemeService themes, IWebPages? pages = null, IToastService? toasts = null,
        AppSettingsStore? settings = null)
    {
        ArgumentNullException.ThrowIfNull(themes);
        _themes = themes;
        _fonts = themes.Fonts;
        _pages = pages ?? NoWebPages.Instance;
        _toasts = toasts;
        _settings = settings;
        // Another Curio window may have downloaded or removed the font since it was last looked at.
        themes.Dress();
        _state = ReadState();
        themes.Changed += OnChanged;
        if (_fonts is not null) _fonts.Changed += OnFontChanged;
        // Not disabled while it runs: the same button cancels the download, and a disabled one would lose the focus.
        FontCommand = new AsyncRelayCommand(FontAsync, AsyncRelayCommandOptions.AllowConcurrentExecutions);
        FontLicenceCommand = new AsyncRelayCommand(LicenceAsync);
    }

    public IReadOnlyList<ThemeEntry> Themes { get; } = ThemeList.All;

    /// <summary>With one theme there is nothing to pick.</summary>
    public bool HasChoice => Themes.Count > 1;

    public IReadOnlyList<ModeOption> Modes { get; } =
    [
        new(ThemeMode.Light, Strings.ThemeLight),
        new(ThemeMode.Dark, Strings.ThemeDark),
        new(ThemeMode.System, Strings.ThemeSameAsWindows),
    ];

    public string Theme
    {
        get => _themes.Theme;
        set => _themes.Apply(value, Mode);
    }

    public ThemeEntry SelectedTheme
    {
        get => _themes.Find(Theme);
        set
        {
            if (value is not null && value.Key != Theme) Theme = value.Key;
        }
    }

    /// <summary>Why "Light or dark" cannot be picked; null when it can.</summary>
    public string? ModeNote =>
        CanPickMode ? null : string.Format(CultureInfo.CurrentCulture, Strings.ThemeNoLight, SelectedTheme.Name);

    public ThemeMode Mode
    {
        get => _themes.Mode;
        set => _themes.Apply(Theme, value);
    }

    public ModeOption SelectedMode
    {
        get => Modes.First(m => m.Value == Mode);
        set
        {
            if (value is not null && value.Value != Mode) Mode = value.Value;
        }
    }

    /// <summary>False for a theme that has one version only.</summary>
    public bool CanPickMode => _themes.Pack.HasLight;

    private OptionalFont? Font => _themes.Pack.OptionalFont;

    private FontState? ReadState() => _fonts is not null && Font is { } font ? _fonts.State(font) : null;

    /// <summary>The picked theme offers a font.</summary>
    public bool HasFont => _fonts is not null && Font is not null;

    /// <summary>Which font is in use, or that one is being downloaded.</summary>
    public string? FontText => _state switch
    {
        null => null,
        FontState.Ready => Strings.FontInUse,
        FontState.Loading => Strings.FontLoading,
        _ => Strings.FontBuiltIn,
    };

    /// <summary>Why the last download or removal did not work; null when nothing went wrong.</summary>
    public string? FontProblem => _state switch
    {
        null or FontState.Loading => null,
        // Some of the files may be gone and others not.
        _ when _notRemoved => Strings.FontNotRemoved,
        FontState.Failed => FontFailureText(_fonts!, Font!),
        _ => null,
    };

    /// <summary>What the one button does now.</summary>
    public string FontButtonText => _state switch
    {
        FontState.Ready => Strings.FontRemove,
        FontState.Loading => Strings.CommonCancel,
        FontState.Failed => Strings.FontTryAgain,
        _ => Strings.FontDownload,
    };

    public IAsyncRelayCommand FontCommand { get; }

    public IAsyncRelayCommand FontLicenceCommand { get; }

    /// <summary>Why <paramref name="font"/> is <see cref="FontState.Failed"/>.</summary>
    internal static string FontFailureText(ThemeFonts fonts, OptionalFont font) =>
        fonts.Problem(font) is { } problem ? FontProblemText(problem) : Strings.FontFailedLoad;

    /// <summary>The sentence for a reason, in the manner of the update line's.</summary>
    internal static string FontProblemText(UpdateProblem problem) => problem switch
    {
        UpdateProblem.Offline => Strings.FontFailedOffline,
        UpdateProblem.Limit => Strings.FontFailedLimit,
        UpdateProblem.Damaged => Strings.UpdateFailedDamaged,
        UpdateProblem.DiskFull => Strings.FontFailedDiskFull,
        UpdateProblem.Disk => Strings.FontFailedDisk,
        _ => Strings.FontFailedServer,
    };

    public bool IsDirty => (Theme, Mode) != _themes.Stored;

    /// <summary>
    /// Stores what shows, if it is not what is stored or a write could still change that. Null when stored, else why not.
    /// </summary>
    public Task<string?> KeepAsync() => IsDirty || _themes.Writing ? _themes.SaveAsync() : Task.FromResult<string?>(null);

    /// <summary>Shows what is stored again (<see cref="ThemeService.Revert"/>).</summary>
    public void Undo()
    {
        if (!_left) _themes.Revert();
    }

    /// <summary>The window is gone: what was not kept is undone.</summary>
    public void Leave()
    {
        Undo();
        _left = true;
        _themes.Changed -= OnChanged;
        if (_fonts is not null) _fonts.Changed -= OnFontChanged;
    }

    private async Task FontAsync()
    {
        if (_fonts is null || Font is not { } font) return;
        _notRemoved = false;
        // Somebody who used this button knows of the font and is not asked about it again.
        var noted = _settings is null ? Task.CompletedTask : NoteAskedAsync(_settings, font);
        switch (_fonts.State(font))
        {
            case FontState.Ready:
                _notRemoved = !_fonts.Remove(font);
                TellFont();
                break;
            case FontState.Loading:
                _fonts.Cancel(font);
                break;
            default:
                await _fonts.DownloadAsync(font);
                break;
        }

        await noted;
    }

    /// <summary>
    /// Notes in the app settings, off the UI thread, that the question about <paramref name="font"/> is answered. A write
    /// that fails only means that it is asked again.
    /// </summary>
    internal static async Task NoteAskedAsync(AppSettingsStore store, OptionalFont font)
    {
        try
        {
            await Task.Run(() => store.Update(s => s.WasAskedAbout(font.Key)
                ? s
                : s with { FontsAsked = $"{s.FontsAsked} {font.Key}".TrimStart() }));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The answer about the font could not be saved: {e.Message}");
        }
    }

    private async Task LicenceAsync()
    {
        if (Font is not { } font || await _pages.OpenAsync(font.Licence.Address)) return;
        _toasts?.Show(new ToastMessage(string.Format(CultureInfo.CurrentCulture, Strings.UpdateNewsFailed, font.Licence.Address), []));
    }

    private void OnFontChanged()
    {
        _state = ReadState();
        TellFont();
    }

    private void TellFont()
    {
        OnPropertyChanged(nameof(HasFont));
        OnPropertyChanged(nameof(FontText));
        OnPropertyChanged(nameof(FontProblem));
        OnPropertyChanged(nameof(FontButtonText));
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(SelectedTheme));
        OnPropertyChanged(nameof(ModeNote));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(CanPickMode));
        OnFontChanged();
    }
}
