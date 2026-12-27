namespace Curio.App.ViewModels;

/// <summary>What a small window hides (spec §6.5).</summary>
/// <param name="PanelLabels">The names beside the Jobs … Settings icons.</param>
/// <param name="RightOverlay">The right side is closed, and opens over the grid.</param>
/// <param name="PlaceLabels">The names of the places.</param>
/// <param name="SidebarKeys">The keys at the bottom of the sidebar.</param>
/// <param name="Art">The big pictures behind the sidebar.</param>
public sealed record PageLayout(bool PanelLabels, bool RightOverlay, bool PlaceLabels, bool SidebarKeys, bool Art)
{
    /// <summary>The page's size and the width of the search box in it.</summary>
    public static PageLayout For(double width, double height, double searchWidth) =>
        new(width >= 1200, width < 1040, searchWidth >= 240, height >= 700, height >= 700);
}
