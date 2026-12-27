namespace Curio.App.ViewModels;

/// <summary>A view the library page can show, apart from a folder's. <see cref="Key"/> is stable; <see cref="Title"/> is localized.</summary>
public sealed record NavItem(string Key, string Title);
