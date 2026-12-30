using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using Curio.App.Controls;
using Curio.Online.Downloads;

namespace Curio.App.Themes;

/// <summary>
/// One theme: its tokens and control looks (the styles themselves), its header, its preview frame and its grid tile.
/// A compiled class, so that the NativeAOT app needs no reflection. Only the pack that shows exists
/// (<see cref="ThemeService"/>).
/// </summary>
public abstract class ThemePack : Styles
{
    private static readonly string[] FontKeys = ["ContentControlThemeFontFamily", "HeadingFontFamily"];

    private FontFamily? _font;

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

    /// <summary>The font the theme offers for download; null for none.</summary>
    public virtual OptionalFont? OptionalFont => null;

    /// <summary>Whether <see cref="UseFont"/> has a font in.</summary>
    internal bool WearsFont => _font is not null;

    /// <summary>
    /// Puts <paramref name="family"/> before the pack's own font list, for text and headings, so that the list's fonts
    /// give the letters it lacks. Null takes it out.
    /// </summary>
    public void UseFont(FontFamily? family)
    {
        if (ReferenceEquals(family, _font)) return;
        _font = family;
        Fit(family is not null);
        foreach (var key in FontKeys)
        {
            // The pack's own entry is in a dictionary merged into Resources, which an entry of Resources itself hides.
            Resources.Remove(key);
            if (family is not null && TryGetResource(key, null, out var own) && own is FontFamily list)
                Resources[key] = new FontFamily($"{Listed(family)}, {Listed(list)}");
        }
    }

    /// <summary>
    /// Sets the pack's shapes for the line of its own font, or of the optional one, so that the words stand in the middle
    /// with either. The font itself is never changed.
    /// </summary>
    protected virtual void Fit(bool optionalFont)
    {
    }

    // A family as the text that makes it again. Avalonia keeps a list of several behind a word of its own.
    private static string Listed(FontFamily family)
    {
        const string several = "compositefont:";
        if (family.Key?.Source.OriginalString is not { } source) return family.Name;
        return source.StartsWith(several, StringComparison.Ordinal) ? source[several.Length..] : $"{source}#{family.Name}";
    }

    /// <summary>Frees the decoded pictures. Called once the next pack is in place.</summary>
    public virtual void Release()
    {
    }
}

/// <summary>A font a theme can use but does not come with: it is downloaded only when the user asks.</summary>
/// <param name="Key">The name of its folder, and the word remembered once the user was asked about it.</param>
/// <param name="Family">The family's name in the files.</param>
/// <param name="Files">A file for each weight.</param>
/// <param name="Licence">
/// The licence's text, kept beside the copies and never loaded as a font; its address is also the page that is shown.
/// The font is there when all of these files are.
/// </param>
public sealed record OptionalFont(string Key, string Family, IReadOnlyList<PinnedFile> Files, PinnedFile Licence);
