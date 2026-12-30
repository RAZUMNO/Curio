namespace Curio.App.Themes.Endfield;

/// <summary>What the header shows at a size.</summary>
/// <param name="Low">A low window: the header is 92 high instead of 116, and the places have no names.</param>
/// <param name="Names">The places' names.</param>
/// <param name="Words">The words beside the discs of Jobs … Settings.</param>
internal readonly record struct EndfieldHeaderLayout(bool Low, bool Names, bool Words)
{
    /// <summary>The header's width, and whether the window is high enough for pictures.</summary>
    public static EndfieldHeaderLayout For(double width, bool art) => new(!art, art && width >= 1040, art && width >= 1200);
}
