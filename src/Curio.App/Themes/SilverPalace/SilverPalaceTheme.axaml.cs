using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Curio.App.Controls;

namespace Curio.App.Themes.SilverPalace;

/// <summary>A night theme: deep blue, gold and cream.</summary>
public partial class SilverPalaceTheme : ThemePack
{
    public const string ThemeKey = "silver-palace";

    public SilverPalaceTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    public override bool HasLight => false;

    public override ITilePainter TilePainter { get; } = new SilverTilePainter();

    public override Control CreateHeader() => new SilverHeader();

    public override Control CreatePreviewFrame() => new SilverPreviewFrame();

    public override void Release()
    {
        ((SilverTilePainter)TilePainter).Release();
        SilverPictures.Release();
        Rosette.Release();
    }
}
