using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Curio.App.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Themes.SilverPalace;

/// <summary>Silver Palace's header. Its data context is the <see cref="LibraryPageViewModel"/>.</summary>
public partial class SilverHeader : PageHeader
{
    private const double GoldWidth = 1152;   // the gold's tile as drawn, from 1800 x 200
    private const double GoldHeight = 128;
    private const double BandHeight = 80;
    private const int GrainWidth = 234;      // the surface of a dark plate
    private const double RavenWidth = 372;
    private const double Side = 18;          // from the window's edges
    private const double Least = 240;        // the search box

    private SilverHeaderLayout? _layout;
    private double _namesWidth;      // the places' row with their names, as last seen
    private double _goldScale;
    private Bitmap? _ravenPicture, _goldPicture, _grainPicture;

    public SilverHeader()
    {
        InitializeComponent();
        LayoutUpdated += (_, _) => Fit();
    }

    // The sidebar does not reach up into this header.
    public override double SidebarEdge
    {
        set { }
    }

    public override double SidebarRoom => double.PositiveInfinity;

    public override event Action? SidebarRoomChanged
    {
        add { }
        remove { }
    }

    public override bool ShowsCount => _layout?.Medallion == true;

    public override event Action? ShowsCountChanged;

    public override Control SearchField => Search.Field;

    protected override Button? PanelButton(RightPaneTab tab) => tab switch
    {
        RightPaneTab.Jobs => JobsButton,
        RightPaneTab.Review => ReviewButton,
        RightPaneTab.Check => CheckButton,
        _ => null,
    };

    private void Fit()
    {
        if (DataContext is not LibraryPageViewModel page || Bounds.Width <= 0) return;
        var layout = SilverHeaderLayout.For(Bounds.Width, page.Layout.Art);
        if (layout != _layout) Show(layout);
        Classes.Set("bare", !page.Layout.PanelLabels);
        FitPlaces(page);
        FitSearch(layout);
        FitPictures(layout);
    }

    private void Show(SilverHeaderLayout layout)
    {
        var showed = ShowsCount;
        _layout = layout;
        Classes.Set("low", layout.Low);
        Rows.RowDefinitions[0].Height = new GridLength(layout.Low ? 48 : 72);
        Rows.RowDefinitions[1].Height = new GridLength(layout.Low ? 56 : 80);
        Medallion.IsVisible = CountSaid.IsVisible = layout.Medallion;
        Raven.IsVisible = layout.Raven;
        if (ShowsCount != showed) ShowsCountChanged?.Invoke();
    }

    // The places drop their names only when their own row is too full. Decided by the width with names, seen or
    // remembered, so it cannot swing to and fro.
    private void FitPlaces(LibraryPageViewModel page)
    {
        if (!Classes.Contains("bareplaces")) _namesWidth = PlacesList.DesiredSize.Width;
        var needed = Side + _namesWidth + Panels.Spacing + Panels.DesiredSize.Width + Side;
        Classes.Set("bareplaces", !page.Layout.PlaceLabels || needed > Bounds.Width);
    }

    // The search box and Add files end at the right. Beside the medallion they keep clear of what it draws, and the box is
    // never narrower than 240: below that the medallion has gone.
    private void FitSearch(SilverHeaderLayout layout)
    {
        var low = layout.Low;
        var captions = low ? Captions.Bounds.Width + 8 : Side;
        SearchGroup.Margin = new Thickness(0, low ? 7 : 31, captions, 0);
        var add = AddSlot.DesiredSize.Width;
        var room = layout.Medallion ? (Bounds.Width / 2) - 210 : Bounds.Width - captions - LibraryMenuButton.Bounds.Right - 16;
        var width = Math.Max(Least, Math.Min(466, room) - (add > 0 ? add + SearchGroup.Spacing : 0));
        if (SearchSlot.Width != width) SearchSlot.Width = width;
    }

    private void FitPictures(SilverHeaderLayout layout)
    {
        var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        if (layout.Raven)
        {
            var raven = SilverPictures.Hold(ref _ravenPicture, "silver-raven.png", (int)Math.Ceiling(RavenWidth * scale), 1000);
            if (!ReferenceEquals(Raven.Source, raven)) Raven.Source = raven;
        }
        else
        {
            Raven.Source = null;
            SilverPictures.Drop(ref _ravenPicture);
        }

        if (_goldScale == scale) return;
        _goldScale = scale;
        Resources["PlateGrainBrush"] = new ImageBrush(SilverPictures.Hold(ref _grainPicture, "silver-plate.webp", GrainWidth, GrainWidth))
        {
            Stretch = Stretch.UniformToFill,
        };
        // Every other tile mirrored, so that no seam shows.
        Gold.Background = new ImageBrush(SilverPictures.Hold(ref _goldPicture, "silver-gold.jpg", (int)Math.Ceiling(GoldWidth * scale), 1800))
        {
            TileMode = TileMode.FlipX,
            // The part that shows, as the source: Avalonia takes a destination that starts left of or above 0 the other way
            // round, and the picture's lower edge then runs across the band.
            SourceRect = new RelativeRect(0, 20 / GoldHeight, 1, BandHeight / GoldHeight, RelativeUnit.Relative),
            DestinationRect = new RelativeRect(0, 0, GoldWidth, BandHeight, RelativeUnit.Absolute),
        };
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Raven.Source = null;
        Gold.Background = null;
        _goldScale = 0;
        SilverPictures.Drop(ref _ravenPicture);
        SilverPictures.Drop(ref _goldPicture);
        Resources.Remove("PlateGrainBrush");
        SilverPictures.Drop(ref _grainPicture);
    }
}
