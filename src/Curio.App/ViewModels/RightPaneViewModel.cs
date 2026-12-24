using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Curio.App.ViewModels;

/// <summary>What the right side shows.</summary>
public enum RightPaneTab { Info, Jobs, Review, Check }

/// <summary>Which of its four contents the right side shows.</summary>
public sealed partial class RightPaneViewModel : ObservableObject
{
    /// <summary>Picking a tab here shows it in its column; a closed right side stays closed (<see cref="Open"/> opens it).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInfo), nameof(IsJobs), nameof(IsReview), nameof(IsCheck))]
    [NotifyPropertyChangedFor(nameof(JobsShown), nameof(ReviewShown), nameof(CheckShown))]
    public partial RightPaneTab SelectedTab { get; set; } = RightPaneTab.Info;

    /// <summary>A narrow window has the right side closed; this opens it over the grid.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown), nameof(JobsShown), nameof(ReviewShown), nameof(CheckShown))]
    public partial bool IsOpen { get; set; }

    /// <summary>The window is too narrow for a column of its own; the page sets it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShown), nameof(JobsShown), nameof(ReviewShown), nameof(CheckShown))]
    public partial bool IsOverlay { get; set; }

    /// <summary>The right side is on screen.</summary>
    public bool IsShown => !IsOverlay || IsOpen;

    public bool IsInfo => SelectedTab == RightPaneTab.Info;

    public bool IsJobs => SelectedTab == RightPaneTab.Jobs;

    public bool IsReview => SelectedTab == RightPaneTab.Review;

    public bool IsCheck => SelectedTab == RightPaneTab.Check;

    public bool JobsShown => IsJobs && IsShown;

    public bool ReviewShown => IsReview && IsShown;

    public bool CheckShown => IsCheck && IsShown;

    /// <summary>Shows <paramref name="tab"/>; pressed again, goes back to the file's information.</summary>
    [RelayCommand]
    public void Toggle(RightPaneTab tab)
    {
        // Already on screen: in its column the file's information is always there, and there is nothing to go back from.
        if (tab == SelectedTab && IsShown && (tab != RightPaneTab.Info || IsOpen)) ShowInfo();
        else Open(tab);
    }

    /// <summary>The user asked for <paramref name="tab"/>: a narrow window's right side opens with it.</summary>
    public void Open(RightPaneTab tab)
    {
        var same = tab == SelectedTab;
        SelectedTab = tab;
        IsOpen = true;
        // What looks at its tab being picked (to read it again) is told about one picked while closed, too.
        if (same) OnPropertyChanged(nameof(SelectedTab));
    }

    /// <summary>Back to the file's information; a narrow window's right side closes.</summary>
    [RelayCommand]
    public void ShowInfo()
    {
        SelectedTab = RightPaneTab.Info;
        IsOpen = false;
    }
}
