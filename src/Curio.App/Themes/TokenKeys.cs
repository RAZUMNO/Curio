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
        "RowHoverBrush",
        "MatBrush",
    ];

    public static IReadOnlyList<string> Brushes { get; } =
    [
        .. Surfaces,
        "SeparatorBrush", "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "OnAccentBrush", "OnAccentFillBrush", "ShadeBrush",
        "FocusBrush", "DangerBrush", "OnDangerBrush", "ErrorTextBrush",
        "BannerInfoBrush", "BannerWarningBrush", "BannerErrorBrush", "DropHighlightBrush",
        "FieldLineBrush", "LinkBrush", "TextSelectionBrush", "LiftBrush", "PressBrush",
        "CloseHoverBrush", "ClosePressedBrush", "OnCloseBrush",
        "BadgeBackgroundBrush", "BadgeTextBrush", "FolderBackBrush", "FolderFrontBrush", "FolderPrintBrush",
        "FolderSheenBrush", "FolderLabelBrush", "FolderInkBrush", "FolderBrassBrush",
        "MessageBrush", "MessageTextBrush", "MessageLinkBrush",
        "StartNameBrush",
        .. Tags,
    ];

    /// <summary>What fills the main buttons and the panes; a gradient or see-through, unlike <see cref="Brushes"/>.
    /// Every stop of <c>AccentFillBrush</c> stands behind <c>OnAccentFillBrush</c>.</summary>
    public static IReadOnlyList<string> Fills { get; } =
        ["AccentFillBrush", "SidebarFillBrush", "PageFillBrush", "PanelFillBrush"];

    /// <summary>The text sizes, line heights and the headings' font of a theme.</summary>
    public static IReadOnlyList<string> TextMetrics { get; } =
    [
        "FontSizeSmall", "FontSizeSecondary", "FontSizeBody", "FontSizeHeading", "FontSizeLarge", "FontSizeTitle",
        "BodyLineHeight", "TitleLineHeight", "InfoNameLineHeight", "DialogSmallLineHeight",
        "HeadingFontFamily", "HeadingFontWeight", "AppNameFontWeight",
    ];

    /// <summary>Control templates that each pack gives its own.</summary>
    public static IReadOnlyList<string> Templates { get; } = ["BackdropTemplate"];

    /// <summary>Stroked geometries; where only <c>ThemeIcon</c> draws a key, a <c>FilledIcon</c> may stand instead.</summary>
    public static IReadOnlyList<string> Icons { get; } =
    [
        "InboxGeometry", "FilesGeometry", "TagsGeometry", "TrashGeometry", "SearchGeometry",
        "PlusGeometry", "ArrowGeometry", "BackGeometry", "JobsGeometry", "ReviewGeometry", "CheckGeometry",
        "SunGeometry", "MoonGeometry", "SettingsGeometry", "CloseGeometry", "PickGeometry",
        "WarningGeometry", "ErrorGeometry", "RingGeometry",
        "WindowMinimizeGeometry", "WindowMaximizeGeometry", "WindowRestoreGeometry", "WindowCloseGeometry",
        "PlaceholderImageGeometry", "PlaceholderVideoGeometry", "PlaceholderAnimationGeometry", "PlaceholderVectorGeometry",
        "PlaceholderOtherGeometry", "PlaceholderUnsupportedGeometry", "PlaceholderQuarantinedGeometry",
    ];

    /// <summary>What a theme draws for itself: its logo (a data template) and the pictures of the empty pages (geometries,
    /// drawn like the icons at 56 px).</summary>
    public static IReadOnlyList<string> Pictures { get; } =
    [
        "LogoTemplate", "EmptyInboxGeometry", "EmptyLibraryGeometry", "EmptyFolderGeometry", "EmptySearchGeometry",
        "EmptyTrashGeometry", "EmptyTagsGeometry",
    ];

    /// <summary>The metrics every theme has alike: Themes/Shared.axaml holds them.</summary>
    public static IReadOnlyList<string> SharedMetrics { get; } =
    [
        "Space1", "Space2", "Space3", "Space4", "Space6", "UnseenBorderThickness",
        "TitleRowHeight", "TitleTextMargin", "TitleNameMinWidth", "TitleParentsMinWidth", "SortArrowSize",
        "SortArrowGap", "FeedbackMargin",
        "TagsPageTopPadding", "TagsPageFilterWidth", "TagsPageGroupsMargin", "TagsPageHeadMargin", "TagsPageHeadHeight",
        "TagsPageHeadBorderThickness", "TagsPageHeadNameMargin", "TagsPageDotMargin", "TagsPageListMargin", "TagsPageRowPadding", "TagsPageRowMargin",
        "TagsPageRowHeight", "TagsPageColumnGap", "TagsPageSynonymMaxWidth", "TagsPageGroupColumn", "TagsPageNumberColumn",
        "TagsPageEmptyMargin", "TagsPageStripBorderThickness", "TagsPageStripPadding", "TagsPageStripRulesMaxHeight",
        "TagsPageRuleColumn", "TagsPageEditorMargin", "TagsPageEditorPadding", "TagsPageEditorNameWidth", "TagsPageSwatchPadding", "TagsPageSwatchSize",
        "ThemeCardColumnGap", "ThemeCardRowGap", "ThemeCardPadding", "ThemeCardPictureHeight", "ThemeCardNameHeight",
        "ThemeCardNameMargin", "ThemeCardFrameThickness", "ThemeCardFocusMargin", "ThemeCardTickSize",
        "StartLogoMargin", "StartNameMargin", "StartIntroMargin", "StartMessageMargin", "StartUpdatesMargin",
        "OpeningCancelHeight", "TitleStripHeight", "TitleStripTitleMargin", "ToolContentPadding", "ToolBarPadding", "ToolBarBorderThickness",
        "ThumbControlsHeight", "ThumbControlsMargin",
        "SidebarPadding", "SidebarHeadingMargin", "SidebarSubheadingMargin", "SidebarHeadingHeight", "SidebarRowHeight",
        "SidebarRowMargin", "SidebarRowPadding", "SidebarIconMargin", "SidebarCountMargin", "SidebarNameMargin", "FolderArrowSize",
        "FolderDropBorderThickness", "SidebarKeysMargin", "SidebarKeyGap", "SidebarKeyLabelGap", "SidebarFoldersMinHeight",
        "TagGroupColumn", "TagGroupNamePadding", "TagGroupMargin", "TagChipGap", "FocusOutlineGap", "SidebarMinWidth", "ContentMinWidth", "InspectorMinWidth", "RatingSegmentPadding", "TagBoxIconSize", "TagBoxIconMargin",
        "PanelHeaderMargin", "PanelTitleMargin", "PanelActionMargin", "PanelPadding", "PanelTopPadding", "PanelEntryPadding",
        "PanelEntryBorderThickness", "PanelBarBorderThickness", "PanelGroupPadding", "PanelQuietLeadMargin", "PanelReportMargin",
        "PanelRowPadding", "PanelPictureHeight", "PanelPictureIconSize",
        "DialogMaxHeight", "DialogTitleMargin", "DialogContentMargin", "DialogFooterMargin",
        "DialogNoteMargin", "DialogPickerHeight", "DialogTreeMargin", "DialogRowPadding", "DialogRowsBorderThickness",
        "DialogRowsPadding", "DialogRowsMargin", "DialogUnusedHeight", "DialogBackupHeight",
        "WideDialogWidth", "SettingsWindowWidth", "SettingsWindowHeight", "SettingsMinWidth", "SettingsMinHeight", "SettingsListWidth",
        "SettingsListPadding", "SettingsRowHeight", "SettingsRowPadding", "SettingsSectionPadding", "SettingsAppearancePadding",
        "SettingsFieldGap", "SettingsNumberWidth", "SettingsChoiceWidth", "FieldErrorIconSize", "FieldErrorIconMargin",
        "BandTitleMargin", "BandFooterPadding", "BandTopBorderThickness",
    ];

    /// <summary>The font, shapes and tile of a theme: each pack gives its own.</summary>
    public static IReadOnlyList<string> PackMetrics { get; } =
    [
        "ContentControlThemeFontFamily", "TilePainter", "TileCellWidth", "TileCellHeight", "GridPadding", "TileRadius", "ControlRadius",
        "SmallRadius", "ItemRadius", "PlaceRadius", "FocusRadius", "EnterRadius", "BadgeRadius", "PageSidebarReach",
        "RaisedShadow", "StartLogoSize", "StartLogoLowSize", "BesideButtonPadding", "SidebarWidth", "InspectorWidth",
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
        pairs.Add(("StartNameBrush", "SurfaceBaseBrush", 4.5));
        pairs.Add(("ErrorTextBrush", "SurfaceRaisedBrush", 4.5));
        pairs.Add(("OnAccentBrush", "AccentBrush", 4.5));
        pairs.Add(("OnDangerBrush", "DangerBrush", 4.5));
        // The quiet danger button, and the unmarked danger button of a dialog.
        foreach (var surface in (string[])["SurfaceBaseBrush", "SurfaceRaisedBrush", "HoverBrush"])
            pairs.Add(("DangerBrush", surface, 4.5));
        pairs.Add(("BadgeTextBrush", "BadgeBackgroundBrush", 4.5));
        pairs.Add(("MessageTextBrush", "MessageBrush", 4.5));
        pairs.Add(("MessageLinkBrush", "MessageBrush", 4.5));
        pairs.Add(("OnCloseBrush", "CloseHoverBrush", 4.5));
        foreach (var mark in (string[])["AccentBrush", "FocusBrush"])
        {
            foreach (var surface in (string[])["ChromeBrush", "SurfaceBaseBrush", "SurfaceRaisedBrush", "HoverBrush", "SelectedBrush"])
                pairs.Add((mark, surface, 3));
        }

        string[] behindFields =
            ["ChromeBrush", "SurfaceBaseBrush", "SurfaceRaisedBrush", "FieldBrush", "HoverBrush", "SelectedBrush"];
        foreach (var surface in behindFields)
        {
            pairs.Add(("FieldLineBrush", surface, 3));
            pairs.Add(("LinkBrush", surface, 4.5));
        }

        foreach (var banner in (string[])["BannerInfoBrush", "BannerWarningBrush", "BannerErrorBrush"])
            pairs.Add(("LinkBrush", banner, 4.5));
        // Selected text: readable, and seen against the field.
        pairs.Add(("TextPrimaryBrush", "TextSelectionBrush", 4.5));
        pairs.Add(("TextSelectionBrush", "FieldBrush", 2));

        return pairs;
    }
}
