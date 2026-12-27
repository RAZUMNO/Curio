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
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>One rule of the selected tag: the other tag as a chip, and the button that removes the rule.</summary>
/// <param name="Text">The rule as a sentence, for the tooltip and the name of the button.</param>
public sealed record TagRuleLineViewModel(TagRule Rule, string Name, string? ColorKey, string Text, string RemoveName, ICommand Remove);

/// <summary>The rules of one kind. It shows <see cref="First"/> of them, and up to <see cref="Step"/> more for each press.</summary>
public sealed partial class TagRuleGroupViewModel : ObservableObject
{
    internal const int First = 60;
    internal const int Step = 500;

    private readonly IReadOnlyList<TagRuleLineViewModel> _all;

    internal TagRuleGroupViewModel(TagRuleKind kind, IReadOnlyList<TagRuleLineViewModel> all, int shown)
    {
        (Kind, _all) = (kind, all);
        Title = kind switch
        {
            TagRuleKind.SynonymOf => Strings.TagsRuleGroupSynonymOf,
            TagRuleKind.Synonym => Strings.TagsRuleGroupSynonyms,
            TagRuleKind.Parent => Strings.TagsRuleGroupParents,
            _ => Strings.TagsRuleGroupChildren,
        };
        Add(Math.Max(First, shown));
    }

    public TagRuleKind Kind { get; }

    public string Title { get; }

    public ObservableCollection<TagRuleLineViewModel> Shown { get; } = [];

    public bool HasMore => Shown.Count < _all.Count;

    public string MoreText => string.Format(CultureInfo.CurrentCulture, Strings.TagsPanelShowMore, Math.Min(Step, _all.Count - Shown.Count));

    [RelayCommand]
    private void ShowMore() => Add(Step);

    private void Add(int count)
    {
        foreach (var line in _all.Skip(Shown.Count).Take(count)) Shown.Add(line);
        OnPropertyChanged(nameof(HasMore));
        OnPropertyChanged(nameof(MoreText));
    }
}

/// <summary>
/// What the Tags page says of the selection under its list: the tag's name and its stored rules, those of a loop included,
/// or how many tags are selected. UI thread only; the reads run on worker threads and are posted back.
/// </summary>
public sealed partial class TagDetailViewModel : ObservableObject
{
    private readonly LibraryHost _host;
    private readonly IUiDispatcher _ui;
    private readonly TagActions _actions;
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Task> _running = [];
    private long[] _selected = [];
    private int _version;

    public TagDetailViewModel(LibraryHost host, UiContext ui, TagActions actions)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(actions);
        (_host, _ui, _actions) = (host, ui.Dispatcher, actions);
    }

    public ObservableCollection<TagRuleLineViewModel> Rules { get; } = [];

    /// <summary><see cref="Rules"/> by their kind, as the strip shows them.</summary>
    public ObservableCollection<TagRuleGroupViewModel> Groups { get; } = [];

    /// <summary>The colour of the one tag's group.</summary>
    [ObservableProperty]
    public partial string? ColorKey { get; private set; }

    /// <summary>The tag's name, how many are selected, or what to do.</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = Strings.TagsDetailNone;

    /// <summary>One tag: it can be renamed and get rules.</summary>
    [ObservableProperty]
    public partial bool HasOne { get; private set; }

    [ObservableProperty]
    public partial bool HasSelection { get; private set; }

    /// <summary>The tag has no rule.</summary>
    [ObservableProperty]
    public partial bool HasNoRules { get; private set; }

    internal Task Idle => Task.WhenAll(_running.ToArray());

    /// <summary><see cref="Groups"/> were made anew.</summary>
    internal event Action? RulesShown;

    /// <summary>The selected tags, or a change of the tags: read again.</summary>
    internal void Show(long[] selected)
    {
        if (_closing.IsCancellationRequested) return;
        // From one tag to another the strip stays as it is until the new one is read, so that it does not jump; its ✕
        // buttons do nothing meanwhile. Coming from none or many there is nothing to keep.
        if (selected.Length != 1 || _selected.Length != 1)
        {
            Clear();
            if (selected.Length == 1) Title = "";
        }

        _selected = selected;
        var version = ++_version;
        HasSelection = selected.Length > 0;
        HasOne = selected.Length == 1;
        if (selected.Length != 1)
        {
            Title = selected.Length == 0
                ? Strings.TagsDetailNone
                : string.Format(CultureInfo.CurrentCulture, Strings.TagsDetailMany, selected.Length);
            return;
        }

        _running.RemoveAll(t => t.IsCompleted);
        _running.Add(ReadAsync(selected[0], version));
    }

    private void Clear()
    {
        Rules.Clear();
        Groups.Clear();
        HasNoRules = false;
    }

    internal Task CloseAsync()
    {
        _closing.Cancel();
        return Idle;
    }

    private async Task ReadAsync(long tag, int version)
    {
        try
        {
            var db = _host.Session.Db;
            var ct = _closing.Token;
            var tags = await TagQueries.GetAsync(db, [tag], ct).ConfigureAwait(false);
            var rules = await TagPageQueries.RulesAsync(db, tag, ct).ConfigureAwait(false);
            _ui.Post(() =>
            {
                if (version != _version || _closing.IsCancellationRequested) return;
                if (!tags.TryGetValue(tag, out var info))
                {
                    Clear();
                    Title = "";
                    return;
                }

                Title = DisplayText.SanitizeName(TagActions.NameOf(info.Ref, info.Display));
                ColorKey = ColorOf(info.Ref);
                var lines = rules.Select(r => Line(tag, r)).ToList();
                // What a chip shows: a group that was recoloured changes it too.
                if (!lines.Select(Seen).SequenceEqual(Rules.Select(Seen)))
                {
                    Rules.Clear();
                    foreach (var line in lines) Rules.Add(line);
                    Group(lines);
                    RulesShown?.Invoke();
                }

                HasNoRules = lines.Count == 0;
            });
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"Reading a tag's rules failed: {e.Message}");
            _ui.Post(() =>
            {
                if (version == _version) Clear();   // not another tag's rules under this selection
            });
        }
    }

    // A kind that was opened further stays so.
    private void Group(List<TagRuleLineViewModel> lines)
    {
        var shown = Groups.ToDictionary(g => g.Kind, g => g.Shown.Count);
        Groups.Clear();
        foreach (var kind in lines.GroupBy(l => l.Rule.Kind))
            Groups.Add(new TagRuleGroupViewModel(kind.Key, [.. kind], shown.GetValueOrDefault(kind.Key)));
    }

    private string? ColorOf(TagRef tag) => _host.Tags.Groups.FirstOrDefault(g => g.Name == tag.Group)?.Color;

    private static (TagRule, string, string?, string) Seen(TagRuleLineViewModel line) => (line.Rule, line.Name, line.ColorKey, line.Text);

    private TagRuleLineViewModel Line(long tag, TagRule rule)
    {
        var culture = CultureInfo.CurrentCulture;
        var other = DisplayText.SanitizeName(TagActions.NameOf(rule.OtherRef, rule.OtherDisplay));
        var text = string.Format(culture, rule.Kind switch
        {
            TagRuleKind.SynonymOf => Strings.TagsRuleSynonymOf,
            TagRuleKind.Synonym => Strings.TagsRuleSynonym,
            TagRuleKind.Parent => Strings.TagsRuleParent,
            _ => Strings.TagsRuleChild,
        }, other);
        return new TagRuleLineViewModel(rule, other, ColorOf(rule.OtherRef), text, string.Format(culture, Strings.TagsRuleRemoveName, text),
            new RelayCommand(() =>
            {
                if (_selected is [var selected] && selected == tag) _ = _actions.RemoveRuleAsync(rule);
            }));
    }
}
