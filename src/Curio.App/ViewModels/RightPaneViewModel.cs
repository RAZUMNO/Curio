using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Curio.App.ViewModels;

/// <summary>What the right side shows.</summary>
public enum RightPaneTab { Info, Jobs, Review, Check }

/// <summary>Which of its four contents the right side shows.</summary>
public sealed partial class RightPaneViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInfo), nameof(IsJobs), nameof(IsReview), nameof(IsCheck))]
    public partial RightPaneTab SelectedTab { get; set; } = RightPaneTab.Info;

    /// <summary>A narrow window has the right side closed; this opens it over the grid.</summary>
    [ObservableProperty]
    public partial bool IsOpen { get; set; }

    public bool IsInfo => SelectedTab == RightPaneTab.Info;

    public bool IsJobs => SelectedTab == RightPaneTab.Jobs;

    public bool IsReview => SelectedTab == RightPaneTab.Review;

    public bool IsCheck => SelectedTab == RightPaneTab.Check;

    /// <summary>Shows <paramref name="tab"/>; pressed again, goes back to the file's information.</summary>
    [RelayCommand]
    public void Toggle(RightPaneTab tab)
    {
        if (tab == SelectedTab && (tab != RightPaneTab.Info || IsOpen))
        {
            ShowInfo();
            return;
        }

        SelectedTab = tab;
        IsOpen = true;
    }

    /// <summary>Back to the file's information; a narrow window's right side closes.</summary>
    [RelayCommand]
    public void ShowInfo()
    {
        SelectedTab = RightPaneTab.Info;
        IsOpen = false;
    }
}
