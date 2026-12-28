using Avalonia.Media;

namespace Curio.App.Controls;

/// <summary>
/// An icon that <see cref="ThemeIcon"/> fills instead of stroking it. A theme pack may give one under an icon key that
/// only <see cref="ThemeIcon"/> draws.
/// </summary>
public sealed class FilledIcon
{
    public Geometry? Data { get; set; }

    /// <summary>The side of the square <see cref="Data"/> is drawn on.</summary>
    public double Grid { get; set; } = 32;
}
