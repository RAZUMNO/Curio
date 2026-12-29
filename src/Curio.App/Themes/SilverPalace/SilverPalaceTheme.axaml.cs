using Avalonia.Controls;
using Avalonia.Markup.Xaml;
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

    // The tile and preview frame are Curio's drawing in this theme's colours until it has its own.
    public override ITilePainter TilePainter { get; } = new CurioTilePainter();

    public override Control CreateHeader() => new SilverHeader();

    public override Control CreatePreviewFrame() => new CurioPreviewFrame();

    public override void Release()
    {
        SilverPictures.Release();
        Rosette.Release();
    }
}
