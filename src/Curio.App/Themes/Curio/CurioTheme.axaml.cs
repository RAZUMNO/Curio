using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Curio.App.Controls;

namespace Curio.App.Themes.Curio;

/// <summary>The default theme: dark green with brass, pale green with teal.</summary>
public partial class CurioTheme : ThemePack
{
    public const string ThemeKey = "curio";

    public CurioTheme()
    {
        AvaloniaXamlLoader.Load(this);
        // What the grid takes from the pack: through resources, so that another pack brings its own.
        Resources["TilePainter"] = TilePainter;
        Resources["TileCellWidth"] = TilePainter.CellSize.Width;
        Resources["TileCellHeight"] = TilePainter.CellSize.Height;
    }

    public override string Key => ThemeKey;

    public override ITilePainter TilePainter { get; } = new CurioTilePainter();

    // Both are empty until the new page layout puts them on screen.
    public override Control CreateHeader() => new Border();

    public override Control CreatePreviewFrame() => new Border();
}
