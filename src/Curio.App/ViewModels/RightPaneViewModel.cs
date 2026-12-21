using CommunityToolkit.Mvvm.ComponentModel;

namespace Curio.App.ViewModels;

/// <summary>Which tab of the right pane shows.</summary>
public enum RightPaneTab
{
    Info,
    Jobs,
    Review,
    Check,
}

/// <summary>One entry of the right pane's tab strip.</summary>
public sealed record RightPaneTabItem(RightPaneTab Key, string Title)
{
    /// <summary>What the tab strip's item template binds to.</summary>
    public string Header => Title;
}

/// <summary>
/// The right pane's tab strip. The panes themselves (Inspector, Jobs, Import review, Library check) are later tasks'
/// view-models, dropped into the slots the page lays out; this holds which one is showing, and the page shows only that
/// slot — four panes stacked on top of each other would all be up at once.
/// </summary>
public sealed partial class RightPaneViewModel : ObservableObject
{
    [ObservableProperty]
    private RightPaneTabItem _selected;

    /// <summary>The tabs, in the order the strip shows them.</summary>
    public IReadOnlyList<RightPaneTabItem> Tabs { get; } =
    [
        new(RightPaneTab.Info, Resources.Strings.PaneInfo),
        new(RightPaneTab.Jobs, Resources.Strings.PaneJobs),
        new(RightPaneTab.Review, Resources.Strings.PaneReview),
        new(RightPaneTab.Check, Resources.Strings.PaneCheck),
    ];

    public RightPaneViewModel() => _selected = Tabs[0];

    /// <summary>Which tab shows; the view binds the tab strip's selection to it.</summary>
    public RightPaneTab SelectedTab
    {
        get => Selected.Key;
        set => Selected = Tabs.First(t => t.Key == value);
    }

    /// <summary>The page binds each slot's visibility to the one that matches <see cref="SelectedTab"/>.</summary>
    public bool IsInfo => SelectedTab == RightPaneTab.Info;

    public bool IsJobs => SelectedTab == RightPaneTab.Jobs;

    public bool IsReview => SelectedTab == RightPaneTab.Review;

    public bool IsCheck => SelectedTab == RightPaneTab.Check;

    /// <summary>
    /// <see cref="SelectedTab"/> and the four <c>Is*</c> flags are computed from <see cref="Selected"/>, so they all have to
    /// be raised when it changes: without this the pane never follows the tab strip.
    /// </summary>
    partial void OnSelectedChanged(RightPaneTabItem value)
    {
        OnPropertyChanged(nameof(SelectedTab));
        OnPropertyChanged(nameof(IsInfo));
        OnPropertyChanged(nameof(IsJobs));
        OnPropertyChanged(nameof(IsReview));
        OnPropertyChanged(nameof(IsCheck));
    }
}