using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;

namespace Curio.App.Tests;

/// <summary>Nothing of a library goes into Curio's own folder, which an uninstall deletes (MU spec §6).</summary>
public sealed class ProgramFolderTests
{
    private static string Program(HostFixture f) => Path.Combine(f.Tmp.Path, "CurioApp");

    private static PlatformServices Installed(HostFixture f) => f.Platform() with { ProgramFolder = Program(f) };

    private static ShellViewModel Shell(HostFixture f, PlatformServices platform, FakeDialogService? dialogs = null, FakeToastService? toasts = null)
    {
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")), platform, dialogs, toasts);
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, platform, p, ct, f.Options());
        return shell;
    }

    [AvaloniaTheory]
    [InlineData("create", "CurioApp")]
    [InlineData("create", "CURIOAPP/x")]
    [InlineData("open", "CurioApp")]
    [InlineData("open", "CurioApp/x")]
    [InlineData("move files", "CurioApp")]
    [InlineData("move files", "CURIOAPP/x")]
    [InlineData("locate files", "CurioApp")]
    [InlineData("locate files", "CURIOAPP/x")]
    [InlineData("backup folder", "CurioApp")]
    [InlineData("backup folder", "CURIOAPP/x")]
    public async Task Nothing_goes_into_the_program_folder(string what, string inside)
    {
        using var f = new HostFixture();
        var target = Path.Combine([f.Tmp.Path, .. inside.Split('/')]);
        var platform = Installed(f);
        var dialogs = new FakeDialogService();
        switch (what)
        {
            case "create":
            {
                var shell = Shell(f, platform);

                await shell.OpenLibraryAsync(new HostOpenRequest(target, Create: true));

                Assert.Equal(Strings.StartErrorInProgramFolder, Assert.IsType<StartPageViewModel>(shell.CurrentPage).ErrorText);
                Assert.False(Directory.Exists(target));
                break;
            }

            case "open":
            {
                // A library that got there some other way.
                await f.CreateAndCloseAsync();
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(f.Root, target);
                var database = File.ReadAllBytes(Path.Combine(target, "library.db"));
                var shell = Shell(f, platform);

                await shell.OpenLibraryAsync(new HostOpenRequest(target, Create: false));

                Assert.Equal(Strings.StartErrorOpenInProgramFolder, Assert.IsType<StartPageViewModel>(shell.CurrentPage).ErrorText);
                Assert.Equal(database, File.ReadAllBytes(Path.Combine(target, "library.db")));
                break;
            }

            case "move files":
            {
                Directory.CreateDirectory(target);
                await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, true), platform, new RecordingProgress(),
                    TestContext.Current.CancellationToken, f.Options());
                var ui = new UiContext(ImmediateUiDispatcher.Instance, dialogs, new FakeToastService(),
                    new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")));
                var vm = new SettingsViewModel(host, ui);
                await vm.SettledAsync();
                dialogs.FolderAnswers.Enqueue(target);

                await vm.MoveFilesRootCommand.ExecuteAsync(null);

                Assert.Equal(Strings.SettingsFolderInProgram, vm.StatusText);
                Assert.Empty(dialogs.Confirms);
                Assert.Empty(Directory.EnumerateFileSystemEntries(target));
                Assert.Equal(f.FilesRoot, host.Session.Layout.FilesRoot);
                await vm.CloseAsync();
                break;
            }

            case "locate files":
            {
                await f.CreateAndCloseAsync();
                // A copy of the files folder in the program folder, the folder itself gone: the banner offers to locate it.
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                Directory.Move(f.FilesRoot, target);
                var shell = Shell(f, platform, dialogs);
                var toasts = new FakeToastService();
                shell = Shell(f, platform, dialogs, toasts);
                await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
                var banner = shell.Banners.Single(b => b.Actions.Count > 1 && b.Actions[1].Label == Strings.BannerFilesRootLocate);
                dialogs.FolderAnswers.Enqueue(target);

                await banner.Actions[1].RunCommand.ExecuteAsync(null);

                Assert.Empty(dialogs.RelocateDialogs);
                Assert.Contains(toasts.Shown, t => t.Text == Strings.SettingsFolderInProgram);
                await shell.CloseLibraryAsync();
                break;
            }

            default:
            {
                await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, true), platform, new RecordingProgress(),
                    TestContext.Current.CancellationToken, f.Options());
                var ui = new UiContext(ImmediateUiDispatcher.Instance, dialogs, new FakeToastService(),
                    new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json")));
                var vm = new SettingsViewModel(host, ui);
                await vm.SettledAsync();

                vm.BackupFolder = target;
                Assert.Equal(Strings.SettingsFolderInProgram, vm.BackupFolderError);
                await vm.SaveCommand.ExecuteAsync(null);

                Assert.Null(host.Session.Settings.BackupFolder);
                Assert.False(Directory.Exists(target));
                await vm.CloseAsync();
                break;
            }
        }
    }

    // A link that only the disk tells about is found when it is saved.
    [AvaloniaFact]
    public async Task A_backup_folder_that_leads_into_the_program_folder_by_a_link_is_not_saved()
    {
        using var f = new HostFixture();
        var platform = Installed(f);
        Directory.CreateDirectory(Program(f));
        var link = Path.Combine(f.Tmp.Path, "link");
        try
        {
            Directory.CreateSymbolicLink(link, Program(f));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("This account may not make links.");
        }

        await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(f.Root, true), platform, new RecordingProgress(),
            TestContext.Current.CancellationToken, f.Options());
        var vm = new SettingsViewModel(host, new UiContext(ImmediateUiDispatcher.Instance, new FakeDialogService(), new FakeToastService(),
            new AppSettingsStore(Path.Combine(f.Tmp.Path, "settings.json"))));
        await vm.SettledAsync();
        vm.BackupFolder = Path.Combine(link, "backups");

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(Strings.SettingsFolderInProgram, vm.BackupFolderError);
        Assert.Null(host.Session.Settings.BackupFolder);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_neighbour_with_a_similar_name_is_allowed()
    {
        using var f = new HostFixture();
        foreach (var name in new[] { "CurioApp2", "Curio" })
        {
            await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(Path.Combine(f.Tmp.Path, name), true), Installed(f),
                new RecordingProgress(), TestContext.Current.CancellationToken, f.Options());
            Assert.True(File.Exists(host.Session.Layout.LibraryDb));
        }
    }

    [AvaloniaFact]
    public async Task A_copy_that_was_not_installed_has_no_such_folder()
    {
        using var f = new HostFixture();

        await using var host = await LibraryHost.OpenAsync(new HostOpenRequest(Path.Combine(Program(f), "x"), true), f.Platform(),
            new RecordingProgress(), TestContext.Current.CancellationToken, f.Options());

        Assert.Null(host.ProgramFolder);
        Assert.False(host.InProgramFolder(Program(f)));
        Assert.Null(new NoUpdater().ProgramFolder);
    }
}
