using Avalonia.Controls;
using Avalonia.Styling;
using Curio.App.Controls;

namespace Curio.App.Themes;

/// <summary>
/// One theme: its tokens and control looks (the styles themselves), its header, its preview frame and its grid tile.
/// A compiled class, so that the NativeAOT app needs no reflection. Only the pack that shows exists
/// (<see cref="ThemeService"/>).
/// </summary>
public abstract class ThemePack : Styles
{
    protected ThemePack()
    {
        // What the grid takes from the pack, through resources, so that each pack brings its own. In a child of their
        // own: a pack's XAML replaces its Resources. TilePainter is read here, so it has to be set by an initializer.
        var tiles = new Styles();
        tiles.Resources["TilePainter"] = TilePainter;
        tiles.Resources["TileCellWidth"] = TilePainter.CellSize.Width;
        tiles.Resources["TileCellHeight"] = TilePainter.CellSize.Height;
        Add(tiles);
    }

    /// <summary>The word stored in the settings.</summary>
    public abstract string Key { get; }

    /// <summary>False for a theme with one version, a dark one.</summary>
    public virtual bool HasLight => true;

    /// <summary>A new header; its data context is the <c>LibraryPageViewModel</c>.</summary>
    public abstract Control CreateHeader();

    /// <summary>A new frame for the preview; its data context is the <c>PreviewViewModel</c>.</summary>
    public abstract Control CreatePreviewFrame();

    /// <summary>Set by an initializer: the constructor of this class reads it.</summary>
    public abstract ITilePainter TilePainter { get; }

    /// <summary>Frees the decoded pictures. Called once the next pack is in place.</summary>
    public virtual void Release()
    {
    }
}
