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
    /// <summary>The word stored in the settings.</summary>
    public abstract string Key { get; }

    /// <summary>False for a theme with one version, a dark one.</summary>
    public virtual bool HasLight => true;

    /// <summary>A new header; its data context is the <c>LibraryPageViewModel</c>.</summary>
    public abstract Control CreateHeader();

    /// <summary>A new frame for the preview; its data context is the <c>PreviewViewModel</c>.</summary>
    public abstract Control CreatePreviewFrame();

    public abstract ITilePainter TilePainter { get; }

    /// <summary>Frees the decoded pictures. Called once the next pack is in place.</summary>
    public virtual void Release()
    {
    }
}
