namespace Curio.App.Themes.SilverPalace;

/// <summary>What the header shows at a size.</summary>
/// <param name="Medallion">The rosette with the count, in the middle of the sky.</param>
/// <param name="Raven">The raven on the gold.</param>
/// <param name="Low">Both rows are low: no pictures, and a place's name stands beside its icon.</param>
internal readonly record struct SilverHeaderLayout(bool Medallion, bool Raven, bool Low)
{
    /// <summary>The header's width, and whether the window is high enough for pictures.</summary>
    public static SilverHeaderLayout For(double width, bool art) =>
        new(art && width >= 1100, art && width >= 1200, !art);
}
