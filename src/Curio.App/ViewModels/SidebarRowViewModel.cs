using System.Globalization;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>What a folder's and a smart folder's row show alike.</summary>
public abstract partial class SidebarRowViewModel(long id) : ObservableObject
{
    public long Id { get; } = id;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial string Name { get; set; } = "";

    /// <summary>How many files opening it shows; null until it was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(AccessibleName))]
    public partial int? Count { get; set; }

    public string CountText => Count?.ToString("N0", CultureInfo.CurrentCulture) ?? "";

    public string AccessibleName => Count is null ? Name
        : string.Format(CultureInfo.CurrentCulture, Strings.HeaderPlaceName, Name, CountText);

    /// <summary>It is what the page shows.</summary>
    [ObservableProperty]
    public partial bool IsCurrent { get; set; }

    /// <summary>The cover, while the row is on screen.</summary>
    [ObservableProperty]
    public partial Bitmap? Cover { get; set; }

    /// <summary>The file whose cover shows or is being read; only <see cref="SidebarCovers"/> sets it.</summary>
    internal long? CoverFile { get; set; }
}
