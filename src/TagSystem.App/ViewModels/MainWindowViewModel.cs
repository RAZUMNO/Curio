using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using TagSystem.App.Resources;

namespace TagSystem.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    public MainWindowViewModel(int demoItemCount = 0)
    {
        Navigation =
        [
            new NavItem("inbox", Strings.NavInbox),
            new NavItem("all", Strings.NavAllFiles),
            new NavItem("folders", Strings.NavFolders),
            new NavItem("smart", Strings.NavSmartFolders),
            new NavItem("downloads", Strings.NavDownloads),
        ];
        SelectedNavigation = Navigation[0];
        Items = demoItemCount > 0 ? Enumerable.Range(0, demoItemCount).ToArray() : [];
        StatusText = string.Format(CultureInfo.CurrentCulture, Strings.StatusItemCount, Items.Count);
    }

    public IReadOnlyList<NavItem> Navigation { get; }

    [ObservableProperty]
    public partial NavItem? SelectedNavigation { get; set; }

    /// <summary>Grid items. M0: placeholder indices; M1 replaces them with file tiles.</summary>
    public IReadOnlyList<int> Items { get; }

    public bool IsEmpty => Items.Count == 0;

    public string StatusText { get; }
}
