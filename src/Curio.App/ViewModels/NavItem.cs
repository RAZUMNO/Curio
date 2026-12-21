namespace Curio.App.ViewModels;

/// <summary>One entry of the left sidebar. <see cref="Key"/> is stable; <see cref="Title"/> is localized.</summary>
/// <param name="Key">Stable name the view and the tests use ("inbox", "all", "trash", …).</param>
/// <param name="Title">The localized name.</param>
/// <param name="Enabled">False for the placeholders a later version fills (Folders, Smart folders, Downloads).</param>
/// <param name="Tooltip">Why the entry is disabled; null when it is enabled.</param>
public sealed record NavItem(string Key, string Title, bool Enabled = true, string? Tooltip = null)
{
    /// <summary>What the sidebar's item template binds to.</summary>
    public string Header => Title;
    /// <summary>An entry that works.</summary>
    public static NavItem Of(string key, string title) => new(key, title);

    /// <summary>An entry a later version fills; the tooltip says so.</summary>
    public static NavItem Later(string key, string title, string tooltip) => new(key, title, Enabled: false, tooltip);
}