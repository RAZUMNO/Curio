using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Files;
using Curio.Media.Video;

namespace Curio.App.ViewModels;

/// <summary>Which colour a banner is drawn with (the tokens in <c>Themes/Tokens.axaml</c> carry the colour itself).</summary>
public enum BannerTone
{
    /// <summary>Something to know, nothing is wrong.</summary>
    Info,

    /// <summary>Something is off but the library works.</summary>
    Warning,

    /// <summary>The library is damaged or a file it needs is gone.</summary>
    Error,
}

/// <summary>One button of a banner. <see cref="Run"/> does the work and returns its task; the banner waits for it.</summary>
public sealed record BannerAction(string Label, Func<Task> Run)
{
    /// <summary>The command the banner's button binds to.</summary>
    public IAsyncRelayCommand RunCommand { get; } = new AsyncRelayCommand(Run);
}

/// <summary>
/// One banner of the library page: a sentence, what the user can do about it, and whether the user can put it away. The
/// sentence and the actions come from a <see cref="HostNotice"/>; the view-model itself holds nothing but what the view binds
/// to, so a banner can be built and checked without a host.
/// </summary>
public sealed partial class BannerViewModel : ObservableObject
{
    private readonly UiContext? _ui;
    private readonly LibraryPageViewModel? _page;

    /// <summary>
    /// The banner for <paramref name="notice"/> with nothing behind it (a test, or a check of the sentence), or null when the
    /// notice gets no banner at all (a pause is Task 14's, the files root coming back is Task 21's).
    /// </summary>
    public static BannerViewModel? For(HostNotice notice) => For(notice, null, null);

    /// <summary>
    /// The banner for <paramref name="notice"/>, wired to <paramref name="ui"/> and <paramref name="page"/> so its actions can
    /// close the library, restore a backup and reopen it; null when the notice gets no banner.
    /// </summary>
    public static BannerViewModel? For(HostNotice notice, UiContext? ui, LibraryPageViewModel? page)
    {
        ArgumentNullException.ThrowIfNull(notice);
        return notice switch
        {
            SyncFolderNotice sync => Create(ui, page, HostNoticeText.SyncSentence(sync.Hit, sync.Target), [], false,
                sync.Target == SyncTarget.Database ? BannerTone.Warning : BannerTone.Info, notice),
            IntegrityNotice integrity => Create(ui, page, Strings.BannerIntegrity,
                [new BannerAction(Strings.BannerRestoreBackup, () => RestoreAsync(integrity, ui, page))], false,
                BannerTone.Error, notice),
            MovePendingNotice pending => Create(ui, page,
                string.Format(CultureInfo.CurrentCulture, Strings.BannerMovePending, pending.Target, pending.Error),
                [
                    new BannerAction(Strings.CommonRetry, () => RetryAsync(pending, ui, page)),
                    new BannerAction(Strings.BannerAbandonMove, () => AbandonAsync(pending, ui, page)),
                ],
                false, BannerTone.Warning, notice),
            BackupFailedNotice backup => Create(ui, page,
                string.Format(CultureInfo.CurrentCulture, Strings.BannerBackupFailed, backup.Detail), [], true,
                BannerTone.Warning, notice),
            FfmpegNotice => Create(ui, page, Strings.BannerFfmpeg, [], true, BannerTone.Warning, notice),
            _ => null,
        };
    }

    private static BannerViewModel Create(
        UiContext? ui,
        LibraryPageViewModel? page,
        string text,
        IReadOnlyList<BannerAction> actions,
        bool dismissable,
        BannerTone tone,
        HostNotice notice) =>
        new(ui, page, text, actions, dismissable, tone) { Notice = notice, NoticeKey = NoticeKeyOf(notice) };

    private BannerViewModel(UiContext? ui, LibraryPageViewModel? page, string text, IReadOnlyList<BannerAction> actions, bool dismissable, BannerTone tone)
    {
        _ui = ui;
        _page = page;
        Text = text;
        Actions = actions;
        Dismissable = dismissable;
        Tone = tone;
    }

    [ObservableProperty]
    private string _text = "";

    [ObservableProperty]
    private IReadOnlyList<BannerAction> _actions = [];

    [ObservableProperty]
    private bool _dismissable;

    [ObservableProperty]
    private BannerTone _tone;

    /// <summary>True while one of the banner's actions runs: its buttons are disabled so it cannot run twice.</summary>
    [ObservableProperty]
    private bool _busy;

    /// <summary>The notice this banner came from, so the page can forget it when the banner goes.</summary>
    internal HostNotice? Notice { get; set; }

    /// <summary>
    /// What makes two notices the same one (type and payload): the page shows a notice only once.
    /// </summary>
    internal string NoticeKey { get; init; } = "";

    /// <summary>True while the banner is drawn as an <see cref="BannerTone.Info"/> one.</summary>
    public bool IsInfo => Tone == BannerTone.Info;

    /// <summary>True while the banner is drawn as an <see cref="BannerTone.Warning"/> one.</summary>
    public bool IsWarning => Tone == BannerTone.Warning;

    /// <summary>True while the banner is drawn as an <see cref="BannerTone.Error"/> one.</summary>
    public bool IsError => Tone == BannerTone.Error;

    /// <summary>The dismiss button: the page takes the banner away (and lets the notice come back if it arrives again).</summary>
    [RelayCommand]
    private void Dismiss() => _page?.Remove(this);

    /// <summary>The banner for a sync-folder hit, with nothing behind it (a test, or a check of the sentence).</summary>
    public static BannerViewModel? For(SyncFolderHit hit, SyncTarget target) =>
        For(new SyncFolderNotice(hit, target), null, null);

    private static string NoticeKeyOf(HostNotice notice) => notice switch
    {
        SyncFolderNotice s => $"sync|{s.Target}|{s.Hit.Kind}|{s.Hit.Provider}",
        IntegrityNotice i => $"integrity|{i.Detail}",
        MovePendingNotice m => $"move|{m.Target}|{m.Error}",
        BackupFailedNotice b => $"backup|{b.Detail}",
        FfmpegNotice f => $"ffmpeg|{f.Status}",
        _ => notice.GetType().Name,
    };

    /// <summary>
    /// "Restore newest backup…": confirm, close the library, restore, reopen, and tell the user which backup came back. With
    /// no backup to restore it says so instead, and with any other failure it says so in a toast — either way the library
    /// comes back open, because the user's library was open when they pressed the button.
    /// </summary>
    private static async Task RestoreAsync(IntegrityNotice notice, UiContext? ui, LibraryPageViewModel? page)
    {
        if (ui is null || page is null || page.Host is null) return;   // the library is already gone: nothing to restore into
        var yes = await ui.Dialogs.ConfirmAsync(Strings.CommonCloseLibrary, Strings.BannerRestoreConfirm, Strings.CommonRestore);
        if (!yes) return;
        var root = page.Root;
        var platform = page.Platform;
        if (root is null || platform is null) return;
        await page.Shell!.CloseLibraryAsync();
        try
        {
            var backup = await LibraryHost.RestoreNewestBackupAsync(root, platform);
            await ReopenAsync(page, root);
            ui.Toasts.Show(new ToastMessage(HostNoticeText.RestoredToast(backup), []));
        }
        catch (FileNotFoundException)
        {
            await ui.Dialogs.ConfirmAsync(Strings.BannerNoBackup,
                string.Format(CultureInfo.CurrentCulture, Strings.BannerNoBackupDetail, root), Strings.CommonOk);
            await ReopenAsync(page, root);
        }
        catch (Exception e)
        {
            await ReopenAsync(page, root);
            ui.Toasts.Show(new ToastMessage(e.Message, []));
        }
    }

    /// <summary>Opens the library again after a restore that did not happen or did not finish.</summary>
    private static Task ReopenAsync(LibraryPageViewModel page, string root) =>
        page.Shell!.OpenLibraryAsync(new HostOpenRequest(root, Create: false));

    /// <summary>
    /// "Try again": runs the unfinished move's resume. The banner stays when the move cannot run yet, and the user is told
    /// why — swallowing the failure would leave them pressing a button that does nothing.
    /// </summary>
    private static async Task RetryAsync(MovePendingNotice notice, UiContext? ui, LibraryPageViewModel? page)
    {
        if (page?.Host is null) return;
        page.Busy = true;
        try
        {
            await page.Host.Move.ResumePendingAsync(new Progress<double>(), CancellationToken.None);
            page.Remove(page.Banners.FirstOrDefault(b => b.Notice is MovePendingNotice));
        }
        catch (Exception e)
        {
            ui?.Toasts.Show(new ToastMessage(e.Message, []));
        }
        finally
        {
            page.Busy = false;
        }
    }

    /// <summary>"Abandon the move": confirm, then drop the pending move so the library opens on its own root.</summary>
    private static async Task AbandonAsync(MovePendingNotice notice, UiContext? ui, LibraryPageViewModel? page)
    {
        if (page?.Host is null || ui is null) return;
        var yes = await ui.Dialogs.ConfirmAsync(Strings.BannerAbandonMove,
            string.Format(CultureInfo.CurrentCulture, Strings.BannerAbandonConfirm, notice.Target), Strings.BannerAbandonMove);
        if (!yes || page.Host is null) return;
        page.Busy = true;
        try
        {
            await page.Host.Move.AbandonPendingAsync(CancellationToken.None);
            page.Remove(page.Banners.FirstOrDefault(b => b.Notice is MovePendingNotice));
        }
        finally
        {
            page.Busy = false;
        }
    }
}