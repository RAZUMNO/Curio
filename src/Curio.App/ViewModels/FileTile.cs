using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.Core.Import;

namespace Curio.App.ViewModels;

/// <summary>One file in the grid. Only the id is known at first; the thumbnail, badge and state are loaded for the visible range.</summary>
public sealed partial class FileTile(long id) : ObservableObject
{
    public long Id { get; } = id;

    [ObservableProperty]
    public partial Bitmap? Thumbnail { get; set; }

    [ObservableProperty]
    public partial string? Badge { get; set; }

    [ObservableProperty]
    public partial DecodeState? State { get; set; }
}
