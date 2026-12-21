using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Xunit;

namespace Curio.App.Tests;

/// <summary>
/// The shell's five looks: the start page, the start page with an error, the opening page while the database is updated,
/// the library page of an empty library, and the library page with a sync-folder banner and a toast.
/// </summary>
public class ShellSnapshotTests
{
    private static UiContext Ui => new(new ImmediateUiDispatcher(), new FakeDialogService(), new RecordingToastService(),
        new InMemorySettingsStore());

    /// <summary>A toast host whose plain toasts are hidden by a delay the test controls.</summary>
    private static ToastHostViewModel Toasts(out ToastService service)
    {
        service = new ToastService(new ImmediateUiDispatcher(), (span, ct) => Task.Delay(span, ct));
        return new ToastHostViewModel(service, (span, ct) => Task.Delay(span, ct));
    }

    /// <summary>A start page that failed to open, the way the acceptance criteria describes it.</summary>
    private static StartPageViewModel StartWithError()
    {
        var start = new StartPageViewModel(Ui, new NoOpener());
        start.ShowError(OpenFailure.Locked, "C:\\Pictures");
        return start;
    }

    [AvaloniaFact]
    public void Start_page()
    {
        Show(new StartPageViewModel(Ui, new NoOpener()), window =>
            Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, "shell-start")) >= 2));
    }

    [AvaloniaFact]
    public void Start_page_with_an_error()
    {
        var start = StartWithError();

        Show(start, window =>
        {
            Assert.Contains(Strings.OpenFailedLocked, start.ErrorText!, StringComparison.Ordinal);
            Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, "shell-start-error")) >= 2);
        });
    }

    [AvaloniaFact]
    public void Opening_page_migrating()
    {
        var opening = new OpeningPageViewModel();
        opening.StageChanged(OpenStage.Migrating);

        Show(opening, window =>
        {
            Assert.Equal(Strings.OpenStageMigrating, opening.StageText);
            Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, "shell-opening")) >= 2);
        });
    }

    [AvaloniaFact]
    public void Library_page_empty()
    {
        var page = new LibraryPageViewModel(null, Ui);

        Show(page, window =>
        {
            Assert.Equal(6, page.NavItems.Count);
            Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, "shell-library")) >= 2);
        });
    }

    [AvaloniaFact]
    public void Library_page_with_a_banner_and_a_toast()
    {
        var ui = Ui;
        var page = new LibraryPageViewModel(null, ui);
        page.AddNotice(new SyncFolderNotice(new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox"), SyncTarget.Database));
        var toasts = new ToastService(new ImmediateUiDispatcher(), (span, ct) => Task.Delay(span, ct));
        toasts.Show(new ToastMessage(HostNoticeText.RestoredToast("library-20261221-101112.db"), []));

        Show(new ShellViewModel(ui with { Toasts = toasts }, new NoHostFactory()) { CurrentPage = page }, window =>
            Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, "shell-library-banner-toast")) >= 2));
    }

    /// <summary>Shows <paramref name="page"/> in the real window, runs <paramref name="check"/>, and closes it again.</summary>
    private static void Show(object page, Action<MainWindow> check)
    {
        var window = new MainWindow();
        window.Bind(new ShellViewModel(Ui, new NoHostFactory()) { CurrentPage = page }, Toasts(out _));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            check(window);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>Never opens anything: the pages here are set by hand.</summary>
    private sealed class NoHostFactory : ILibraryHostFactory
    {
        public Task<LibraryHost> OpenAsync(HostOpenRequest request, IProgress<OpenStage> progress, CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class NoOpener : ILibraryOpener
    {
        public Task OpenAsync(HostOpenRequest request) => Task.CompletedTask;
    }
}