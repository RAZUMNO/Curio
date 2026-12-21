using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
/// <para>
/// Every one of them asserts through the visual tree what its name promises, not only that something was drawn: a window
/// showing nothing but a fallback <c>ToString()</c> passes a colour count just as well as the real page.
/// </para>
/// </summary>
public class ShellSnapshotTests
{
    private static UiContext Ui => new(new ImmediateUiDispatcher(), new FakeDialogService(), new RecordingToastService(),
        new InMemorySettingsStore());

    /// <summary>A toast host whose plain toasts are hidden by a delay the test controls.</summary>
    private static ToastHostViewModel Toasts(out ToastService service)
    {
        service = new ToastService(new ImmediateUiDispatcher());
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
        {
            AssertVisibleButton(window, Strings.StartCreate);
            AssertVisibleButton(window, Strings.StartOpen);
            Capture(window, "shell-start");
        });
    }

    [AvaloniaFact]
    public void Start_page_with_an_error()
    {
        var start = StartWithError();

        Show(start, window =>
        {
            Assert.Contains(Strings.OpenFailedLocked, start.ErrorText!, StringComparison.Ordinal);
            AssertVisibleText(window, start.ErrorText!);
            AssertVisibleButton(window, Strings.StartCreate);
            Capture(window, "shell-start-error");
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
            AssertVisibleText(window, Strings.OpenStageMigrating);
            var bars = window.GetVisualDescendants().OfType<ProgressBar>().Where(p => p.IsVisible).ToList();
            Assert.Single(bars);
            Assert.True(bars[0].IsIndeterminate);
            Capture(window, "shell-opening");
        });
    }

    [AvaloniaFact]
    public void Library_page_empty()
    {
        var page = new LibraryPageViewModel(null, Ui);

        Show(page, window =>
        {
            Assert.Equal(6, page.NavItems.Count);
            var nav = TestTree.Named<ListBox>(window, "NavList");
            Assert.Equal(6, nav.ItemCount);
            foreach (var item in page.NavItems) AssertVisibleText(window, item.Header);

            var tabs = TestTree.Named<ListBox>(window, "PaneTabs");
            Assert.Equal(4, tabs.ItemCount);
            AssertVisibleText(window, Strings.PaneInfo);
            AssertVisibleText(window, Strings.PaneJobs);
            AssertVisibleText(window, Strings.PaneReview);
            AssertVisibleText(window, Strings.PaneCheck);

            AssertVisibleText(window, page.StatusText);
            Capture(window, "shell-library");
        });
    }

    /// <summary>
    /// The library page with a sync-folder banner and a toast, in the real window: the shell hosts the page and the toast
    /// host's data context is the toast host view-model, so both sentences really are on screen.
    /// </summary>
    [AvaloniaFact]
    public void Library_page_with_a_banner_and_a_toast()
    {
        var ui = Ui;
        var toasts = new ToastService(new ImmediateUiDispatcher());
        var host = new ToastHostViewModel(toasts);
        var page = new LibraryPageViewModel(null, ui);
        var hit = new SyncFolderHit(SyncHitKind.KnownClient, "Dropbox");
        page.AddNotice(new SyncFolderNotice(hit, SyncTarget.Database));
        var sentence = HostNoticeText.SyncSentence(hit, SyncTarget.Database);
        var toastText = HostNoticeText.RestoredToast("library-20261221-101112.db");
        toasts.Show(new ToastMessage(toastText, []));

        var shell = new ShellViewModel(ui with { Toasts = toasts }, new NoHostFactory()) { CurrentPage = page };
        Show(shell, host, window =>
        {
            AssertVisibleText(window, sentence);
            AssertVisibleText(window, toastText);
            Assert.True(TestTree.Named<Border>(window, "Toast").IsVisible);
            Capture(window, "shell-library-banner-toast");
        });
    }

    /// <summary>Shows <paramref name="page"/> in the real window, runs <paramref name="check"/>, and closes it again.</summary>
    private static void Show(object page, Action<MainWindow> check) =>
        Show(new ShellViewModel(Ui, new NoHostFactory()) { CurrentPage = page }, Toasts(out _), check);

    private static void Show(ShellViewModel shell, ToastHostViewModel toasts, Action<MainWindow> check)
    {
        var window = new MainWindow();
        window.Bind(shell, toasts);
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

    private static void Capture(MainWindow window, string name) =>
        Assert.True(Snapshots.DistinctColors(Snapshots.Capture(window, name)) >= 2, $"{name} drew nothing.");

    /// <summary>Fails unless a visible TextBlock under the window shows exactly <paramref name="text"/>.</summary>
    private static void AssertVisibleText(MainWindow window, string text)
    {
        var shown = window.GetVisualDescendants().OfType<TextBlock>()
            .Any(t => t.IsVisible && string.Equals(t.Text, text, StringComparison.Ordinal));
        Assert.True(shown, $"Nothing on screen shows \"{text}\".");
    }

    /// <summary>Fails unless a visible button under the window is labelled <paramref name="content"/>.</summary>
    private static void AssertVisibleButton(MainWindow window, string content)
    {
        var shown = window.GetVisualDescendants().OfType<Button>()
            .Any(b => b.IsVisible && string.Equals(b.Content as string, content, StringComparison.Ordinal));
        Assert.True(shown, $"No visible button says \"{content}\".");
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