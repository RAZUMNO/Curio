using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Undo;

namespace Curio.App.ViewModels;

/// <summary>
/// The library page: the header (the library menu, the places, the search box, Add files and the right side's buttons), the
/// sidebar with the folders, the banner area, the grid slot, the title row and the right side. Later tasks fill the empty
/// slots (<see cref="Search"/>, <see cref="Grid"/>, <see cref="Inspector"/>, <see cref="Jobs"/>,
/// <see cref="Review"/>, <see cref="CheckPanel"/>); a null slot renders nothing. With a null host and
/// <c>demoItemCount</c> &gt; 0 the page is the demo library: placeholder tiles and no library behind them.
/// </summary>
public sealed partial class LibraryPageViewModel : ObservableObject
{
    private static readonly TimeSpan ReadEvery = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource _closing = new();
    private NavItem _lastFiles;
    private string? _textOnTags;   // the search box as the Tags page found it
    private bool _waiting;       // a reading during an import was asked for less than ReadEvery ago
    private bool _moreArrived;   // and more jobs ended since

    public LibraryPageViewModel(LibraryHost? host, UiContext ui, int demoItemCount = 0)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentOutOfRangeException.ThrowIfNegative(demoItemCount);
        Host = host;
        Ui = ui;
        NavItems =
        [
            new NavItem("inbox", Strings.NavInbox),
            new NavItem("all", Strings.NavAllFiles),
            new NavItem("trash", Strings.NavTrash),
            new NavItem("tags", Strings.NavTags),
        ];
        _lastFiles = NavItems[0];
        SelectedView = _lastFiles;
        StartPlaces();
        RightPane = new RightPaneViewModel();
        Jobs = host is null ? null : new JobsViewModel(host, ui, RightPane);
        Import = host is null ? null : new ImportCommandsViewModel(host, ui, RightPane, Jobs);
        Items = demoItemCount > 0 ? Enumerable.Range(0, demoItemCount).ToArray() : [];
        StatusText = GridViewModel.Count(Items.Count);
        ActivityText = "";
        if (Jobs is not null) Jobs.PropertyChanged += OnJobsChanged;
        if (host is not null) (Search, Grid) = StartSearch(host, ui);
        if (host is not null) Inspector = new InspectorViewModel(host, ui);
        if (host is not null)
        {
            Preview = new PreviewViewModel(host, ui);
            // The preview reads pictures only while the file's information is on screen.
            RightPane.PropertyChanged += (_, _) => Preview.IsOnScreen = RightPane.IsInfo && RightPane.IsShown;
        }
        if (Grid is not null) StartTags(host!, ui, Grid);
        if (Grid is not null) StartFolders(host!, ui, Grid, Search!);
        if (Folders is not null) Counts = StartCounts(host!, ui, Folders);
        if (Counts is not null) StartCovers(host!, ui, Counts);
        FollowCounts();
        if (Grid is not null) StartExport(Grid, Folders!);
        if (Grid is not null) FollowSelection(Grid, Inspector!);
        if (host is not null) TagsPage = StartTags(host, ui);
        StartTagActions();
        if (host is not null) Review = StartReview(host, ui);
        if (host is not null) CheckPanel = StartCheck(host, ui);
        if (Jobs is not null)
        {
            Jobs.BatchFinished += OnBatchFinished;
            Jobs.Progressed += OnImportProgressed;
        }

        Title = new TitleViewModel(this);
    }

    /// <summary>What the title row says about the page.</summary>
    public TitleViewModel Title { get; }

    // The place that is shown, or behind a smart folder that is gone, the last one of files.
    internal NavItem ShownPlace => SelectedView ?? _lastFiles;

    /// <summary>The open library, or null in demo mode.</summary>
    public LibraryHost? Host { get; }

    /// <summary>The edits of this session that Ctrl+Z can undo; it ends with the library.</summary>
    public UndoHistory Undo { get; } = new();

    /// <summary>Ctrl+Z; null in demo mode.</summary>
    public ICommand? UndoCommand { get; private set; }

    /// <summary>The tag box, the tags and the rating of the selected files; null in demo mode.</summary>
    public TagPanelViewModel? Tags { get; private set; }

    /// <summary>The library's edits of tags, rating and archive; null in demo mode.</summary>
    public TagEdits? Edits { get; private set; }

    /// <summary>"Cancel" next to the progress of a large edit.</summary>
    public ICommand? CancelEditCommand { get; private set; }

    /// <summary>A large edit's progress shows, so it can be cancelled.</summary>
    public bool CanCancelEdit => Edits is { CanCancel: true } edits && ActivityText == edits.ActivityText;

    public ICommand? ArchiveCommand { get; private set; }

    public ICommand? UnarchiveCommand { get; private set; }

    public ICommand? CopyTagsCommand { get; private set; }

    public ICommand? PasteTagsCommand { get; private set; }

    /// <summary>"12 more in All files" after a search from a tag, else null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMore))]
    public partial string? MoreText { get; private set; }

    public bool HasMore => MoreText is not null;

    /// <summary>The link of <see cref="MoreText"/>: shows All files with the same search.</summary>
    [RelayCommand]
    private void ShowMore() => SelectedView = NavItems.First(n => n.Key == "all");

    /// <summary>The services the page and its children share.</summary>
    public UiContext Ui { get; }

    public IReadOnlyList<NavItem> NavItems { get; }

    [ObservableProperty]
    public partial NavItem? SelectedView { get; set; }

    public RightPaneViewModel RightPane { get; }

    /// <summary>The shell's banners (bound by the view); null while no shell set them.</summary>
    [ObservableProperty]
    public partial ObservableCollection<BannerViewModel>? Banners { get; set; }

    /// <summary>The shell's message, shown beside the title; null while no shell set it.</summary>
    [ObservableProperty]
    public partial ToastHostViewModel? Messages { get; set; }

    /// <summary>The ways to import; null in demo mode, where there is no library to import into.</summary>
    public ImportCommandsViewModel? Import { get; }

    /// <summary>The search box in the header and the row under it; null in demo mode.</summary>
    public SearchBarViewModel? Search { get; }

    /// <summary>The grid of the search result; null in demo mode (the placeholder tiles show instead).</summary>
    public GridViewModel? Grid { get; }

    /// <summary>The Info tab: the selected file's details; null in demo mode.</summary>
    public InspectorViewModel? Inspector { get; }

    /// <summary>The selected file's picture and name; null in demo mode.</summary>
    public PreviewViewModel? Preview { get; }

    /// <summary>The Tags page, which takes the grid's place while <see cref="IsTagsView"/>; null in demo mode.</summary>
    public TagsPageViewModel? TagsPage { get; }

    [ObservableProperty]
    public partial bool IsTagsView { get; private set; }

    /// <summary>The Jobs tab: batches, their progress and reports; null in demo mode.</summary>
    public JobsViewModel? Jobs { get; }

    /// <summary>The Review tab: the newcomers waiting for a decision; null in demo mode.</summary>
    public ImportReviewViewModel? Review { get; }

    /// <summary>The Review tab's header, with how many items wait.</summary>
    public string ReviewHeader => Review is { Count: > 0 } review
        ? string.Format(CultureInfo.CurrentCulture, Strings.RightPaneReviewCount, review.Count)
        : Strings.RightPaneReview;

    /// <summary>The Check tab: the library check's findings; null in demo mode.</summary>
    public LibraryCheckViewModel? CheckPanel { get; }

    /// <summary>The Check tab's header, with how many findings there are.</summary>
    public string CheckHeader => CheckPanel is { Count: > 0 } check
        ? string.Format(CultureInfo.CurrentCulture, Strings.RightPaneCheckCount, check.Count)
        : Strings.RightPaneCheck;

    /// <summary>The demo placeholder tiles (indices): empty while a real library is open.</summary>
    public IReadOnlyList<int> Items { get; }

    public bool IsPlaceholderGrid => Host is null && Items.Count > 0;

    /// <summary>Nothing to show: an empty demo library, or a search that found nothing.</summary>
    public bool IsEmpty => Grid?.FoundNothing ?? Items.Count == 0;

    /// <summary>Why there is nothing, about the search that ran; only meant while <see cref="IsEmpty"/>.</summary>
    public string EmptyText => Grid?.EmptyReason switch
    {
        null => Strings.EmptyLibrary,
        EmptyReason.NoMatch => Strings.EmptyNoMatch,
        EmptyReason.TrashEmpty => Strings.EmptyTrash,
        _ when Jobs?.ActivityText is not null => Strings.EmptyImporting,
        EmptyReason.InboxEmpty => Strings.EmptyInbox,
        EmptyReason.NoFilesHere => Strings.EmptyNoFilesHere,
        EmptyReason.EmptyFolder => Strings.EmptyFolder,
        _ => Strings.EmptyLibrary,
    };

    /// <summary>False in the demo library (the view shows a hint instead).</summary>
    public bool HasInspector => Inspector is not null;

    /// <summary>The number of files the grid has, as words.</summary>
    [ObservableProperty]
    public partial string StatusText { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity), nameof(CanCancelEdit))]
    public partial string ActivityText { get; set; }

    public bool HasActivity => !string.IsNullOrEmpty(ActivityText);

    /// <summary>The shell's "Close library" (null in demo mode).</summary>
    public Func<Task>? CloseLibraryRequested { get; set; }

    /// <summary>The shell's "Open another library…" (null in demo mode).</summary>
    public Func<Task>? OpenAnotherRequested { get; set; }

    /// <summary>The shell's "Restore a backup…" (null in demo mode).</summary>
    public Func<Task>? RestoreRequested { get; set; }

    /// <summary>How a move from the settings runs; the shell tracks it (null: the settings window's own).</summary>
    public MoveStarter? StartMove { get; set; }

    /// <summary>The open "Make a thumbnail" window, or null.</summary>
    public MakeThumbnailViewModel? MakeThumbnail { get; private set; }

    /// <summary>The open settings window, or null.</summary>
    public SettingsViewModel? Settings { get; private set; }

    [RelayCommand]
    private async Task OpenSettings()
    {
        if (Host is null || Settings is not null || _closing.IsCancellationRequested) return;
        var settings = StartMove is { } start ? new SettingsViewModel(Host, Ui) { StartMove = start } : new SettingsViewModel(Host, Ui);
        Settings = settings;
        try
        {
            await Ui.Dialogs.ShowSettingsAsync(settings);
        }
        finally
        {
            await settings.CloseAsync();
            if (ReferenceEquals(Settings, settings)) Settings = null;
            if (!_closing.IsCancellationRequested) _ = CheckPanel?.RefreshAsync();   // "Forget the old files folder" may have been used
        }
    }

    [RelayCommand]
    private Task CloseLibrary() => CloseLibraryRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task OpenAnother() => OpenAnotherRequested?.Invoke() ?? Task.CompletedTask;

    [RelayCommand]
    private Task RestoreBackup() => RestoreRequested?.Invoke() ?? Task.CompletedTask;

    /// <summary>The library is closing: closes the "Make a thumbnail" window and waits for what it does.</summary>
    internal Task CloseThumbnailAsync() => MakeThumbnail?.CloseAsync() ?? Task.CompletedTask;

    private async Task ShowMakeThumbnailAsync(long fileId)
    {
        if (Host is null || MakeThumbnail is not null || _closing.IsCancellationRequested) return;
        var thumbnail = new MakeThumbnailViewModel(Host, Ui, fileId);
        MakeThumbnail = thumbnail;
        thumbnail.Applied += OnThumbnailChanged;
        try
        {
            await Ui.Dialogs.ShowMakeThumbnailAsync(thumbnail);
        }
        finally
        {
            await thumbnail.FinishAsync();
            if (ReferenceEquals(MakeThumbnail, thumbnail)) MakeThumbnail = null;
        }
    }

    // The tile and the inspector's "modified" show the change at once, without a new search.
    private void OnThumbnailChanged(long fileId)
    {
        if (_closing.IsCancellationRequested || Grid is null) return;
        Grid.Tiles.Refresh(fileId);
        Covers?.Refresh(fileId);
        Inspector?.Show(Grid.SelectedIds(), null);
        Preview?.Refresh(fileId);
    }

    /// <summary>The library is closing: stops the search bar and waits for the running search to let go of the library.</summary>
    internal Task CloseSearchAsync()
    {
        _closing.Cancel();
        DropMore();
        return Task.WhenAll(Search?.CloseAsync() ?? Task.CompletedTask, Grid?.CloseAsync() ?? Task.CompletedTask, _counting, _copying);
    }

    // Wires the bar, the grid and the sidebar together and shows the first view.
    private (SearchBarViewModel, GridViewModel) StartSearch(LibraryHost host, UiContext ui)
    {
        var search = new SearchBarViewModel(ui.Dispatcher, new LibraryTagSource(host.Suggest, host.Tags));
        var grid = new GridViewModel(host, ui, Undo);
        // The delayed maintenance (backup, check, trash purge) starts after the first grid paint, never before it.
        grid.FirstPaint += host.Maintenance.Start;
        grid.Failed += search.ShowFailure;
        grid.DeletedFound += search.ShowDeleted;
        grid.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GridViewModel.CountText)) StatusText = grid.CountText;
            if (e.PropertyName is nameof(GridViewModel.FoundNothing) or nameof(GridViewModel.EmptyReason))
            {
                OnPropertyChanged(nameof(EmptyText));
                OnPropertyChanged(nameof(IsEmpty));
            }
        };
        grid.Commands.ActivityChanged += UpdateActivity;
        grid.MakeThumbnailRequested += id => _ = ShowMakeThumbnailAsync(id);
        search.PropertyChanged += (_, e) =>
        {
            // Text changed on the Tags page: what is searched next is asked for there, even when it reads as before.
            if (e.PropertyName == nameof(SearchBarViewModel.Text) && IsTagsView) _textOnTags = _rewriting ? search.Text : null;
        };
        // Enter or a picked suggestion on the Tags page: its files, also when the text is the one it had.
        search.Asked += () =>
        {
            if (IsTagsView && !search.HasError) SearchAllFiles(search);
        };
        search.SearchRequested += request =>
        {
            // The first search typed on the Tags page shows its files. Only what nobody asked for leaves the page alone.
            if (IsTagsView && !_rewriting && !string.IsNullOrWhiteSpace(search.Text) && search.Text != _textOnTags)
            {
                var searchesAgain = search.View != LibraryView.All;
                SelectedView = NavItems.First(n => n.Key == "all");
                if (searchesAgain) return;   // the view's change asked for its own
            }

            DropMore();
            _ = _rewriting ? grid.ReplaceAsync(request) : grid.RunAsync(request);
            if (_fromTag && request.View != LibraryView.All) _counting = Task.WhenAll(_counting, CountMoreAsync(host, ui, request));
        };
        // Raised on a worker thread; a closed bar ignores it.
        host.Tags.Changed += _ => ui.Dispatcher.Post(() =>
        {
            DropMore();
            search.TagsChanged();
        });
        search.SubmitNow();
        StatusText = grid.CountText;
        return (search, grid);
    }

    private bool _fromTag;          // the search being asked for comes from a click on a tag
    private int _moreVersion;
    private CancellationTokenSource? _moreCancel;
    private Task _counting = Task.CompletedTask;

    private void StartTags(LibraryHost host, UiContext ui, GridViewModel grid)
    {
        var edits = Edits = new TagEdits(host, ui, Undo);
        var tags = Tags = new TagPanelViewModel(host, ui, edits);
        edits.UndoStep = step => grid.Commands.UndoAsync(step);
        edits.ActivityChanged += () =>
        {
            OnPropertyChanged(nameof(CanCancelEdit));
            UpdateActivity();
        };
        tags.TagClicked += OnTagClicked;
        // An edit or an undo changes what either count would be: the link goes rather than say what is no longer true.
        edits.Done += _ => DropMore();
        Undo.Changed += DropMore;
        StartArchiveAndClipboard(host, ui, grid, edits);
        CancelEditCommand = new RelayCommand(edits.Cancel);
        // Ctrl+Z means the newest: an edit that still runs is undone when it ends (a Del that runs comes first).
        Undo.ActivityChanged += UpdateActivity;
        UndoCommand = new RelayCommand(
            () =>
            {
                if (!grid.Commands.IsDeleting)
                {
                    // A rename, merge, delete or group change has no step yet: the one before it is not what is meant.
                    if (IsChanging)
                    {
                        _undoRefused = true;
                        UpdateActivity();
                        return;
                    }

                    // Nor, while a long undo runs, is the step before that one.
                    if (edits.UndoRunning() || Undo.IsUndoingLarge) return;
                }

                grid.Commands.UndoCommand.Execute(null);
            },
            () => edits.IsWorking || grid.Commands.UndoCommand.CanExecute(null));
    }

    private Task _copying = Task.CompletedTask;   // the library reads of Ctrl+Shift+C
    private int _copyVersion;

    // A, Shift+A, Ctrl+Shift+C and Ctrl+Shift+V (spec §6.1, §6.4).
    private void StartArchiveAndClipboard(LibraryHost host, UiContext ui, GridViewModel grid, TagEdits edits)
    {
        bool CanEditSelection() => !_closing.IsCancellationRequested && !grid.IsTrashView && grid.Selection.Count > 0;
        var archive = new RelayCommand(() => _ = edits.ArchiveAsync(grid.SelectedIds(), true), CanEditSelection);
        var unarchive = new RelayCommand(() => _ = edits.ArchiveAsync(grid.SelectedIds(), false), CanEditSelection);
        ArchiveCommand = grid.ArchiveCommand = archive;
        UnarchiveCommand = grid.UnarchiveCommand = unarchive;
        PasteTagsCommand = new RelayCommand(() => _ = PasteTagsAsync(host, ui, grid.SelectedIds(), edits), CanEditSelection);
        // The parameter is the focused file; without one, the only selected file.
        CopyTagsCommand = new RelayCommand<long?>(focused =>
        {
            if (focused is null && grid.Selection.Count == 1) focused = grid.SelectedIds()[0];
            if (focused is { } file && !_closing.IsCancellationRequested) _ = CopyTagsAsync(host, ui, file);
        });
        // The Trash command's state changes exactly when these do: with the selection, the view and the list.
        grid.Commands.TrashCommand.CanExecuteChanged += (_, _) =>
        {
            archive.NotifyCanExecuteChanged();
            unarchive.NotifyCanExecuteChanged();
        };
        edits.Done += done => FollowArchive(grid, done);
    }

    private static void FollowArchive(GridViewModel grid, EditDone done)
    {
        if (done.Result.Changed == 0) return;
        if (done.Kind == UndoKinds.Archived)
        {
            // Stopped or failed half way: only the database knows which left the Inbox.
            if (!done.Result.Cancelled && done.Result.Error is null) grid.RemoveArchived(done.Files);
            else if (grid.IsInboxView) _ = grid.RefreshAsync();
        }
        else if (done.Kind == UndoKinds.Unarchived && grid.IsInboxView) _ = grid.RefreshAsync();
    }

    // Never throws.
    private async Task CopyTagsAsync(LibraryHost host, UiContext ui, long file)
    {
        var version = ++_copyVersion;
        var ct = _closing.Token;
        try
        {
            var reading = Task.Run(() => TagList.ReadAsync(host, file, ct), ct);
            _copying = Task.WhenAll(_copying, reading.ContinueWith(_ => { }, TaskScheduler.Default));
            var lines = await reading;
            // A later copy wins; a closed library says nothing.
            if (version != _copyVersion || ct.IsCancellationRequested) return;
            if (lines.Count == 0)
            {
                Say(ui, Strings.TagsCopyNone);
                return;
            }

            try
            {
                await ui.ClipboardText.SetTextAsync(string.Join(Environment.NewLine, lines));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceWarning($"The tags could not be copied: {e.Message}");
                if (!ct.IsCancellationRequested) Say(ui, Strings.TagsClipboardFailed);
                return;
            }

            if (ct.IsCancellationRequested) return;
            Say(ui, lines.Count == 1 ? Strings.TagsCopiedOne : string.Format(CultureInfo.CurrentCulture, Strings.TagsCopiedMany, lines.Count));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The tags of file {file} could not be read: {e}");
            if (!ct.IsCancellationRequested) Say(ui, Strings.TagsPanelFailed);
        }
    }

    // Never throws. The files are those selected at the key press. The clipboard is no work on the library: closing does not
    // wait for it, and what it brings afterwards is dropped.
    private async Task PasteTagsAsync(LibraryHost host, UiContext ui, IReadOnlyList<long> files, TagEdits edits)
    {
        string? text;
        try
        {
            text = await ui.ClipboardText.GetTextAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The clipboard could not be read: {e.Message}");
            if (!_closing.IsCancellationRequested) Say(ui, Strings.TagsClipboardFailed);
            return;
        }

        if (_closing.IsCancellationRequested) return;
        var tags = TagList.Parse(text, host.Tags.Groups);
        if (tags is null) Say(ui, Strings.TagsPasteNotAList);
        else if (tags.Count == 0) Say(ui, Strings.TagsPasteNothing);
        else await edits.AddAsync(files, tags);
    }

    private static void Say(UiContext ui, string text) => ui.Toasts.Show(new ToastMessage(text, []));

    private void OnTagClicked(TagRef tag, TagClick click)
    {
        if (Search is not { } search || _closing.IsCancellationRequested) return;
        var term = SearchText.QuoteTag(tag);
        var before = (search.Text ?? "").TrimEnd();
        var space = before.Length == 0 ? "" : " ";
        var text = click switch
        {
            TagClick.AddToSearch => before + space + term,
            TagClick.Exclude => before + space + "-" + term,
            _ => term,
        };
        // On the Tags page the grid is hidden: the search shows in the file view the user came from.
        _fromTag = true;
        try
        {
            search.Text = text;
            if (IsTagsView) SelectedView = _lastFiles;   // the view it had: nothing is searched by this alone
            search.SubmitNow();
        }
        finally
        {
            _fromTag = false;
        }
    }

    private void DropMore()
    {
        _moreVersion++;
        _moreCancel?.Cancel();
        _moreCancel = null;
        MoreText = null;
    }

    // The same search in this view and in All files, both counted off the UI thread. Never throws.
    private async Task CountMoreAsync(LibraryHost host, UiContext ui, SearchRequest request)
    {
        var version = _moreVersion;
        var cancel = _moreCancel = CancellationTokenSource.CreateLinkedTokenSource(_closing.Token);
        var ct = cancel.Token;
        try
        {
            var more = await Task.Run(async () =>
            {
                var all = await CountAsync(host, request with { View = LibraryView.All }, ct).ConfigureAwait(false);
                // The Trash's files are none of All files': there, all of them are more.
                var here = request.View == LibraryView.Trash ? 0 : await CountAsync(host, request, ct).ConfigureAwait(false);
                return all - here;
            }, ct).ConfigureAwait(false);
            ui.Dispatcher.Post(() =>
            {
                if (version == _moreVersion && !_closing.IsCancellationRequested && more > 0)
                    MoreText = string.Format(CultureInfo.CurrentCulture, Strings.TagsMoreInAll, more);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"The matches in All files could not be counted: {e.Message}");
        }
    }

    private static async Task<int> CountAsync(LibraryHost host, SearchRequest request, CancellationToken ct)
    {
        var count = 0;
        await foreach (var chunk in host.Search.StreamIdsAsync(request, ct).ConfigureAwait(false)) count += chunk.Length;
        return count;
    }

    // The inspector and the tags read the selection again after anything that can change it or the file shown: a selection, a file
    // leaving the grid, a reading of the search, an import (which can add a name to a file). Posted and coalesced, so a
    // step that clears and reselects is seen only as its result.
    private void FollowSelection(GridViewModel grid, InspectorViewModel inspector)
    {
        var queued = false;
        void Follow()
        {
            if (queued) return;
            queued = true;
            Ui.Dispatcher.Post(() =>
            {
                queued = false;
                ShowSelection();
            });
        }

        grid.Selection.SelectionChanged += (_, _) => Follow();
        grid.Selection.LostSelection += (_, _) => Follow();
        grid.Selection.SourceReset += (_, _) => Follow();
        grid.Items.CollectionChanged += (_, _) => Follow();
        // Ratings and archiving change what the inspector says of the same file.
        if (Edits is { } edits) edits.Done += _ => Follow();
        if (Jobs is not null) Jobs.BatchFinished += _ => Follow();
    }

    /// <summary>Reads the selection into the inspector and the tag panel now, not only once the posted follow runs.</summary>
    internal void ShowSelection()
    {
        if (Grid is not { } grid || _closing.IsCancellationRequested) return;
        var selected = grid.SelectedIds();
        Inspector?.Show(selected, null);
        Preview?.Show(selected, null);
        Tags?.Show(selected, grid.IsTrashView);
    }

    private ImportReviewViewModel StartReview(LibraryHost host, UiContext ui)
    {
        var review = new ImportReviewViewModel(host, ui);
        review.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ImportReviewViewModel.Count)) return;
            OnPropertyChanged(nameof(ReviewHeader));
            OnPropertyChanged(nameof(ReviewCountText));
            OnPropertyChanged(nameof(ReviewWaits));
        };
        review.OpenRequested += () => RightPane.Open(RightPaneTab.Review);
        review.LibraryChanged += () => Grid?.RefreshIfUndisturbed();
        // Items a running batch held show when the tab is looked at, not only when the batch ends.
        RightPane.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RightPaneViewModel.SelectedTab) && RightPane.SelectedTab == RightPaneTab.Review) _ = review.RefreshAsync();
        };
        return review;
    }

    // Rename, synonym and parent from a tag's menu in the panel are the Tags page's own dialogs.
    private void StartTagActions()
    {
        if (Tags is not { } panel || TagsPage is not { Actions: var actions }) return;
        panel.TagActionAsked += (tag, action) => _ = action switch
        {
            TagAction.Rename => actions.RenameAsync(tag),
            TagAction.AddSynonym => actions.AddSynonymAsync(tag),
            _ => actions.AddParentAsync(tag),
        };
    }

    private void SearchAllFiles(SearchBarViewModel search)
    {
        var changesView = search.View != LibraryView.All;
        SelectedView = NavItems.First(n => n.Key == "all");
        if (!changesView) search.SubmitNow();   // the view's change searches by itself
    }

    // A tag opened on the Tags page is searched in All files.
    private TagsPageViewModel StartTags(LibraryHost host, UiContext ui)
    {
        var actions = new TagActions(host, ui, Undo) { UndoStep = step => Grid!.Commands.UndoAsync(step) };
        var tags = new TagsPageViewModel(host, ui, Undo, step => Grid!.Commands.UndoAsync(step), actions);
        actions.Ended += OnTagChangeEnded;
        tags.GroupList.Ended += OnTagChangeEnded;
        tags.SearchRequested += tag =>
        {
            if (Search is null) return;
            Search.Text = SearchText.QuoteTag(tag);
            SearchAllFiles(Search);
        };
        return tags;
    }

    private LibraryCheckViewModel StartCheck(LibraryHost host, UiContext ui)
    {
        var check = new LibraryCheckViewModel(host, ui);
        check.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(LibraryCheckViewModel.Count)) return;
            OnPropertyChanged(nameof(CheckHeader));
            OnPropertyChanged(nameof(CheckCountText));
            OnPropertyChanged(nameof(CheckWaits));
        };
        check.LibraryChanged += () => Grid?.RefreshIfUndisturbed();
        check.Finished += () => _ = Review?.RefreshAsync();   // it may have held files
        // Imports and a files-folder move find things too: read again when the tab is looked at.
        RightPane.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RightPaneViewModel.SelectedTab) && RightPane.SelectedTab == RightPaneTab.Check) _ = check.RefreshAsync();
        };
        return check;
    }

    private static LibraryView? ViewOf(NavItem item) => item.Key switch
    {
        "inbox" => LibraryView.Inbox,
        "all" => LibraryView.All,
        "trash" => LibraryView.Trash,
        _ => null,
    };

    // New files do not show by themselves: the grid reads its search again when that loses nothing of the user's.
    private void OnBatchFinished(long batchId)
    {
        var report = Jobs!.Batches.FirstOrDefault(b => b.BatchId == batchId)?.Report;
        if (report?.ByKind.GetValueOrDefault(ImportOutcomeKind.Imported) > 0) Grid?.RefreshIfUndisturbed();
        if (report?.ByKind.GetValueOrDefault(ImportOutcomeKind.HeldForReview) > 0) _ = ShowHeldAsync(report);
    }

    private async Task ShowHeldAsync(ImportReport report)
    {
        if (Review is not { } review) return;
        await review.RefreshAsync();
        await InTrashPrompt.ShowAsync(review, review.HeldInTrash(report), Ui);
    }

    // A long import shows its files as they arrive, not only at its end: read at once, then at most every few seconds.
    private void OnImportProgressed() => ReadSoon();

    private void ReadSoon()
    {
        if (_waiting) _moreArrived = true;
        else _ = ReadWhileImportingAsync();
    }

    private async Task ReadWhileImportingAsync()
    {
        _waiting = true;
        try
        {
            do
            {
                _moreArrived = false;
                ReadArrived();
                await Ui.Delay(ReadEvery, _closing.Token);
            }
            while (_moreArrived);
        }
        catch (OperationCanceledException)
        {
            // the library is closing
        }
        finally
        {
            _waiting = false;
        }
    }

    private void OnJobsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JobsViewModel.IsRunning))
        {
            OnPropertyChanged(nameof(IsJobsRunning));
            OnPropertyChanged(nameof(JobsName));
        }

        if (e.PropertyName != nameof(JobsViewModel.ActivityText)) return;
        OnPropertyChanged(nameof(EmptyText));
        UpdateActivity();
    }

    private string? _filesActivity;
    private bool _undoRefused;   // Ctrl+Z was pressed while a change of the tags ran

    private bool IsChanging => TagsPage is { } page && (page.Actions.IsBusy || page.GroupList.IsBusy)
        || FolderChanges is { IsBusy: true };

    private void OnTagChangeEnded()
    {
        if (!_undoRefused || IsChanging) return;
        _undoRefused = false;
        UpdateActivity();
    }

    /// <summary>The title row's text of work on the files folder; null when it ended.</summary>
    internal void ShowFilesActivity(string? text)
    {
        _filesActivity = text;
        UpdateActivity();
    }

    // A move to or from the Trash is the user's own doing and comes before an import. "Closing…" stays.
    private void UpdateActivity()
    {
        if (ActivityText == Strings.StatusClosing) return;
        ActivityText = _filesActivity ?? (_undoRefused ? Strings.UndoWhileChanging : null) ?? Grid?.Commands.ActivityText
            ?? Edits?.ActivityText ?? Undo.ActivityText ?? Jobs?.ActivityText ?? "";
    }

    partial void OnSelectedViewChanged(NavItem? value)
    {
        MarkPlace();
        if (value is null) return;
        using var held = Title?.Hold();   // none yet while the page is made
        if (ViewOf(value) is not null) _lastFiles = value;
        var tagsView = TagsPage is not null && value.Key == "tags";
        if (tagsView) _textOnTags = Search?.Text;
        IsTagsView = tagsView;
        if (IsTagsView) TagsPage!.Show();
        else TagsPage?.Hide();
        if (Search?.Folder is not null) LeaveFolder(ViewOf(value));
        else if (Search is not null && ViewOf(value) is { } view) Search.View = view;
        // A place of files was chosen while a saved search still shows as it is saved: it is left.
        if (ViewOf(value) is not null && SmartFolders is { } smart && smart.Rows.Any(r => r.IsCurrent)) smart.Forget();
    }
}
