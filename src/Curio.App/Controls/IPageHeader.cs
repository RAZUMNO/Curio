using Avalonia.Controls;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>What the library page needs of a theme's header.</summary>
public interface IPageHeader
{
    /// <summary>Where the sidebar ends and the page begins, from the header's left.</summary>
    double SidebarEdge { set; }

    /// <summary>The most <see cref="SidebarEdge"/> can be with all of the header still in the window.</summary>
    double SidebarRoom { get; }

    /// <summary><see cref="SidebarRoom"/> changed.</summary>
    event Action? SidebarRoomChanged;

    /// <summary>The header shows the number of what shows, so the title row does not.</summary>
    bool ShowsCount { get; }

    /// <summary><see cref="ShowsCount"/> changed.</summary>
    event Action? ShowsCountChanged;

    /// <summary>The search box's field; its width decides what a narrow header hides.</summary>
    Control SearchField { get; }

    void FocusSearch();

    /// <summary>Puts the focus on the button that opens <paramref name="tab"/>.</summary>
    void FocusPanel(RightPaneTab tab);
}
