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
        "NamespaceGeneralBrush", "NamespaceMetaBrush",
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

    /// <summary>
    /// The spacing steps come in two forms: a <see cref="Thickness"/> for Margin and Padding (<c>Space…</c>) and a length for
    /// Spacing, Height and the like (<c>Gap…</c>). Both forms are the same 4 px grid, so both must land on it.
    /// </summary>
    [AvaloniaFact]
    public void Spacing_follows_the_4px_grid()
    {
        foreach (var key in new[]
                 {
                     "Space1", "Space2", "Space3", "Space4", "Space6", "PanePadding",
                     "Gap1", "Gap2", "Gap3", "Gap4", "Gap6",
                     "TileSize", "SidebarWidth", "InspectorWidth", "StatusBarHeight",
                 })
        {
            Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value);
            var step = value switch
            {
                double d => d,
                Thickness t when t.IsUniform => t.Left,
                _ => throw new InvalidOperationException($"{key} is not a uniform spacing step: {value?.GetType().Name}"),
            };
            Assert.Equal(0, step % 4);
        }
    }
}
