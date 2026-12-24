using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>One of the places in the header: Inbox, All files, Tags, Trash.</summary>
public sealed partial class PlaceViewModel(string key, string title, string iconKey, Action open) : ObservableObject
{
    public string Key { get; } = key;

    public string Title { get; } = title;

    public string IconKey { get; } = iconKey;

    public ICommand OpenCommand { get; } = new RelayCommand(open);

    /// <summary>Null until it was read.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(AccessibleName))]
    public partial int? Count { get; set; }

    public string CountText => Count?.ToString("N0", CultureInfo.CurrentCulture) ?? "";

    public string AccessibleName => Count is null ? Title
        : string.Format(CultureInfo.CurrentCulture, Strings.HeaderPlaceName, Title, CountText);

    /// <summary>Something waits there.</summary>
    [ObservableProperty]
    public partial bool Waits { get; set; }

    [ObservableProperty]
    public partial bool IsCurrent { get; set; }
}
