using Avalonia;
using Avalonia.Media;
using Curio.App.Controls;

namespace Curio.App.Themes.Curio;

/// <summary>Draws nothing yet: <see cref="TileView"/> still draws itself.</summary>
internal sealed class CurioTilePainter : ITilePainter
{
    public Size CellSize => new(168, 168);

    public void Measure(TileView tile, Size size)
    {
    }

    public void Paint(DrawingContext context, TileView tile, in TileState state)
    {
    }
}
