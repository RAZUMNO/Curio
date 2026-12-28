using Avalonia.Controls;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Core.Time;
using Curio.Media.Files;
using Curio.Media.Platform;

namespace Curio.App.Tests;

/// <summary>Builds the shell and the platform services the way the app does, with fakes; what workers tell comes on the UI thread.</summary>
internal static class UiTestHarness
{
    public static PlatformServices Platform(IFileStore? files = null, ISyncFolderDetector? sync = null, IClock? clock = null, string? appFolder = null) =>
        new(clock ?? new FakeClock(1_700_000_000_000), files ?? new FileStore(), new UnsupportedRecycleBin(), sync ?? new FakeSyncDetector(),
            new FreeSpace(), appFolder ?? Path.GetTempPath());

    /// <summary>The shell with no library: the start page, unless <paramref name="demoItemCount"/> makes it a demo library page.</summary>
    public static ShellViewModel Shell(AppSettingsStore settings, PlatformServices? platform = null, IDialogService? dialogs = null,
        IToastService? toasts = null, int? demoItemCount = null) =>
        new(UiThreadDispatcher.Instance, dialogs ?? new FakeDialogService(), settings, platform ?? Platform(), toasts, demoItemCount);

    /// <summary>The demo library page with <paramref name="demoItemCount"/> placeholder tiles and no library.</summary>
    public static ShellViewModel DemoShell(int demoItemCount, AppSettingsStore? settings = null, IDialogService? dialogs = null,
        IToastService? toasts = null)
    {
        var store = settings ?? new AppSettingsStore(Path.Combine(Path.GetTempPath(), "curio-app-tests-" + Guid.NewGuid().ToString("N"), "settings.json"));
        return Shell(store, Platform(), dialogs, toasts, demoItemCount);
    }

    public static LibraryPage LibraryPageOf(Window window) =>
        window.GetVisualDescendants().OfType<LibraryPage>().Single();
}
