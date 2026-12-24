using Curio.Core.Tags;

namespace Curio.App.Themes;

/// <summary>The tokens every theme pack must fill, and the pairs of them whose contrast is tested in every mode.</summary>
public static class TokenKeys
{
    private static readonly string[] Tags =
        [.. TagPalette.Names.Select(n => $"Tag{char.ToUpperInvariant(n[0])}{n[1..]}Brush")];

    // Where text can stand.
    private static readonly string[] Surfaces =
    [
        "ChromeBrush", "SurfaceBaseBrush", "SurfaceRaisedBrush", "FieldBrush", "HoverBrush", "SelectedBrush", "ChipBrush",
        "MatBrush",
    ];

    public static IReadOnlyList<string> Brushes { get; } =
    [
        .. Surfaces,
        "SeparatorBrush", "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "OnAccentBrush", "ShadeBrush",
        "FocusBrush", "DangerBrush", "OnDangerBrush", "ErrorTextBrush",
        "BannerInfoBrush", "BannerWarningBrush", "BannerErrorBrush", "DropHighlightBrush",
        "BadgeBackgroundBrush", "BadgeTextBrush", "FolderBackBrush", "FolderFrontBrush", "FolderPrintBrush",
        "FolderSheenBrush", "FolderLabelBrush", "FolderInkBrush", "FolderBrassBrush",
        .. Tags,
    ];

    public static IReadOnlyList<string> Icons { get; } =
    [
        "InboxGeometry", "FilesGeometry", "TagsGeometry", "TrashGeometry", "SearchGeometry",
        "PlusGeometry", "ArrowGeometry", "JobsGeometry", "ReviewGeometry", "CheckGeometry",
        "SunGeometry", "MoonGeometry", "SettingsGeometry", "CloseGeometry", "PickGeometry",
        "SortGeometry", "FolderGeometry", "InfoGeometry", "MoreGeometry", "CopyGeometry",
        "RestoreGeometry", "UndoGeometry", "WarningGeometry", "ErrorGeometry",
        "WindowMinimizeGeometry", "WindowMaximizeGeometry", "WindowRestoreGeometry", "WindowCloseGeometry",
        "PlaceholderImageGeometry", "PlaceholderVideoGeometry", "PlaceholderAnimationGeometry", "PlaceholderVectorGeometry",
        "PlaceholderOtherGeometry", "PlaceholderUnsupportedGeometry", "PlaceholderQuarantinedGeometry",
    ];

    public static IReadOnlyList<string> Metrics { get; } =
    [
        "Space1", "Space2", "Space3", "Space4", "Space6",
        "FontSizeSmall", "FontSizeSecondary", "FontSizeBody", "FontSizeSection", "FontSizeHeading", "FontSizeLarge",
        "FontSizeTitle",
        "ContentControlThemeFontFamily", "TileRadius", "TileCellWidth", "TileCellHeight",
    ];

    public static IReadOnlyList<(string Text, string Surface, double Least)> Pairs { get; } = BuildPairs();

    private static List<(string Text, string Surface, double Least)> BuildPairs()
    {
        var pairs = new List<(string, string, double)>();
        foreach (var text in (string[])["TextPrimaryBrush", "TextSecondaryBrush", .. Tags])
            pairs.AddRange(Surfaces.Select(surface => (text, surface, 4.5)));
        foreach (var banner in (string[])["BannerInfoBrush", "BannerWarningBrush", "BannerErrorBrush"])
            pairs.Add(("TextPrimaryBrush", banner, 4.5));
        pairs.Add(("ErrorTextBrush", "SurfaceBaseBrush", 4.5));
        pairs.Add(("ErrorTextBrush", "SurfaceRaisedBrush", 4.5));
        pairs.Add(("OnAccentBrush", "AccentBrush", 4.5));
        pairs.Add(("OnDangerBrush", "DangerBrush", 4.5));
        pairs.Add(("BadgeTextBrush", "BadgeBackgroundBrush", 4.5));
        foreach (var mark in (string[])["AccentBrush", "FocusBrush"])
        {
            foreach (var surface in (string[])["ChromeBrush", "SurfaceBaseBrush", "SurfaceRaisedBrush", "HoverBrush", "SelectedBrush"])
                pairs.Add((mark, surface, 3));
        }

        return pairs;
    }
}
