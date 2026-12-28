using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Styling;
using Curio.App.Controls;
using Curio.App.Themes.Curio;

namespace Curio.App.Themes.SilverPalace;

/// <summary>A night theme: deep blue, gold and cream.</summary>
public partial class SilverPalaceTheme : ThemePack
{
    public const string ThemeKey = "silver-palace";

    public SilverPalaceTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    public override bool HasLight => false;

    // The tile, header and preview frame are Curio's drawing in this theme's colours until it has its own.
    public override ITilePainter TilePainter { get; } = new CurioTilePainter();

    public override Control CreateHeader()
    {
        var header = new CurioHeader();
        // Curio's header gives its counts a colour of its own, unreadable on the cream plate of the open place.
        header.Styles.Add(new Style(s => s.OfType<ToggleButton>().Class("place").Class(":checked").Descendant()
            .OfType<TextBlock>().Class("count"))
        {
            Setters = { new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("BadgeTextBrush")) },
        });
        return header;
    }

    public override Control CreatePreviewFrame() => new CurioPreviewFrame();
}
