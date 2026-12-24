using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Curio.App.Controls;

namespace Curio.App.Themes.Curio;

/// <summary>The default theme: dark green with brass, pale green with teal.</summary>
public partial class CurioTheme : ThemePack
{
    public const string ThemeKey = "curio";

    public CurioTheme() => AvaloniaXamlLoader.Load(this);

    public override string Key => ThemeKey;

    public override ITilePainter TilePainter { get; } = new CurioTilePainter();

    public override Control CreateHeader() => new CurioHeader();

    // Empty until the new right side puts it on screen.

    public override Control CreatePreviewFrame() => new Border();
}
