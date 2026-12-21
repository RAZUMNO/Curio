using CommunityToolkit.Mvvm.ComponentModel;

namespace Curio.App.ViewModels;

/// <summary>The tabs of the right pane.</summary>
public enum RightPaneTab { Info, Jobs, Review, Check }

/// <summary>Which tab of the right pane shows.</summary>
public sealed partial class RightPaneViewModel : ObservableObject
{
    [ObservableProperty]
    public partial RightPaneTab SelectedTab { get; set; } = RightPaneTab.Info;

    /// <summary><see cref="SelectedTab"/> as the tab strip's index (the view binds to it).</summary>
    public int SelectedIndex
    {
        get => (int)SelectedTab;
        set
        {
            if (value >= (int)RightPaneTab.Info && value <= (int)RightPaneTab.Check) SelectedTab = (RightPaneTab)value;
        }
    }

    partial void OnSelectedTabChanged(RightPaneTab value) => OnPropertyChanged(nameof(SelectedIndex));
}
