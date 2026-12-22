using System.Globalization;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>A line of the Check tab's list: a group's header or one finding.</summary>
public interface ICheckRow
{
    string AccessibleName { get; }
}

/// <summary>One finding as shown.</summary>
/// <param name="Name">The file's (or folder's) name, sanitized.</param>
/// <param name="Path">The full path, sanitized, for reading; empty when the finding has none.</param>
/// <param name="RevealPath">What "Show in folder" shows; null when there is nothing to show.</param>
public sealed record FindingViewModel(string Name, string Explanation, string Path, string? RevealPath) : ICheckRow
{
    public bool HasPath => Path.Length > 0;

    public bool CanShow => RevealPath is not null;

    public string ShowName => string.Format(CultureInfo.CurrentCulture, Strings.CheckShowInFolderName, Name);

    public string AccessibleName => Name + ". " + Explanation;
}

/// <summary>The findings of one kind.</summary>
public sealed class FindingGroupViewModel(string kind, IReadOnlyList<FindingViewModel> items) : ICheckRow
{
    public string Kind { get; } = kind;

    public IReadOnlyList<FindingViewModel> Items { get; } = items;

    public string Header { get; } = string.Format(CultureInfo.CurrentCulture, Strings.CheckGroupHeader, FindingText.Title(kind), items.Count);

    public string AccessibleName => Header;
}
