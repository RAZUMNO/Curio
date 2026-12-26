using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Core.Undo;
using Curio.Data.Library;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>A group as its button on the Tags page.</summary>
public sealed partial class TagGroupViewModel : ObservableObject
{
    public TagGroupViewModel(TagGroup group, Action<TagGroupViewModel> edit)
    {
        ArgumentNullException.ThrowIfNull(group);
        Id = group.Id;
        Display = DisplayText.SanitizeName(group.Display);
        ColorKey = group.Color;
        BuiltIn = group.BuiltIn;
        AccessibleName = string.Format(CultureInfo.CurrentCulture, Strings.TagsPageEditGroup, Display, TagColorChoice.NameOf(group.Color));
        EditCommand = new RelayCommand(() => edit(this));
    }

    public long Id { get; }

    public string Display { get; }

    public string ColorKey { get; }

    public bool BuiltIn { get; }

    public string AccessibleName { get; }

    public ICommand EditCommand { get; }

    [ObservableProperty]
    public partial bool IsEdited { get; set; }
}

/// <summary>One of the palette's colours in the group editor.</summary>
public sealed record TagColorChoice(string Key, string Label)
{
    public static IReadOnlyList<TagColorChoice> All { get; } = [.. TagPalette.Names.Select(n => new TagColorChoice(n, NameOf(n)))];

    internal static string NameOf(string key) => key switch
    {
        "blue" => Strings.TagsPageColorBlue,
        "red" => Strings.TagsPageColorRed,
        "green" => Strings.TagsPageColorGreen,
        "purple" => Strings.TagsPageColorPurple,
        "amber" => Strings.TagsPageColorAmber,
        "teal" => Strings.TagsPageColorTeal,
        "pink" => Strings.TagsPageColorPink,
        _ => Strings.TagsPageColorGrey,
    };
}

/// <summary>
/// The groups on the Tags page and their editor: add, rename, colour, delete. Each change is one step of the session's undo
/// history. UI thread only.
/// </summary>
public sealed partial class TagGroupsViewModel : ObservableObject
{
    private readonly TagService _tags;
    private readonly UiContext _ui;
    private readonly UndoHistory _history;
    private readonly Func<IUndoStep, Task> _undo;
    private readonly CancellationTokenSource _closing = new();
    private Task _work = Task.CompletedTask;   // the service call in hand: what closing waits for, never a question
    private long _edited;                      // the group in the editor; 0 while one is added
    private bool _busy;

    public TagGroupsViewModel(TagService tags, UiContext ui, UndoHistory history, Func<IUndoStep, Task> undo)
    {
        ArgumentNullException.ThrowIfNull(tags);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(history);
        ArgumentNullException.ThrowIfNull(undo);
        (_tags, _ui, _history, _undo) = (tags, ui, history, undo);
        UndoFits = history.Fits;
        Refresh();
    }

    public ObservableCollection<TagGroupViewModel> Groups { get; } = [];

    public IReadOnlyList<TagColorChoice> Colors => TagColorChoice.All;

    [ObservableProperty]
    public partial bool IsEditing { get; private set; }

    [ObservableProperty]
    public partial bool IsAdding { get; private set; }

    /// <summary>False for a built-in group, which keeps its name.</summary>
    [ObservableProperty]
    public partial bool CanRename { get; private set; }

    [ObservableProperty]
    public partial bool CanDelete { get; private set; }

    [ObservableProperty]
    public partial string EditTitle { get; private set; } = "";

    [ObservableProperty]
    public partial string EditName { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EditChoice))]
    public partial string EditColor { get; set; } = TagPalette.Names[0];

    /// <summary>The colour picker's selection.</summary>
    public TagColorChoice? EditChoice
    {
        get => Colors.FirstOrDefault(c => c.Key == EditColor);
        set
        {
            if (value is not null) EditColor = value.Key;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; private set; }

    public bool HasMessage => Message is not null;

    /// <summary>Test seam: whether a step of that size can be undone.</summary>
    internal Func<long, bool> UndoFits { get; set; }

    internal Task Idle => _work;

    /// <summary>True while a change runs, its questions included.</summary>
    internal bool IsBusy => _busy;

    /// <summary>A change ended.</summary>
    internal event Action? Ended;

    [RelayCommand]
    public void BeginAdd()
    {
        Open(0, Strings.TagsPageNewGroup, "", TagPalette.Names[^1], rename: true, delete: false);
        IsAdding = true;
    }

    public void Edit(TagGroupViewModel group)
    {
        ArgumentNullException.ThrowIfNull(group);
        Open(group.Id, group.BuiltIn
            ? string.Format(CultureInfo.CurrentCulture, Strings.TagsPageBuiltInGroup, group.Display)
            : string.Format(CultureInfo.CurrentCulture, Strings.TagsPageGroupTitle, group.Display),
            group.Display, group.ColorKey, rename: !group.BuiltIn, delete: !group.BuiltIn);
    }

    [RelayCommand]
    public void Close()
    {
        IsEditing = false;
        Message = null;
        foreach (var group in Groups) group.IsEdited = false;
    }

    /// <summary>The groups changed.</summary>
    internal void Refresh()
    {
        Groups.Clear();
        foreach (var group in _tags.Groups) Groups.Add(new TagGroupViewModel(group, Edit) { IsEdited = IsEditing && !IsAdding && group.Id == _edited });
        if (IsEditing && !IsAdding && Groups.All(g => g.Id != _edited)) Close();
    }

    // Concurrent executions keep the button enabled, and focused, while a question is open: RunAsync does one at a time.
    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task SaveAsync() => RunAsync(async ct =>
    {
        var typed = EditName;
        var color = EditColor;
        var shown = TagName.Display(typed);
        if (IsAdding)
        {
            var change = await Work(_tags.AddGroupAsync(typed, color, false, ct));
            // Asked again for as long as more tags would move than the question said.
            for (var again = false; change.Refusal is { Kind: TagRefusalKind.GroupHasLookalikes } alike; again = true)
            {
                var prefix = TagName.Canonical(typed) ?? shown;
                var question = alike.Tags.Count == 1
                    ? string.Format(CultureInfo.CurrentCulture, Strings.TagsPageMoveTagsOne, prefix)
                    : string.Format(CultureInfo.CurrentCulture, Strings.TagsPageMoveTagsMany, alike.Tags.Count, prefix);
                if (again) question = Strings.TagsChangedMeanwhile + " " + question;
                if (!await _ui.Dialogs.ConfirmAsync(Strings.TagsPageMoveTagsTitle, question, Strings.TagsPageMoveTagsConfirm, cancelByDefault: true))
                    return;
                if (ct.IsCancellationRequested) return;
                change = await Work(_tags.AddGroupAsync(typed, color, alike.Tags, ct));
            }

            Done(change, Strings.TagsPageGroupAdded, shown, deleting: false);
            return;
        }

        if (Groups.FirstOrDefault(g => g.Id == _edited) is not { } group) return;
        var name = CanRename ? typed : _tags.Groups.First(g => g.Id == group.Id).Display;
        Done(await Work(_tags.ChangeGroupAsync(group.Id, name, color, ct)), Strings.TagsPageGroupChanged,
            CanRename ? shown : group.Display, deleting: false);
    });

    [RelayCommand(AllowConcurrentExecutions = true)]
    public Task DeleteAsync() => RunAsync(async ct =>
    {
        if (!CanDelete || Groups.FirstOrDefault(g => g.Id == _edited) is not { } group) return;
        var change = await Work(_tags.DeleteGroupAsync(group.Id, false, ct));
        // Asked again for as long as other tags would merge than the question was about, or it grew too large to undo.
        for (var again = false; change.Refusal is { Kind: TagRefusalKind.NameTaken } taken; again = true)
        {
            var tooLarge = !UndoFits(await Work(_tags.EstimateAsync(taken.Tags, merge: true, ct)));
            var question = taken.Tags.Count == 1
                ? string.Format(CultureInfo.CurrentCulture, Strings.TagsPageMergeOne, group.Display)
                : string.Format(CultureInfo.CurrentCulture, Strings.TagsPageMergeMany, group.Display, taken.Tags.Count);
            if (again) question = Strings.TagsChangedMeanwhile + " " + question;
            if (tooLarge) question += " " + Strings.TagsPageTooLargeToUndo;
            if (!await _ui.Dialogs.ConfirmAsync(Strings.TagsPageMergeTitle, question, Strings.TagsPageMergeConfirm, cancelByDefault: true,
                        danger: true))
                    return;
            if (ct.IsCancellationRequested) return;
            if (!tooLarge && !UndoFits(await Work(_tags.EstimateAsync(taken.Tags, merge: true, ct)))) continue;
            change = await Work(_tags.DeleteGroupAsync(group.Id, taken.Tags, ct));
        }

        Done(change, Strings.TagsPageGroupDeleted, group.Display, deleting: true);
    });

    /// <summary>The library is closing: cancels the change in hand and waits until it let go.</summary>
    internal async Task CloseAsync()
    {
        _closing.Cancel();
        await _work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    private void Open(long id, string title, string name, string color, bool rename, bool delete)
    {
        _edited = id;
        IsAdding = false;
        EditTitle = title;
        EditName = name;
        EditColor = color;
        CanRename = rename;
        CanDelete = delete;
        Message = null;
        IsEditing = true;
        foreach (var group in Groups) group.IsEdited = group.Id == id;
    }

    // One change at a time: a second press while the first runs, or while it asks, does nothing.
    private async Task RunAsync(Func<CancellationToken, Task> change)
    {
        if (_busy || !IsEditing || _closing.IsCancellationRequested) return;
        _busy = true;
        Message = null;
        try
        {
            await change(_closing.Token);
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        catch (LibraryBusyException)
        {
            Message = Strings.ToastLibraryBusy;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Changing a tag group failed: {e.Message}");
            Message = string.Format(CultureInfo.CurrentCulture, Strings.TagsPageGroupFailed, e.Message);
        }
        finally
        {
            _busy = false;
            Ended?.Invoke();
        }
    }

    private Task<T> Work<T>(Task<T> task)
    {
        _work = task;
        return task;
    }

    private void Done(TagChange change, string text, string name, bool deleting)
    {
        if (_closing.IsCancellationRequested) return;
        if (change.Refusal is { } refusal)
        {
            Message = string.Format(CultureInfo.CurrentCulture, Why(refusal, deleting), name, refusal.Tags.Count);
            return;
        }

        Close();
        Refresh();
        if (change.Undo is not { } step) return;
        _history.Push(step);
        _history.Offer(step, string.Format(CultureInfo.CurrentCulture, text, name), _ui.Toasts, () => _undo(step));
    }

    // {0} is the group, {1} how many tags stand in the way.
    private static string Why(TagRefusal refusal, bool deleting) => refusal.Kind switch
    {
        TagRefusalKind.NameInvalid when deleting => refusal.Tags.Count == 1 ? Strings.TagsPageGroupUntypableOne : Strings.TagsPageGroupUntypableMany,
        TagRefusalKind.NameInvalid => refusal.Tags.Count > 0 ? Strings.TagsPageGroupNothingLeft : Strings.TagsPageGroupNeedsName,
        TagRefusalKind.NameTaken => Strings.TagsPageGroupNamesCollide,
        TagRefusalKind.GroupReserved => Strings.TagsPageGroupReserved,
        TagRefusalKind.GroupTaken => Strings.TagsPageGroupTaken,
        TagRefusalKind.GroupBuiltIn => Strings.TagsPageGroupIsBuiltIn,
        TagRefusalKind.Loop => Strings.TagsPageGroupLoop,
        _ => Strings.TagsPageGroupGone,
    };
}
