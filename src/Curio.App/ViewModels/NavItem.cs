namespace Curio.App.ViewModels;

/// <summary>
/// One entry of the left sidebar. <see cref="Key"/> is stable; <see cref="Title"/> is localized.
/// <see cref="IsEnabled"/> is false for the views that arrive in a later version (<see cref="Tooltip"/> says so).
/// </summary>
public sealed record NavItem(string Key, string Title, bool IsEnabled = true, string? Tooltip = null);
