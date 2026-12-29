using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Curio.App.Controls;

namespace Curio.App.Themes.Endfield;

/// <summary>The theme of Arknights: Endfield's menus: black or grey-white, yellow, white pills and height lines.</summary>
public partial class EndfieldTheme : ThemePack
{
    public const string ThemeKey = "endfield";

    public EndfieldTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    public override ITilePainter TilePainter { get; } = new EndfieldTilePainter();

    public override Control CreateHeader() => new EndfieldHeader();

    public override Control CreatePreviewFrame() => new EndfieldPreviewFrame();

    public override void Release() => ContourLines.Release();
}
