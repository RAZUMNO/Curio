using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>One unused tag with its tick.</summary>
public sealed partial class UnusedTagViewModel : ObservableObject
{
    private readonly Action _changed;

    public UnusedTagViewModel(TagInfo tag, Action changed)
    {
        ArgumentNullException.ThrowIfNull(tag);
        Id = tag.Id;
        Name = DisplayText.SanitizeName(TagActions.NameOf(tag.Ref, tag.Display));
        _changed = changed;
    }

    public long Id { get; }

    public string Name { get; }

    /// <summary>The name with the tick's state, which the row itself does not tell a screen reader.</summary>
    public string AccessibleName =>
        string.Format(CultureInfo.CurrentCulture, IsTicked ? Strings.TagsUnusedName : Strings.TagsUnusedNameUnticked, Name);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    public partial bool IsTicked { get; set; } = true;

    partial void OnIsTickedChanged(bool value) => _changed();
}

/// <summary>"Clear unused tags": the tags with no file and no rule, ticked. Confirming only says which to delete.</summary>
public sealed class UnusedTagsViewModel : ObservableObject
{
    private int _ticked;
    private bool _closed;

    /// <param name="canUndo">False when the delete of all of them is too large to undo.</param>
    public UnusedTagsViewModel(IReadOnlyList<TagInfo> tags, bool canUndo)
    {
        ArgumentNullException.ThrowIfNull(tags);
        Items = [.. tags.Select(t => new UnusedTagViewModel(t, Count))];
        _ticked = Items.Count;
        var intro = Items.Count == 1
            ? Strings.TagsUnusedIntroOne
            : string.Format(CultureInfo.CurrentCulture, Strings.TagsUnusedIntro, Items.Count);
        Intro = intro + " " + (canUndo ? Strings.TagsCanUndo : Strings.TagsCannotUndo);
    }

    public IReadOnlyList<UnusedTagViewModel> Items { get; }

    public string Intro { get; }

    public IReadOnlyList<long> Ticked => [.. Items.Where(i => i.IsTicked).Select(i => i.Id)];

    public bool CanDelete => _ticked > 0;

    public string DeleteText => _ticked switch
    {
        0 => Strings.TagsUnusedDeleteNone,
        1 => Strings.TagsUnusedDeleteOne,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.TagsUnusedDelete, _ticked),
    };

    /// <summary>The window is to close: true to delete the ticked ones.</summary>
    public event Action<bool>? Closed;

    internal bool IsClosed => _closed;

    public void Delete()
    {
        if (CanDelete) Close(true);
    }

    public void Cancel() => Close(false);

    private void Close(bool delete)
    {
        if (_closed) return;
        _closed = true;
        Closed?.Invoke(delete);
    }

    private void Count()
    {
        _ticked = Items.Count(i => i.IsTicked);
        OnPropertyChanged(nameof(CanDelete));
        OnPropertyChanged(nameof(DeleteText));
    }
}
