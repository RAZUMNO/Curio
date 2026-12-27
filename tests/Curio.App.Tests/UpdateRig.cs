using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Data.Tests;

namespace Curio.App.Tests;

/// <summary>Records the pages the app asked the browser for.</summary>
internal sealed class FakeWebPages : IWebPages
{
    public List<Uri> Opened { get; } = [];

    /// <summary>No browser opens.</summary>
    public bool Fails { get; set; }

    public Task<bool> OpenAsync(Uri page)
    {
        Opened.Add(page);
        return Task.FromResult(!Fails);
    }
}

/// <summary>A shell with an installed Curio that has no files and no network, and toasts whose time the test ends.</summary>
internal sealed class UpdateRig : IAsyncDisposable
{
    public static readonly Version Next = new(AppVersion.Current.Major, AppVersion.Current.Minor + 1, 0);

    private readonly TempDir _tmp = new();

    public UpdateRig(Action<FakeUpdater>? updater = null, Func<AppSettings, AppSettings>? stored = null, string? settingsFile = null,
        IUiDispatcher? dispatcher = null)
    {
        updater?.Invoke(Updater);
        var ui = dispatcher ?? UiThreadDispatcher.Instance;
        Settings = new AppSettingsStore(settingsFile ?? Path.Combine(_tmp.Path, "settings.json"));
        if (stored is not null) Settings.Update(stored);
        Service = new UpdateService(Updater, Settings, Library.Clock, ui, ServiceDelay.Delay);
        Toasts = new ToastService(ui, ToastDelay.Delay);
        Shell = new ShellViewModel(ui, Dialogs, Settings, Library.Platform(), Toasts, updates: Service, pages: Pages);
    }

    public HostFixture Library { get; } = new();
    public FakeUpdater Updater { get; } = new();
    public FakeDialogService Dialogs { get; } = new();
    public FakeWebPages Pages { get; } = new();
    public HandDelay ServiceDelay { get; } = new();
    public HandDelay ToastDelay { get; } = new();
    public AppSettingsStore Settings { get; }
    public UpdateService Service { get; }
    public ToastService Toasts { get; }
    public ShellViewModel Shell { get; }
    public UpdatesViewModel Updates => Shell.Updates!;

    /// <summary>A look that finds <paramref name="version"/> and downloads it.</summary>
    public async Task FindAsync(Version version)
    {
        Updater.Offered = FakeUpdater.Offer(version);
        await CheckAsync();
    }

    public async Task CheckAsync()
    {
        await Service.CheckNowAsync();
        Dispatcher.UIThread.RunJobs();
    }

    public async ValueTask DisposeAsync()
    {
        await Shell.CloseLibraryAsync();
        Shell.Dispose();
        await Service.DisposeAsync();
        Toasts.Dispose();
        Library.Dispose();
        _tmp.Dispose();
    }
}
