using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.App.Themes;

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
/// UI thread only; <see cref="Leave"/> lets go of the theme service.
/// </summary>
public sealed partial class AppearanceViewModel : ObservableObject
{
    private readonly ThemeService _themes;
    private bool _left;

    public AppearanceViewModel(ThemeService themes)
    {
        ArgumentNullException.ThrowIfNull(themes);
        _themes = themes;
        themes.Changed += OnChanged;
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
    }

    private void OnChanged()
    {
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(SelectedTheme));
        OnPropertyChanged(nameof(ModeNote));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(SelectedMode));
        OnPropertyChanged(nameof(CanPickMode));
    }
}
