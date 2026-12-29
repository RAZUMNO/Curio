using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Curio.App.Controls;
using Curio.Online.Downloads;

namespace Curio.App.Themes.Endfield;

/// <summary>The theme of Arknights: Endfield's menus: black or grey-white, yellow, white pills and height lines.</summary>
public partial class EndfieldTheme : ThemePack
{
    public const string ThemeKey = "endfield";

    /// <summary>
    /// The game's own font, one variable file as the OpenHarmony project publishes it, with Huawei's licence beside it. It
    /// is not under an open licence, so Curio does not contain it (THIRD-PARTY.md).
    /// </summary>
    internal static OptionalFont GameFont { get; } = new("harmonyos-sans", "HarmonyOS Sans",
        new PinnedFile(
            new Uri(Published + "fonts/HarmonyOS_Sans.ttf"), 342_076,
            "72d5adb60242fae60686ca94c27e10b89cb7ed2008531390d3f22ac61ad64593"),
        new Uri(Published + "LICENSE_Fonts"))
    {
        // Google Sans' line (the file's own is 928 and 244): the baseline falls on the same pixel as Google Sans'.
        LineBox = (966, 286),
    };

    private const string Published =
        "https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v5.0.0-Release/";

    public EndfieldTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    /// <summary>Test seam: a stand-in for the game's font.</summary>
    internal OptionalFont Offered { get; init; } = GameFont;

    public override OptionalFont OptionalFont => Offered;

    public override ITilePainter TilePainter { get; } = new EndfieldTilePainter();

    public override Control CreateHeader() => new EndfieldHeader();

    public override Control CreatePreviewFrame() => new EndfieldPreviewFrame();

    public override void Release() => ContourLines.Release();
}
