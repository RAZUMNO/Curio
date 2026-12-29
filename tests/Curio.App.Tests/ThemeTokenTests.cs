using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Curio.Core.Tags;
using Xunit;

namespace Curio.App.Tests;

public class ThemeTokenTests
{
    private static readonly string[] ThemedKeys =
    [
        "SurfaceBaseBrush", "SurfaceRaisedBrush", "SeparatorBrush", "TextPrimaryBrush", "TextSecondaryBrush",
        "MatBrush", "BadgeBackgroundBrush", "BadgeTextBrush",
    ];

    private static readonly string[] TagKeys = [.. TagPalette.Names.Select(n => $"Tag{char.ToUpperInvariant(n[0])}{n[1..]}Brush")];

    private static readonly string[] SharedKeys =
    [
        "Space1", "Space2", "Space3", "Space4", "Space6", "PanePadding", "TileRadius", "SidebarWidth",
        "InspectorWidth", "TileCellWidth", "TileCellHeight", "ContentControlThemeFontFamily",
    ];

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Every_token_resolves(string variant)
    {
        var theme = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (var key in ThemedKeys.Concat(TagKeys).Concat(SharedKeys))
        {
            Assert.True(Application.Current!.TryGetResource(key, theme, out var value) && value is not null, $"{key} missing in {variant}");
        }
    }

    [AvaloniaFact]
    public void Spacing_follows_the_4px_grid() =>
        Assert.Empty(OffGrid("Space1", "Space2", "Space3", "Space4", "Space6", "TileCellWidth", "TileCellHeight"));

    [AvaloniaFact]
    public void A_missing_spacing_key_is_named() => Assert.Equal(["Space9 missing"], OffGrid("Space1", "Space9"));

    // What is wrong with a spacing key, by name.
    private static List<string> OffGrid(params string[] keys)
    {
        var wrong = new List<string>();
        foreach (var key in keys)
        {
            if (!Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value) || value is not double size)
                wrong.Add($"{key} missing");
            else if (size % 4 != 0)
                wrong.Add($"{key} is {size}");
        }

        return wrong;
    }

    [AvaloniaFact]
    public void Curios_text_sizes_are_these()
    {
        double[] sizes =
        [
            .. Curio.App.Themes.TokenKeys.TextMetrics.Where(k => k.StartsWith("FontSize", StringComparison.Ordinal)).Select(k =>
            {
                Assert.True(Application.Current!.TryGetResource(k, ThemeVariant.Dark, out var value), $"{k} missing");
                return (double)value!;
            }),
        ];

        Assert.Equal([12, 13, 14, 16, 20, 26], sizes);   // nothing is drawn at 15
        Assert.True(Application.Current!.TryGetResource("FontSizeBody", ThemeVariant.Dark, out var body));
        Assert.Equal(14d, body);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    public void Tag_colours_are_readable(string variant)
    {
        var theme = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        foreach (var surface in new[] { "SurfaceBaseBrush", "SurfaceRaisedBrush" })
        {
            var background = Luminance(surface, theme);
            foreach (var key in TagKeys)
            {
                var text = Luminance(key, theme);
                var contrast = (Math.Max(text, background) + 0.05) / (Math.Min(text, background) + 0.05);
                Assert.True(contrast >= 4.5, $"{key} on {surface} in {variant}: {contrast:F2}:1");
            }
        }
    }

    // WCAG 2 relative luminance of an opaque brush.
    private static double Luminance(string key, ThemeVariant theme)
    {
        Assert.True(Application.Current!.TryGetResource(key, theme, out var value), $"{key} missing");
        var color = Assert.IsAssignableFrom<ISolidColorBrush>(value).Color;
        Assert.Equal(255, color.A);
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        static double Linear(byte channel)
        {
            var c = channel / 255.0;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
    }
}
