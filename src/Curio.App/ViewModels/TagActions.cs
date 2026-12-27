using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Tags;
using Curio.Core.Text;
using Curio.Core.Undo;
using Curio.Data.Library;
using Curio.Data.Tags;

namespace Curio.App.ViewModels;

/// <summary>
/// What the user does with the tags themselves (spec §6.6), from the Tags page and the tag panel's menu: rename or merge,
/// synonyms and parents, delete, clear unused. Each asks what it needs, is one step of the session's undo history and says
/// so with Undo. One at a time: an action asked while another is open does nothing. What changed meanwhile is said in words.
/// UI thread only.
/// </summary>
public sealed class TagActions
{
    private const int BytesPerTag = 200;

    private readonly LibraryHost _host;
    private readonly UiContext _ui;
    private readonly UndoHistory _undo;
    private readonly CancellationTokenSource _closing = new();
    private Task _work = Task.CompletedTask;   // the library work in hand: what closing waits for, never a question
    private TagNameDialogViewModel? _nameDialog;
    private UnusedTagsViewModel? _unusedDialog;
    private bool _busy;

    public TagActions(LibraryHost host, UiContext ui, UndoHistory undo)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(undo);
        (_host, _ui, _undo) = (host, ui, undo);
        UndoStep = step => UndoReport.RunAsync(undo, step, ui.Toasts);
        Fits = undo.Fits;
    }

    /// <summary>What a toast's Undo does with its step (the page adds the grid's part).</summary>
    internal Func<IUndoStep, Task> UndoStep { get; set; }

    /// <summary>Test seam: whether a step of that size can be undone.</summary>
    internal Func<long, bool> Fits { get; set; }

    /// <summary>True while an action runs, its questions included.</summary>
    internal bool IsBusy => _busy;

    /// <summary>An action ended.</summary>
    internal event Action? Ended;

    /// <summary>The action in hand, its questions included.</summary>
    internal Task Running { get; private set; } = Task.CompletedTask;

    public Task RenameAsync(long tag) => RunAsync(ct => NameAsync(tag, TagAction.Rename, ct));

    /// <summary>Gives the tag another name: a tag that is, from now on, a synonym of it.</summary>
    public Task AddSynonymAsync(long tag) => RunAsync(ct => NameAsync(tag, TagAction.AddSynonym, ct));

    public Task AddParentAsync(long tag) => RunAsync(ct => NameAsync(tag, TagAction.AddParent, ct));

    public Task RemoveRuleAsync(TagRule rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return RunAsync(async ct =>
        {
            var (tag, other) = rule.Kind switch
            {
                TagRuleKind.Synonym or TagRuleKind.Child => (rule.Other, rule.Tag),
                _ => (rule.Tag, rule.Other),
            };
            var synonym = rule.Kind is TagRuleKind.Synonym or TagRuleKind.SynonymOf;
            var tags = await Work(TagQueries.GetAsync(_host.Session.Db, [tag, other], ct));
            var change = await Work(synonym ? _host.Tags.RemoveSynonymAsync(tag, other, ct) : _host.Tags.RemoveParentAsync(tag, other, ct));
            if (ct.IsCancellationRequested) return;
            if (change.Undo is not { } step || !tags.TryGetValue(tag, out var from) || !tags.TryGetValue(other, out var to))
            {
                Say(Strings.TagsDoneRuleGone);
                return;
            }

            Done(step, synonym ? Strings.TagsDoneSynonymRemoved : Strings.TagsDoneParentRemoved, Shown(from), Shown(to));
        });
    }

    /// <summary>Asks, saying how many files and rules it touches, then deletes the tags in one step.</summary>
    public Task DeleteAsync(IReadOnlyList<long> tags)
    {
        ArgumentNullException.ThrowIfNull(tags);
        long[] wanted = [.. tags.Distinct()];
        if (wanted.Length == 0) return Task.CompletedTask;
        return RunAsync(async ct =>
        {
            var asked = await Work(DeletionAsync(wanted, ct));
            var again = false;
            while (true)
            {
                if (asked is null)
                {
                    Say(Strings.TagsDeleteGone);
                    return;
                }

                var question = again ? Strings.TagsChangedMeanwhile + " " + asked.Question : asked.Question;
                if (!await _ui.Dialogs.ConfirmAsync(asked.Title, question, Strings.TagsDeleteConfirm, cancelByDefault: true, danger: true))
                    return;
                if (ct.IsCancellationRequested) return;
                var now = await Work(DeletionAsync(wanted, ct));
                if (now == asked) break;
                (asked, again) = (now, true);   // what the question said is no longer so: ask again
            }

            var change = await Work(_host.Tags.DeleteAsync(wanted, ct));
            if (ct.IsCancellationRequested) return;
            if (change.Refusal is not null || change.Undo is not { } step)
            {
                Say(Strings.TagsDeleteGone);
                return;
            }

            if (wanted.Length == 1) Done(step, Strings.TagsDoneDeletedOne, asked.Name);
            else Done(step, Strings.TagsDoneDeleted, wanted.Length);
        });
    }

    /// <summary>Lists the tags that no file has and no rule names, and deletes those left ticked in one step.</summary>
    public Task ClearUnusedAsync() => RunAsync(async ct =>
    {
        var unused = await Work(TagPageQueries.UnusedAsync(_host.Session.Db, ct));
        if (ct.IsCancellationRequested) return;
        if (unused.Count == 0)
        {
            Say(Strings.TagsNoneUnused);
            return;
        }

        var vm = _unusedDialog = new UnusedTagsViewModel(unused, Fits(unused.Count * (long)BytesPerTag));
        var go = await _ui.Dialogs.ShowUnusedTagsAsync(vm);
        _unusedDialog = null;
        var ticked = vm.Ticked;
        if (!go || ct.IsCancellationRequested || ticked.Count == 0) return;
        if (!Fits(ticked.Count * (long)BytesPerTag) && !await AskTooLargeAsync()) return;
        if (ct.IsCancellationRequested) return;

        var (change, deleted) = await Work(_host.Tags.DeleteUnusedAsync(ticked, ct));
        if (ct.IsCancellationRequested) return;
        if (change.Undo is not { } step)
        {
            Say(Strings.TagsDoneNoneCleared);
            return;
        }

        var kept = ticked.Count - deleted;
        var text = deleted == 1 ? Strings.TagsDoneClearedOne : string.Format(CultureInfo.CurrentCulture, Strings.TagsDoneCleared, deleted);
        if (kept > 0)
            text += " " + (kept == 1 ? Strings.TagsDoneKeptOne : string.Format(CultureInfo.CurrentCulture, Strings.TagsDoneKept, kept));
        Offer(step, text);
    });

    /// <summary>The library is closing: closes an open dialog, cancels the change in hand and waits until it let go.</summary>
    internal async Task CloseAsync()
    {
        _closing.Cancel();
        _unusedDialog?.Cancel();
        var dialog = _nameDialog;
        dialog?.Dismiss();
        await _work.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (dialog is not null) await dialog.Idle.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <summary>A tag as a name to read and type: <c>artist:Wlop</c>, or just the shown form for a general one.</summary>
    internal static string NameOf(TagRef tag, string display) => tag.Group.Length == 0 ? display : $"{tag.Group}:{display}";

    internal static string OnFiles(long files) => files switch
    {
        0 => Strings.TagsUseNoFile,
        1 => Strings.TagsUseOneFile,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.TagsUseFiles, files),
    };

    internal static string Rules(long rules) => rules switch
    {
        0 => Strings.TagsUseNoRules,
        1 => Strings.TagsUseOneRule,
        _ => string.Format(CultureInfo.CurrentCulture, Strings.TagsUseRules, rules),
    };

    private static string Shown(TagInfo tag) => DisplayText.SanitizeName(NameOf(tag.Ref, tag.Display));

    private sealed record Deletion(string Title, string Question, string Name);

    // The question for a delete of the tags as they are now; null when one of them is gone.
    private async Task<Deletion?> DeletionAsync(long[] ids, CancellationToken ct)
    {
        var db = _host.Session.Db;
        var use = await TagPageQueries.UseAsync(db, ids, ct);
        if (use.Tags < ids.Length) return null;
        var bytes = await _host.Tags.EstimateAsync(ids, ct: ct) + ((long)ids.Length * BytesPerTag);
        var name = "";
        if (ids.Length == 1)
        {
            var tags = await TagQueries.GetAsync(db, ids, ct);
            if (!tags.TryGetValue(ids[0], out var tag)) return null;
            name = Shown(tag);
        }

        var culture = CultureInfo.CurrentCulture;
        var one = ids.Length == 1;
        var sentences = new List<string>
        {
            one ? string.Format(culture, Strings.TagsDeleteQuestionOne, name) : string.Format(culture, Strings.TagsDeleteQuestion, ids.Length),
            string.Format(culture, one ? Strings.TagsDeleteOneIs : Strings.TagsDeleteManyAre, OnFiles(use.Files)),
        };
        if (use.Trashed > 0)
        {
            sentences.Add(use.Files == 1 ? Strings.TagsDeleteThatTrashed
                : use.Trashed == 1 ? Strings.TagsDeleteTrashedOne
                : string.Format(culture, Strings.TagsDeleteTrashed, use.Trashed));
        }

        sentences.Add(use.Rules switch
        {
            0 => one ? Strings.TagsDeleteNoRules : Strings.TagsDeleteManyNoRules,
            1 => Strings.TagsDeleteOneRule,
            _ => string.Format(culture, Strings.TagsDeleteRules, use.Rules),
        });
        if (use.Files > 0) sentences.Add(Strings.TagsDeleteFilesStay);
        sentences.Add(Fits(bytes) ? Strings.TagsCanUndo : Strings.TagsCannotUndo);
        return new Deletion(one ? Strings.TagsDeleteTitleOne : Strings.TagsDeleteTitle, string.Join(' ', sentences), name);
    }

    private async Task NameAsync(long id, TagAction action, CancellationToken ct)
    {
        var db = _host.Session.Db;
        var tags = await Work(TagQueries.GetAsync(db, [id], ct));
        if (ct.IsCancellationRequested) return;
        if (!tags.TryGetValue(id, out var tag))
        {
            Say(Strings.TagsDialogGone);
            return;
        }

        var source = action == TagAction.Rename ? await Work(SourceAsync(id, ct)) : new MergeSource(new TagUse(1, 0, 0, 0), true);
        if (ct.IsCancellationRequested) return;
        var vm = new TagNameDialogViewModel(new LibraryTagSource(_host.Suggest, _host.Tags), _ui, action, tag, source);
        var applying = Task.CompletedTask;
        vm.MustWait = () => _host.Tags.IsBusy;
        vm.Apply = (choice, token) =>
        {
            var change = ApplyAsync(vm, choice, token);
            applying = change;
            return change;
        };
        _nameDialog = vm;
        vm.Start();
        try
        {
            await _ui.Dialogs.ShowTagNameAsync(vm);
        }
        finally
        {
            _nameDialog = null;
            // A change cancelled with the window still ends before the next action may start; its end was the window's.
            await applying.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
            vm.Dismiss();
        }
    }

    private async Task<MergeSource> SourceAsync(long tag, CancellationToken ct)
    {
        var use = await TagPageQueries.UseAsync(_host.Session.Db, [tag], ct);
        return new MergeSource(use, Fits(await _host.Tags.EstimateAsync([tag], merge: true, ct)));
    }

    // Null when the change was made; else what the dialog says, "" for nothing.
    private async Task<string?> ApplyAsync(TagNameDialogViewModel vm, TagNameChoice choice, CancellationToken ct)
    {
        void Begun(CancellationToken asked)
        {
            if (asked == ct) _ui.Dispatcher.Post(vm.Begun);
        }

        _host.Tags.ChangeBegun += Begun;
        try
        {
            return await ChangeAsync(vm, choice, ct);
        }
        catch (LibraryBusyException)
        {
            return Strings.ToastLibraryBusy;
        }
        finally
        {
            _host.Tags.ChangeBegun -= Begun;
        }
    }

    private async Task<string?> ChangeAsync(TagNameDialogViewModel vm, TagNameChoice choice, CancellationToken ct)
    {
        var culture = CultureInfo.CurrentCulture;
        var id = vm.Tag.Id;
        var known = await Work(TagQueries.GetAsync(_host.Session.Db, [id], ct));
        if (!known.TryGetValue(id, out var tag)) return Strings.TagsDialogGone;
        if (tag.Ref != vm.Tag.Ref) return Strings.TagsDialogRenamedMeanwhile;
        var name = Shown(tag);
        var other = DisplayText.SanitizeName(NameOf(choice.Request.Tag, choice.Request.Display));

        if (vm.Action == TagAction.Rename)
        {
            if (choice.Existing is { } into && into.Id != id)
            {
                var source = await Work(SourceAsync(id, ct));
                if (source != vm.Source)
                {
                    vm.Source = source;
                    return string.Format(culture, Strings.TagsDialogChanged, vm.ConfirmText);
                }

                if (!source.CanUndo)
                {
                    if (!await AskTooLargeAsync()) return "";
                    ct.ThrowIfCancellationRequested();
                }

                var merged = await Work(_host.Tags.MergeAsync(id, into.Id, choice.KeepSynonym, ct));
                return await OutcomeAsync(merged, TagRefusalKind.Loop, Strings.TagsDialogMergeLoop, ct)
                    ?? Finished(merged, Strings.TagsDoneMerged, name, other);
            }

            var renamed = await Work(_host.Tags.RenameAsync(id, choice.Request, choice.KeepSynonym, ct));
            if (renamed.Refusal?.Kind == TagRefusalKind.NameTaken) return string.Format(culture, Strings.TagsDialogChanged, Strings.TagsDialogMerge);
            return await OutcomeAsync(renamed, TagRefusalKind.Loop, Strings.TagsDialogLoop, ct)
                ?? Finished(renamed, Strings.TagsDoneRenamed, name, other);
        }

        var synonym = vm.Action == TagAction.AddSynonym;
        var named = choice.Existing?.Id;
        if (named == id) return synonym ? Strings.TagsDialogSelfSynonym : Strings.TagsDialogSelfParent;
        TagChange change;
        try
        {
            // A new tag is made with the rule, in one change, so that its undo takes both back.
            change = named is { } existing && (await Work(TagQueries.GetAsync(_host.Session.Db, [existing], ct))).ContainsKey(existing)
                ? await Work(synonym ? _host.Tags.AddSynonymAsync(existing, id, ct) : _host.Tags.AddParentAsync(id, existing, ct))
                : await Work(synonym ? _host.Tags.AddSynonymAsync(choice.Request, id, ct) : _host.Tags.AddParentAsync(id, choice.Request, ct));
        }
        catch (ArgumentException)
        {
            return Strings.TagsDialogBadName;   // its group went
        }

        if (change.Refusal is { Kind: TagRefusalKind.HasSynonymAlready } has)
        {
            var theirs = await Work(TagQueries.GetAsync(_host.Session.Db, has.Tags, ct));
            return string.Format(culture, Strings.TagsDialogHasSynonym, other, has.Tags.Count > 0 && theirs.TryGetValue(has.Tags[0], out var t) ? Shown(t) : "?");
        }

        if (change is { Refusal: null, Undo: null })
            return synonym
                ? string.Format(culture, Strings.TagsDialogAlreadySynonym, other, name)
                : string.Format(culture, Strings.TagsDialogAlreadyParent, name, other);

        return await OutcomeAsync(change, TagRefusalKind.Loop, Strings.TagsDialogLoop, ct)
            ?? (synonym ? Finished(change, Strings.TagsDoneSynonym, other, name) : Finished(change, Strings.TagsDoneParent, name, other));
    }

    // Why the change was refused, or null when it was not.
    private async Task<string?> OutcomeAsync(TagChange change, TagRefusalKind loop, string loopText, CancellationToken ct)
    {
        if (change.Refusal is not { } refusal) return null;
        if (refusal.Kind == TagRefusalKind.Gone) return Strings.TagsDialogGone;
        if (refusal.Kind != loop) return Strings.TagsDialogBadName;
        if (refusal.Tags.Count == 2 && refusal.Tags[0] == refusal.Tags[1]) return Strings.TagsDialogSelfSynonym;
        var tags = await Work(TagQueries.GetAsync(_host.Session.Db, refusal.Tags, ct));
        return string.Format(CultureInfo.CurrentCulture, loopText,
            string.Join(" → ", refusal.Tags.Select(t => tags.TryGetValue(t, out var tag) ? Shown(tag) : "?")));
    }

    private string? Finished(TagChange change, string text, string first, string second)
    {
        // A committed change is kept even when closing began meanwhile: it is just not said.
        if (!_closing.IsCancellationRequested && change.Undo is { } step) Done(step, text, first, second);
        return null;
    }

    private Task<bool> AskTooLargeAsync() => _ui.Dialogs.ConfirmAsync(
        Strings.TagsUndoTooLargeTitle, Strings.TagsUndoTooLargeMessage, Strings.TagsUndoTooLargeContinue, cancelByDefault: true, danger: true);

    private void Done(IUndoStep step, string format, params object[] args) => Offer(step, string.Format(CultureInfo.CurrentCulture, format, args));

    private void Offer(IUndoStep step, string text)
    {
        _undo.Push(step);
        _undo.Offer(step, text, _ui.Toasts, () => UndoStep(step));
    }

    private void Say(string text)
    {
        if (!_closing.IsCancellationRequested) _ui.Toasts.Show(new ToastMessage(text, []));
    }

    private Task<T> Work<T>(Task<T> task)
    {
        _work = task;
        return task;
    }

    private Task RunAsync(Func<CancellationToken, Task> action)
    {
        if (_busy || _closing.IsCancellationRequested) return Task.CompletedTask;
        _busy = true;
        return Running = Guarded();

        async Task Guarded()
        {
            try
            {
                await action(_closing.Token);
            }
            catch (OperationCanceledException)
            {
                // the library is closing
            }
            catch (LibraryBusyException)
            {
                Say(Strings.ToastLibraryBusy);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"Changing tags failed: {e}");
                Say(string.Format(CultureInfo.CurrentCulture, Strings.TagsActionFailed, e.Message));
            }
            finally
            {
                _busy = false;
                Ended?.Invoke();
            }
        }
    }
}
