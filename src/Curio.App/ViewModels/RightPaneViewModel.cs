using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Services;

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
/// view-models, dropped into the slots the page lays out; this holds only which one is showing.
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
}