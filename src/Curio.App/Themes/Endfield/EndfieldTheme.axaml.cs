using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using Curio.App.Controls;
using Curio.Online.Downloads;

namespace Curio.App.Themes.Endfield;

/// <summary>The theme of Arknights: Endfield's menus: black or grey-white, yellow, white pills and height lines.</summary>
public partial class EndfieldTheme : ThemePack
{
    public const string ThemeKey = "endfield";

    /// <summary>
    /// The game's own font, a file for each weight as the OpenHarmony project publishes them, with Huawei's licence beside
    /// them. It is not under an open licence, so Curio does not contain it (THIRD-PARTY.md), and the licence allows no
    /// changed font: Curio draws with the files as they are.
    /// </summary>
    internal static OptionalFont GameFont { get; } = new("harmonyos-sans", "HarmonyOS Sans",
        [
            Weight("Regular", 146_616, "4f00c7e80329238d0b6fc58e5c829c4086432ba9fa1a8c5ca3da9a0442ce0452"),
            Weight("Medium", 146_164, "f6b009d07d8d894d55eadeb7080b4916c3a2c83ff3ee60bbe851e6698d73bafd"),
            Weight("Bold", 145_860, "7f973862c42353c9cc372dc2ae891d12c9ea5fe2a01b449adaf1eade9b469b47"),
        ],
        new(new Uri(Published + "LICENSE_Fonts"), 3_352, "327e0147d4a3ca2d89e81abce45b210576b0f9fe2b29d900f64b58039f12a102"));

    private const string Published =
        "https://raw.gitcode.com/openharmony/global_system_resources/raw/OpenHarmony-v4.0-Release/";

    private static PinnedFile Weight(string name, long size, string sha256) =>
        new(new Uri($"{Published}fonts/HarmonyOS_Sans_{name}.ttf"), size, sha256);

    // For the time the game's font is in use (Fit). Its baseline is 928 units under the line's top and Google Sans' 966,
    // so a label of the body size starts half a px lower, and the rounding to whole px falls as it does with Google Sans.
    // Only the labels of buttons and choice boxes: text with a line height of its own stands the same with both fonts.
    private readonly Style[] _lower =
    [
        Lower(x => x.Is<AccessText>()),
        Lower(x => x.Is<ComboBox>().Descendant().Is<TextBlock>()),
        Lower(x => x.Is<Button>().Class("add").Descendant().Is<TextBlock>()),   // the header's Add files
    ];

    private static Style Lower(Func<Selector?, Selector> label) =>
        new(label) { Setters = { new Setter(TextBlock.PaddingProperty, new Thickness(0, 0.53, 0, 0)) } };

    // The tokens that the same rounding needs set anew: a field, the header's search field and the words of Add files.
    private static readonly (string Key, Thickness Value)[] GameFontTokens =
    [
        ("PillFieldPadding", new Thickness(16, 0.6, 16, -0.5)),
        ("SearchFieldPadding", new Thickness(16, 1.25, 5, 0)),
        ("AddWordsMargin", new Thickness(12, 1.25, 0, 0)),
    ];

    public EndfieldTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    /// <summary>Test seam: a stand-in for the game's font.</summary>
    internal OptionalFont Offered { get; init; } = GameFont;

    public override OptionalFont OptionalFont => Offered;

    public override ITilePainter TilePainter { get; } = new EndfieldTilePainter();

    protected override void Fit(bool optionalFont)
    {
        if (optionalFont)
        {
            // Before every other style, so that a padding of the pack's or of a view wins.
            for (var i = 0; i < _lower.Length; i++) Insert(i, _lower[i]);
            foreach (var (key, value) in GameFontTokens) Resources[key] = value;
        }
        else
        {
            foreach (var style in _lower) Remove(style);
            foreach (var (key, _) in GameFontTokens) Resources.Remove(key);
        }
    }

    public override Control CreateHeader() => new EndfieldHeader();

    public override Control CreatePreviewFrame() => new EndfieldPreviewFrame();

    public override void Release() => ContourLines.Release();
}
