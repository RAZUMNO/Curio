using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;

namespace Curio.App.Controls;

/// <summary>
/// What every theme's header does: it follows the theme while on screen, turns the Jobs ring where things may move
/// (<c>PageHeader.axaml</c>) and hands the focus to a panel's button. Its data context is the
/// <see cref="LibraryPageViewModel"/>.
/// </summary>
public abstract class PageHeader : UserControl, IPageHeader
{
    private ThemeService? _themes;   // followed while on screen

    /// <summary>Test seam: whether anything may move.</summary>
    internal Func<bool> Animations { get; set; } = AnimationSettings.AnimationsEnabled;

    public abstract double SidebarEdge { set; }

    public abstract double SidebarRoom { get; }

    public abstract event Action? SidebarRoomChanged;

    public abstract bool ShowsCount { get; }

    public abstract event Action? ShowsCountChanged;

    public abstract Control SearchField { get; }

    public void FocusSearch() => SearchField.Focus();

    public void FocusPanel(RightPaneTab tab) => PanelButton(tab)?.Focus(NavigationMethod.Tab);

    /// <summary>The button that opens <paramref name="tab"/>; null for one without a button here.</summary>
    protected abstract Button? PanelButton(RightPaneTab tab);

    /// <summary>The theme or the mode that shows changed, or the header just came to the screen.</summary>
    protected virtual void ShowTheme(ThemeService themes)
    {
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Classes.Set("still", !Animations());
        FollowTheme(DataContext as LibraryPageViewModel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        FollowTheme(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (VisualRoot is not null) FollowTheme(DataContext as LibraryPageViewModel);
    }

    private void FollowTheme(LibraryPageViewModel? page)
    {
        var themes = page?.Ui.Themes;
        if (!ReferenceEquals(_themes, themes))
        {
            if (_themes is not null) _themes.Changed -= Show;
            _themes = themes;
            if (_themes is not null) _themes.Changed += Show;
        }

        Show();
    }

    private void Show()
    {
        if (_themes is { } themes) ShowTheme(themes);
    }
}
