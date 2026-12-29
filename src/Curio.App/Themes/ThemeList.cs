using Curio.App.Resources;
using Curio.App.Themes.Curio;
using Curio.App.Themes.Endfield;
using Curio.App.Themes.SilverPalace;

namespace Curio.App.Themes;

/// <summary>
/// A theme the user can pick: the word stored, the name shown, whether it has a light version, the address of its picture
/// for Settings, and how its pack is made.
/// </summary>
public sealed record ThemeEntry(string Key, string Name, bool HasLight, string Picture, Func<ThemePack> Create);

/// <summary>The themes of the app, the default one first.</summary>
public static class ThemeList
{
    public static IReadOnlyList<ThemeEntry> All { get; } =
    [
        new(CurioTheme.ThemeKey, Strings.ThemeCurio, true, PictureOf(CurioTheme.ThemeKey), static () => new CurioTheme()),
        new(SilverPalaceTheme.ThemeKey, Strings.ThemeSilverPalace, false, PictureOf(SilverPalaceTheme.ThemeKey),
            static () => new SilverPalaceTheme()),
        new(EndfieldTheme.ThemeKey, Strings.ThemeEndfield, true, PictureOf(EndfieldTheme.ThemeKey), static () => new EndfieldTheme()),
    ];

    public static ThemeEntry Default => All[0];

    private static string PictureOf(string key) => $"avares://Curio/Assets/Themes/{key}.webp";

    /// <summary>The theme of <paramref name="key"/>; the default one for a word this version does not know.</summary>
    public static ThemeEntry Find(string? key) => All.FirstOrDefault(e => e.Key == key) ?? Default;
}
