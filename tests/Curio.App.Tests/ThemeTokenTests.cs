using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Styling;
using Xunit;

namespace Curio.App.Tests;

public class ThemeTokenTests
{
    private static readonly string[] ThemedKeys =
    [
        "SurfaceBaseBrush", "SurfaceRaisedBrush", "SeparatorBrush", "TextPrimaryBrush", "TextSecondaryBrush",
        "TilePlaceholderBrush", "NamespaceArtistBrush", "NamespaceCharacterBrush", "NamespaceCopyrightBrush",
        "NamespaceGeneralBrush", "NamespaceMetaBrush", "BadgeBackgroundBrush", "BadgeTextBrush",
    ];

    private static readonly string[] SharedKeys =
    [
        "Space1", "Space2", "Space3", "Space4", "Space6", "PanePadding", "TileRadius", "SidebarWidth",
        "InspectorWidth", "TileSize", "ContentControlThemeFontFamily",
    ];

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Every_token_resolves(string variant)
    {
        var theme = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (var key in ThemedKeys.Concat(SharedKeys))
        {
            Assert.True(Application.Current!.TryGetResource(key, theme, out var value) && value is not null, $"{key} missing in {variant}");
        }
    }

    [AvaloniaFact]
    public void Spacing_follows_the_4px_grid()
    {
        foreach (var key in new[] { "Space1", "Space2", "Space3", "Space4", "Space6", "TileSize" })
        {
            Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value);
            Assert.Equal(0, (double)value! % 4);
        }
    }
}
