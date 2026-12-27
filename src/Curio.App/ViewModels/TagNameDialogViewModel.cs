using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>What the dialog's text stands for, at the moment it is confirmed.</summary>
/// <param name="Request">The named tag; the existing one's name and shown form when there is one.</param>
/// <param name="Existing">The tag that has the name, or null. In a rename, another one than the renamed means a merge.</param>
public sealed record TagNameChoice(TagRequest Request, TagInfo? Existing, bool KeepSynonym);

/// <summary>What a merge would take from the tag that is renamed.</summary>
/// <param name="CanUndo">False when the merge is too large to keep an undo step for.</param>
public sealed record MergeSource(TagUse Use, bool CanUndo);

/// <summary>
/// The one dialog of Rename, Add synonym and Add parent: a tag name with suggestions, what confirming it would do, and why it
/// was refused. It only names; <see cref="Apply"/> makes the change, and the dialog closes when that succeeded. A rename to
/// another tag's name turns into a merge, which only the button labelled so confirms, never Enter in the text.
/// UI thread only; the reads run on worker threads and are posted back.
/// </summary>
public sealed partial class TagNameDialogViewModel : ObservableObject, INameDialogViewModel
{
    private const int Limit = 6;

    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(50);

    private readonly ITagSource _source;
    private readonly IUiDispatcher _ui;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private CancellationTokenSource? _loading;
    private Found? _shown;     // what the texts on screen are about; null while they are read
    private int _version;
    private bool _prefilling;

    /// <param name="tag">The tag the dialog is about.</param>
    /// <param name="merge">What a merge of it would take; used by a rename only.</param>
    public TagNameDialogViewModel(ITagSource source, UiContext ui, TagAction action, TagInfo tag, MergeSource merge)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(tag);
        ArgumentNullException.ThrowIfNull(merge);
        _source = source;
        _ui = ui.Dispatcher;
        _delay = ui.Delay;
        Action = action;
        Tag = tag;
        Source = merge;
        var name = DisplayText.SanitizeName(TagActions.NameOf(tag.Ref, tag.Display));
        (Title, var prompt) = action switch
        {
            TagAction.Rename => (Strings.TagsDialogRenameTitle, Strings.TagsDialogRenamePrompt),
            TagAction.AddSynonym => (Strings.TagsDialogSynonymTitle, Strings.TagsDialogSynonymPrompt),
            _ => (Strings.TagsDialogParentTitle, Strings.TagsDialogParentPrompt),
        };
        Prompt = string.Format(CultureInfo.CurrentCulture, prompt, name);
        ConfirmText = action == TagAction.Rename ? Strings.TagsDialogRename : Strings.TagsDialogAdd;
        if (action == TagAction.Rename)
        {
            _prefilling = true;   // nothing is suggested until the user types
            Text = TagActions.NameOf(tag.Ref, tag.Display);
            _prefilling = false;
        }
    }

    public TagAction Action { get; }

    public TagInfo Tag { get; }

    public string InputName => Strings.TagsDialogName;

    // A rename of a tag in a group usually changes its name, not the group.
    public int NameStart => Tag.Ref.Group.Length > 0 ? Text.IndexOf(':', StringComparison.Ordinal) + 1 : 0;

    /// <summary>Read again when the merge is confirmed.</summary>
    internal MergeSource Source { get; set; }

    /// <summary>Makes the change: null when it is done, else why not ("" to stay open and say nothing).</summary>
    public Func<TagNameChoice, CancellationToken, Task<string?>> Apply { get; set; } = (_, _) => Task.FromResult<string?>(null);

    public string Title { get; }

    public string Prompt { get; }

    public bool CanKeepSynonym => Action == TagAction.Rename;

    [ObservableProperty]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    public partial bool KeepSynonym { get; set; }

    /// <summary>What confirming would do: the name exists, or is new.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    public partial string? Notice { get; private set; }

    public bool HasNotice => Notice is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string? Error { get; private set; }

    public bool HasError => Error is not null;

    [ObservableProperty]
    public partial string ConfirmText { get; private set; } = "";

    [ObservableProperty]
    public partial bool IsKnown { get; private set; }

    [ObservableProperty]
    public partial bool IsMerge { get; private set; }

    /// <summary>True while the change is made: nothing can be pressed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanPress), nameof(CanCancel))]
    public partial bool IsBusy { get; private set; }

    public bool CanPress => !IsBusy;

    /// <summary>The change waits: another one holds the library's tags.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCancel))]
    public partial bool IsWaiting { get; private set; }

    /// <summary>Also while the change waits: cancelling then stops it before it is made.</summary>
    public bool CanCancel => !IsBusy || IsWaiting;

    /// <summary>Whether a change asked for now has to wait.</summary>
    internal Func<bool> MustWait { get; set; } = () => false;

    /// <summary>The change no longer waits: it is being made.</summary>
    internal void Begun() => IsWaiting = false;

    public ObservableCollection<TagSuggestionViewModel> Suggestions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Announcement))]
    public partial int SelectedIndex { get; set; } = -1;

    /// <summary>The picked row for a screen reader: the focus stays in the text, so the list itself says nothing.</summary>
    public string? Announcement => SelectedIndex >= 0 && SelectedIndex < Suggestions.Count ? Suggestions[SelectedIndex].AccessibleName : null;

    public bool IsClosed { get; private set; }

    /// <summary>The window is to close: true when the change was made.</summary>
    public event Action<bool>? Closed;

    /// <summary>The reads that are running.</summary>
    internal Task Idle => Task.WhenAll(_running.ToArray());

    /// <summary>Reads what the text stands for as it is, without suggestions.</summary>
    internal void Start() => Load(suggest: false);

    public bool Next()
    {
        if (Suggestions.Count == 0) return false;
        SelectedIndex = Math.Min(SelectedIndex + 1, Suggestions.Count - 1);
        return true;
    }

    public bool Previous()
    {
        if (SelectedIndex < 0) return false;
        SelectedIndex--;
        return true;
    }

    /// <summary>Writes the suggested tag into the text; it confirms nothing.</summary>
    public void Pick(int index)
    {
        if (IsBusy || index < 0 || index >= Suggestions.Count) return;
        var request = Suggestions[index].Request;
        Text = TagActions.NameOf(request.Tag, request.Display);
    }

    public void Cancel()
    {
        if (CanCancel) Close(false);
    }

    /// <summary>The library is closing: the window goes, whatever it is doing.</summary>
    public void Dismiss() => Close(false);

    /// <param name="byEnter">Enter in the text box, not the button: it never merges.</param>
    public async Task ConfirmAsync(bool byEnter)
    {
        if (IsBusy || IsClosed) return;
        if (byEnter && SelectedIndex >= 0)
        {
            Pick(SelectedIndex);
            return;
        }

        IsBusy = true;
        try
        {
            var before = _shown;
            var text = Text;
            var found = await Read(text);
            if (IsClosed || Text != text) return;
            _version++;
            _loading?.Cancel();
            Show(found);
            if (found.Error is not null)
            {
                Error = found.Error;
                return;
            }

            // The button's label and the texts above it are what the user agreed to: a change of what they are about stops.
            var merge = IsMergeOf(found);
            if (merge && byEnter)
            {
                Error = Strings.TagsDialogMergeByButton;
                return;
            }

            if ((merge || (before is not null && IsMergeOf(before))) && (before is null || before.Existing?.Id != found.Existing?.Id))
            {
                Error = string.Format(CultureInfo.CurrentCulture, Strings.TagsDialogChanged, ConfirmText);
                return;
            }

            IsWaiting = MustWait();
            var error = await Apply(new TagNameChoice(found.Request!, found.Existing, KeepSynonym), _closing.Token);
            if (IsClosed) return;
            if (error is null)
            {
                Close(true);
                return;
            }

            // What was refused may mean the texts are stale: read them again.
            var after = await Read(Text);
            if (IsClosed) return;
            Show(after);
            Error = error.Length == 0 ? null : error;
        }
        catch (OperationCanceledException)
        {
            // closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Changing a tag failed: {e}");
            if (!IsClosed) Error = string.Format(CultureInfo.CurrentCulture, Strings.TagsActionFailed, e.Message);
        }
        finally
        {
            IsWaiting = false;
            IsBusy = false;
        }
    }

    /// <summary>Says again what the text would do, after <see cref="Source"/> was read again.</summary>
    internal void Refresh()
    {
        if (_shown is { } shown) Show(shown);
    }

    internal Task CloseAsync()
    {
        Close(false);
        return Idle;
    }

    partial void OnTextChanged(string value)
    {
        Error = null;
        SelectedIndex = -1;
        _shown = null;
        IsKnown = false;
        if (!_prefilling) Load(suggest: true);
    }

    partial void OnKeepSynonymChanged(bool value) => Refresh();

    private void Close(bool done)
    {
        if (IsClosed) return;
        IsClosed = true;
        _closing.Cancel();
        Closed?.Invoke(done);
    }

    private void Load(bool suggest)
    {
        if (IsClosed) return;
        _version++;
        _loading?.Cancel();
        _loading = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(LoadAsync(Text, _version, suggest, _loading.Token));
    }

    private async Task LoadAsync(string text, int version, bool suggest, CancellationToken ct)
    {
        try
        {
            await _delay(Debounce, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var found = await ReadAsync(text, ct).ConfigureAwait(false);
            List<TagSuggestionViewModel> rows = [];
            if (suggest && !string.IsNullOrWhiteSpace(text))
            {
                rows = [.. (await _source.SuggestAsync(text, Limit, ct).ConfigureAwait(false))
                    .Where(s => s.Tag != Tag.Id)
                    .Select(s => TagSuggestionViewModel.Of(s.Ref, s.Display, s.FileCount, s.Target, _source.Groups))];
            }

            _ui.Post(() =>
            {
                if (version != _version || IsClosed) return;
                SelectedIndex = -1;
                Suggestions.Clear();
                foreach (var row in rows) Suggestions.Add(row);
                Show(found);
            });
        }
        catch (OperationCanceledException)
        {
            // a newer key, or closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading a tag name failed: {e}");
        }
    }

    // The read of a confirmation, which closing waits for as for the others.
    private Task<Found> Read(string text)
    {
        var read = ReadAsync(text, _closing.Token);
        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(read);
        return read;
    }

    // Safe off the UI thread. A name without a group means general in a rename, which writes the name; a synonym or parent
    // names a tag, as the tag box does: general, else the only group that has it.
    private async Task<Found> ReadAsync(string text, CancellationToken ct)
    {
        var groups = _source.Groups.Where(g => g.Name.Length > 0).Select(g => g.Name).ToHashSet();
        var (group, rest) = TagName.Split(text, groups);
        if (TagName.Canonical(rest) is not { } name)
        {
            var tooLong = TagNaming.IsTooLong(rest);
            return new Found(null, null, tooLong
                ? string.Format(CultureInfo.CurrentCulture, Strings.TagsDialogTooLong, TagName.MaxLength)
                : Strings.TagsDialogNeedsName);
        }

        var display = TagName.Display(rest);
        TagInfo? existing;
        if (group is null && Action != TagAction.Rename)
        {
            var found = await TagNaming.FindBareAsync(_source, name, groups, ct).ConfigureAwait(false);
            if (found.Count > 1)
                return new Found(null, null, string.Format(CultureInfo.CurrentCulture, Strings.TagsDialogSeveral, DisplayText.SanitizeName(display)));
            existing = found.Count == 1 ? found[0] : null;
        }
        else
        {
            existing = await _source.FindAsync(group ?? "", name, ct).ConfigureAwait(false);
        }

        // A rename writes the name as typed; a tag that exists keeps its own shown form.
        var request = existing is not null && !(Action == TagAction.Rename && existing.Id == Tag.Id)
            ? new TagRequest(existing.Ref, existing.Display)
            : new TagRequest(new TagRef(group ?? "", name), display);
        return new Found(request, existing, null);
    }

    private bool IsMergeOf(Found found) => Action == TagAction.Rename && found.Existing is { } existing && existing.Id != Tag.Id;

    private void Show(Found found)
    {
        _shown = found;
        IsKnown = true;
        IsMerge = IsMergeOf(found);
        ConfirmText = Action != TagAction.Rename ? Strings.TagsDialogAdd : IsMerge ? Strings.TagsDialogMerge : Strings.TagsDialogRename;
        Notice = NoticeOf(found);
    }

    private string? NoticeOf(Found found)
    {
        var culture = CultureInfo.CurrentCulture;
        if (found.Request is not { } request) return null;
        var name = DisplayText.SanitizeName(TagActions.NameOf(request.Tag, request.Display));
        var subject = DisplayText.SanitizeName(TagActions.NameOf(Tag.Ref, Tag.Display));
        if (IsMergeOf(found))
        {
            var target = found.Existing!;
            return string.Join('\n',
                target.FileCount == 1
                    ? string.Format(culture, Strings.TagsDialogExistsOne, name)
                    : string.Format(culture, Strings.TagsDialogExists, name, target.FileCount),
                string.Format(culture, Strings.TagsDialogSourceUse, subject, TagActions.OnFiles(Source.Use.Files), TagActions.Rules(Source.Use.Rules)),
                string.Format(culture, KeepSynonym ? Strings.TagsDialogMergeKeeps : Strings.TagsDialogMergeMoves, name, subject),
                Source.CanUndo ? Strings.TagsCanUndo : Strings.TagsCannotUndo);
        }

        if (Action == TagAction.Rename) return null;
        if (found.Existing is not { } tag) return string.Format(culture, Strings.TagsDialogNewTag, name);
        if (tag.Id == Tag.Id) return Action == TagAction.AddSynonym ? Strings.TagsDialogSelfSynonym : Strings.TagsDialogSelfParent;
        if (Action == TagAction.AddSynonym && tag.FileCount > 0)
        {
            return tag.FileCount == 1
                ? string.Format(culture, Strings.TagsDialogSynonymShowsOne, name, subject)
                : string.Format(culture, Strings.TagsDialogSynonymShows, name, subject, tag.FileCount);
        }

        var files = tag.MatchCount ?? tag.FileCount;
        return files switch
        {
            0 => string.Format(culture, Strings.TagsDialogExistingNone, name),
            1 => string.Format(culture, Strings.TagsDialogExistingOne, name),
            _ => string.Format(culture, Strings.TagsDialogExisting, name, files),
        };
    }

    private sealed record Found(TagRequest? Request, TagInfo? Existing, string? Error);
}
