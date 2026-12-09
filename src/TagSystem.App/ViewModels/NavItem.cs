namespace TagSystem.App.ViewModels;

/// <summary>One entry of the left sidebar. <see cref="Key"/> is stable; <see cref="Title"/> is localized.</summary>
public sealed record NavItem(string Key, string Title);
