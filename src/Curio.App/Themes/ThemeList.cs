using Curio.App.Resources;
using Curio.App.Themes.Curio;
using Curio.App.Themes.SilverPalace;

namespace Curio.App.Themes;

/// <summary>A theme the user can pick: the word stored, the name shown, and how its pack is made.</summary>
public sealed record ThemeEntry(string Key, string Name, Func<ThemePack> Create);

/// <summary>The themes of the app, the default one first.</summary>
public static class ThemeList
{
    public static IReadOnlyList<ThemeEntry> All { get; } =
    [
        new(CurioTheme.ThemeKey, Strings.ThemeCurio, static () => new CurioTheme()),
        new(SilverPalaceTheme.ThemeKey, Strings.ThemeSilverPalace, static () => new SilverPalaceTheme()),
    ];

    public static ThemeEntry Default => All[0];

    /// <summary>The theme of <paramref name="key"/>; the default one for a word this version does not know.</summary>
    public static ThemeEntry Find(string? key) => All.FirstOrDefault(e => e.Key == key) ?? Default;
}
