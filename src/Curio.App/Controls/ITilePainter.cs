using Avalonia;
using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>What a tile shows besides its file: how the grid treats it at the moment.</summary>
public readonly record struct TileState(bool Selected, bool Hovered, bool Focused);

/// <summary>
/// A theme's drawing of one grid tile, for <see cref="TileView"/>. A painter creates no controls per tile.
/// </summary>
public interface ITilePainter
{
    /// <summary>The least size of a grid cell: the tile and half of the gap on every side.</summary>
    Size CellSize { get; }

    void Measure(TileView tile, Size size);

    void Paint(DrawingContext context, TileView tile, in TileState state);
}
