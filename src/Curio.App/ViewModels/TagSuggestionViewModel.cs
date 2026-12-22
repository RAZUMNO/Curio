using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Curio.App.Resources;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>One row of a suggestion list.</summary>
/// <param name="Text">The tag's name; for a new tag the whole line, such as "new general tag sky".</param>
/// <param name="TargetText">The preferred tag when this one is a synonym; otherwise null.</param>
/// <param name="ColorKey">The group's <see cref="Curio.Core.Tags.TagPalette"/> name.</param>
/// <param name="Request">The tag that picking the row stands for.</param>
public sealed record TagSuggestionViewModel(
    string Text, string? TargetText, string GroupText, string ColorKey, string CountText, bool IsNew, TagRequest Request)
{
    /// <summary>The name with the arrow to the preferred tag.</summary>
    public string Line => TargetText is null ? Text : $"{Text} → {TargetText}";

    /// <summary>What a screen reader says: "saber, character, 1,204 files".</summary>
    public string AccessibleName => IsNew ? Text
        : TargetText is null ? string.Format(CultureInfo.CurrentCulture, Strings.TagsSuggestionName, Text, GroupText, CountText)
        : string.Format(CultureInfo.CurrentCulture, Strings.TagsSynonymName, Text, TargetText, GroupText, CountText);

    public bool IsTag => !IsNew;

    /// <summary>The row of a tag that exists.</summary>
    /// <param name="groups">The library's groups, the tag's one among them.</param>
    public static TagSuggestionViewModel Of(TagRef tag, string display, long files, TagRef? target, IReadOnlyList<TagGroup> groups)
    {
        var group = groups.First(g => g.Name == tag.Group);
        return new TagSuggestionViewModel(
            DisplayText.SanitizeName(display),
            target is not { } to ? null : DisplayText.SanitizeName(to.Group == tag.Group ? to.Name : to.ToString()),
            DisplayText.SanitizeName(group.Display), group.Color,
            string.Format(CultureInfo.CurrentCulture, files == 1 ? Strings.TagsFileCountOne : Strings.TagsFileCount, files),
            false, new TagRequest(tag, display));
    }
}

/// <summary>What the suggestion list view shows; the tag box and the search box each have one.</summary>
public interface ITagSuggestionList : INotifyPropertyChanged
{
    ObservableCollection<TagSuggestionViewModel> Suggestions { get; }

    /// <summary>The picked row; -1 means what was typed.</summary>
    int SelectedIndex { get; }

    /// <summary>A click on a row.</summary>
    void Pick(int index);
}
