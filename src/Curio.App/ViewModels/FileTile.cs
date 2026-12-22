using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.ViewModels;

/// <summary>One file in the grid. Only the id is known at first; the thumbnail, badge and state are loaded for the visible range.</summary>
public sealed partial class FileTile(long id) : ObservableObject
{
    public long Id { get; } = id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Placeholder))]
    public partial Bitmap? Thumbnail { get; set; }

    /// <summary>The frame of the preview loop to draw instead of the thumbnail, or null (the player sets it).</summary>
    [ObservableProperty]
    public partial Bitmap? PreviewFrame { get; set; }

    /// <summary>The same <see cref="PreviewFrame"/> bitmap holds another frame now: whoever draws it draws again.</summary>
    internal void FrameChanged() => OnPropertyChanged(nameof(PreviewFrame));

    [ObservableProperty]
    public partial string? Badge { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Placeholder), nameof(State), nameof(Tooltip))]
    public partial TileInfo? Info { get; set; }

    public DecodeState? State => Info?.State;

    /// <summary><see cref="TilePlaceholder.None"/> while a thumbnail shows, or before anything is known.</summary>
    public TilePlaceholder Placeholder => Thumbnail is not null || Info is null ? TilePlaceholder.None : TileBadges.PlaceholderFor(Info);

    public string? Tooltip => State == DecodeState.Quarantined ? Strings.GridQuarantinedTooltip : null;
}
