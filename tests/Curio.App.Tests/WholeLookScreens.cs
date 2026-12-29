using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Core.Tags;
using Curio.Data.Tests;

namespace Curio.App.Tests;

/// <summary>
/// The one list of screens the whole-look tests go through, in every theme. Screens that share a library are one group:
/// the group is built once per theme, walked screen by screen, each screen resized and checked, and the findings are kept
/// for the tests to read. The pictures come with it: <c>mda-size-*</c> of the default theme at 900 × 560, and of another
/// theme <c>sp-size-*</c> or <c>ef-{dark,light}-size-*</c> at both of its sizes. A theme with a light version
/// is looked at in both.
/// </summary>
internal static class WholeLook
{
    public const string Scaled = "900x560 at 175 %";

    // A screen of each kind also with text scaled up, in the smallest window Windows gives it then.
    private static readonly string[] AlsoScaled = ["page-busy", "page-one", "dialog-export", "dialog-confirm", "settings-library", "settings-grid"];

    public const string Own = "own";   // a window that keeps the size it gives itself

    public static readonly (int Width, int Height)[] PageSizes = [(900, 560), (1200, 760), (1440, 900)];

    // The other themes: the smallest window and a large one, so that CI does not get much slower.
    private static readonly (int Width, int Height)[] OtherSizes = [PageSizes[0], PageSizes[^1]];

    /// <summary>Screen, its group. The order of a group is the order it is walked in.</summary>
    private static readonly (string Screen, string Group)[] List =
    [
        ("page-inbox", "library"), ("page-busy", "library"), ("page-one", "library"), ("page-several", "library"),
        ("page-nothing", "library"), ("page-folder", "library"), ("page-folder-deep", "library"), ("page-smart-changed", "library"),
        ("page-search-warning", "library"), ("empty-search", "library"), ("page-trash", "library"), ("tags", "library"),
        ("tags-chosen", "library"), ("tags-group", "library"), ("jobs", "library"), ("review", "library"), ("check", "check"),
        ("empty-library", "empty-library"), ("empty-inbox", "empty-inbox"),
        ("start", "start"), ("start-damaged", "start"), ("opening", "opening"),
        ("settings-appearance", "settings"), ("settings-library", "settings"), ("settings-import", "settings"),
        ("settings-grid", "settings"),
        ("compare", "compare"), ("make-thumbnail", "make-thumbnail"),
        .. DialogNames.Select(n => ("dialog-" + n, "dialog-" + n)),
    ];

    private static string[] DialogNames =>
    [
        "confirm", "confirm-delete", "confirm-restore", "import", "export", "folder-picker", "folder-name", "tag-rename",
        "unused-tags", "restore-backup", "restore-empty", "move", "move-ended", "relocate",
    ];

    private static bool IsDefault(string theme) => theme == ThemeList.Default.Key;

    public static TheoryData<string, string> Screens
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var theme in ThemeList.All)
            {
                foreach (var (screen, _) in List) data.Add(theme.Key, screen);
            }

            return data;
        }
    }

    /// <summary>The screens of every theme that has a light version.</summary>
    public static TheoryData<string, string> LightScreens
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var theme in ThemeList.All.Where(e => e.HasLight && !IsDefault(e.Key)))
            {
                foreach (var (screen, _) in List) data.Add(theme.Key, screen);
            }

            return data;
        }
    }

    public static TheoryData<string, string, string> ScreensAndSizes
    {
        get
        {
            var data = new TheoryData<string, string, string>();
            foreach (var theme in ThemeList.All.Select(e => e.Key))
            {
                foreach (var (screen, group) in List)
                {
                    var sizes = group.StartsWith("dialog-", StringComparison.Ordinal)
                        ? [Own]
                        : (IsDefault(theme) ? PageSizes : OtherSizes).Select(s => $"{s.Width}x{s.Height}");
                    foreach (var size in sizes) data.Add(theme, screen, size);
                    if (IsDefault(theme) && AlsoScaled.Contains(screen)) data.Add(theme, screen, Scaled);
                }
            }

            return data;
        }
    }

    private static readonly Dictionary<(string Theme, string Group), Task<Walk>> Groups = [];

    public static async Task<IReadOnlyList<LookFinding>> FindingsAsync(string theme, string screen)
    {
        var group = List.Single(s => s.Screen == screen).Group;
        if (!Groups.TryGetValue((theme, group), out var task)) Groups[(theme, group)] = task = RunAsync(theme, group);
        var walk = await task;
        Assert.Contains(screen, walk.Walked);   // a screen nothing looked at has nothing wrong with it
        return [.. walk.Findings.Where(f => f.Screen == screen)];
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Walk> RunAsync(string theme, string group)
    {
        var walk = new Walk(theme);
        App.Themes.Apply(theme, ThemeMode.Dark);
        try
        {
            await (group switch
            {
                "library" => LibraryAsync(walk),
                "check" => CheckAsync(walk),
                "empty-library" or "empty-inbox" => EmptyAsync(walk, group),
                "start" => StartAsync(walk),
                "opening" => OpeningAsync(walk),
                "settings" => SettingsAsync(walk),
                "compare" => CompareAsync(walk),
                "make-thumbnail" => ThumbnailAsync(walk),
                _ => DialogAsync(walk, group["dialog-".Length..]),
            });
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }

        return walk;
    }

    // ---- walking a screen through its sizes

    private sealed class Walk(string theme)
    {
        public List<LookFinding> Findings { get; } = [];

        public HashSet<string> Walked { get; } = [];

        public async Task ScreenAsync(string screen, Window window, Func<bool, Task>? atSize = null, bool resizes = true)
        {
            Walked.Add(screen);
            window.RequestedThemeVariant = ThemeVariant.Default;   // the mode is the theme service's, as in the app
            var sizes = resizes ? IsDefault(theme) ? PageSizes : OtherSizes : [(0, 0)];
            foreach (var (width, height) in sizes)
            {
                if (resizes) Resize(window, width, height);
                if (atSize is not null) await atSize(width == 900);
                await SettleAsync(window);
                var size = resizes ? $"{width}x{height}" : Own;
                LookChecks.Run(screen, size, window, Findings);
                if (!IsDefault(theme))
                {
                    var tail_ = resizes ? $"{screen}-{width}" : screen;
                    if (!ThemeList.Find(theme).HasLight)
                    {
                        Snapshots.Capture(window, $"sp-size-{tail_}");
                        continue;
                    }

                    Snapshots.Capture(window, $"ef-dark-size-{tail_}");
                    App.Themes.Apply(theme, ThemeMode.Light);
                    await SettleAsync(window);
                    LookChecks.Run(screen, size, window, Findings);
                    LookChecks.Yellow(screen, size, window, Findings);
                    Snapshots.Capture(window, $"ef-light-size-{tail_}");
                    App.Themes.Apply(theme, ThemeMode.Dark);
                    await SettleAsync(window);
                    continue;
                }

                if (resizes && width != 900) continue;
                if (AlsoScaled.Contains(screen))
                {
                    window.SetRenderScaling(1.75);
                    await SettleAsync(window);
                    LookChecks.Run(screen, Scaled, window, Findings);
                    Snapshots.Capture(window, $"mda-size-{screen}-175-dark");
                    window.SetRenderScaling(1);
                    await SettleAsync(window);
                }

                foreach (var mode in new[] { ThemeMode.Light, ThemeMode.Dark })
                {
                    App.Themes.Apply("curio", mode);
                    await SettleAsync(window);
                    var tail = mode == ThemeMode.Dark ? "dark" : "light";
                    Snapshots.Capture(window, $"mda-size-{screen}-{tail}");
                }
            }
        }
    }

    public static void Resize(Window window, double width, double height)
    {
        var impl = window.PlatformImpl!;
        var resize = impl.GetType().GetMethods().Single(m => m.Name == "Resize" && m.GetParameters().Length == 2);
        resize.Invoke(impl, [new Avalonia.Size(width, height), WindowResizeReason.User]);
        Dispatcher.UIThread.RunJobs();
    }

    public static async Task SettleAsync(Window window)
    {
        for (var i = 0; i < 3; i++)
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            await Task.Delay(10, Ct);
        }

        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
    }

    // ---- the library page

    private static readonly string LongName = PanelSnapshots.LongName(".png").Replace("holiday_in_the_mountains", "отпуск_в_горах", StringComparison.Ordinal);

    private static readonly (string From, string To)[] Russian =
    [
        ("Japanese prints", "Японские гравюры укиё-э и другие оттиски"),
        ("Paintings", "Картины"),
        ("Botanical", "Ботанические иллюстрации"),
        ("Reference", "Референсы"),
    ];

    private static async Task<FolderFixture> OpenLibraryAsync()
    {
        var f = await FolderFixture.OpenAsync(PageSnapshotTests.Library.Length, width: 1440, height: 900);
        var ids = await PageSnapshotTests.FillAsync(f);
        foreach (var (from, to) in Russian) await f.Host.Folders.RenameAsync(f.Row(from).Id, to, Ct);
        await f.UntilAsync(() => f.Tree.Rows.Any(r => r.Name == Russian[0].To), "the new names");
        var parent = f.Row(Russian[0].To).Id;
        foreach (var name in (string[])["Хиросигэ", "Пятьдесят три станции дороги Токайдо", "Станция Сёно, ливень в бамбуковой роще", "Оттиски разных лет", "Самые поздние оттиски с потёртостями"])
            parent = await f.FolderAsync(name, parent);
        await f.PutAsync(parent, ids[0], ids[1]);
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE file_names SET name = $long WHERE file_id = $long_id;
                UPDATE file_names SET name = 'Утагава Хиросигэ — внезапный ливень над мостом.jpg' WHERE file_id = $first;
                """;
            cmd.Parameters.AddWithValue("$long", LongName);
            cmd.Parameters.AddWithValue("$long_id", ids[1]);
            cmd.Parameters.AddWithValue("$first", ids[0]);
            return cmd.ExecuteNonQuery();
        }, Ct);
        await f.Host.Tags.AddAsync([ids[1], ids[2]], TagList.Parse(
            "character:очень_длинное_имя_персонажа_которое_не_помещается_ни_в_одну_строку_панели\nтигр\nджунгли\nbuffalo", f.Host.Tags.Groups)!, null, Ct);
        var smart = f.Page.SmartFolders!;
        await f.Host.Folders.RenameSmartAsync(smart.Rows.Single(r => r.Name == "Night scenes").Id, "Ночные сцены с луной и фонарями", Ct);
        f.Search.Refresh();
        return f;
    }

    private static async Task LibraryAsync(Walk walk)
    {
        await using var f = await OpenLibraryAsync();
        var page = f.Page;
        var grid = page.Grid!;
        var window = f.Window;
        using var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance, (_, ct) => Task.Delay(Timeout.InfiniteTimeSpan, ct));
        page.Messages = messages;
        var ids = f.Files.Reverse().ToArray();

        // A narrow window has the right side closed; a screen that is about it opens it over the grid.
        Task Open(bool narrow, RightPaneTab tab)
        {
            if (narrow) page.RightPane.Open(tab);
            return Task.CompletedTask;
        }

        Task Close(bool narrow)
        {
            page.RightPane.ShowInfo();
            return Task.CompletedTask;
        }

        async Task SelectAsync(params int[] at)
        {
            grid.Selection.Source = grid.Items;
            grid.Selection.Clear();
            foreach (var i in at) grid.Selection.Select(i);
            page.ShowSelection();
            await f.UntilAsync(() => page.Tags!.Idle.IsCompleted, "the tags");
            if (at.Length == 1) await f.UntilAsync(() => page.Preview!.Picture is not null && page.Inspector!.HasFile, "the preview");
            if (at.Length > 1) await f.UntilAsync(() => page.Preview!.Stack.Count == 3 && page.Inspector!.HasTotal, "the stack");
        }

        async Task TilesAsync()
        {
            await SettleAsync(window);
            for (var i = 0; i < 12; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(25, Ct);   // the tiles' pictures
            }
        }

        await f.UntilAsync(() => grid.Items.Count == 20 && f.Tree.Rows.All(r => r.Cover is not null), "the Inbox");
        await TilesAsync();
        await walk.ScreenAsync("page-inbox", window, Close);

        await SelectAsync(1);
        messages.Show(new ToastMessage("Imported 2,998 files; 2 could not be read and are listed in Jobs.", [new ToastAction("Undo", () => Task.CompletedTask)]));
        page.ActivityText = "Importing 120 of 3,000 files from Фотографии с дачи…";
        await Task.Delay(300, Ct);   // past the message's slide in
        await walk.ScreenAsync("page-busy", window, Close);
        messages.Dispose();
        page.Messages = null;
        page.ActivityText = "";

        await walk.ScreenAsync("page-one", window, narrow => Open(narrow, RightPaneTab.Info));
        await SelectAsync(1, 2, 3);
        await walk.ScreenAsync("page-several", window, narrow => Open(narrow, RightPaneTab.Info));
        await SelectAsync();
        await walk.ScreenAsync("page-nothing", window, narrow => Open(narrow, RightPaneTab.Info));
        page.RightPane.ShowInfo();

        Resize(window, 1440, 900);
        f.Tree.Open(f.Row(Russian[0].To));
        f.Tree.Toggle(f.Row(Russian[0].To));
        foreach (var name in (string[])["Хиросигэ", "Пятьдесят три станции дороги Токайдо", "Станция Сёно, ливень в бамбуковой роще", "Оттиски разных лет"])
        {
            await f.UntilAsync(() => f.Tree.Rows.Any(r => r.Name == name), name);
            f.Tree.Toggle(f.Row(name));
        }

        await f.UntilAsync(() => page.Title.IsFolder && grid.Items.Count > 0, "the folder");
        await TilesAsync();
        await walk.ScreenAsync("page-folder", window, Close);
        const string deepest = "Самые поздние оттиски с потёртостями";
        await f.UntilAsync(() => f.Tree.Rows.Any(r => r.Name == deepest), "the deepest folder");
        f.Tree.Open(f.Row(deepest));
        await f.UntilAsync(() => page.Title.Title == deepest && grid.Items.Count == 2, "the deepest folder's files");
        await TilesAsync();
        await walk.ScreenAsync("page-folder-deep", window, Close);

        var smart = page.SmartFolders!;
        smart.Open(smart.Rows.First());
        await f.UntilAsync(() => f.Search.Text == "night", "the smart folder");
        f.Search.Text = "night meta:woodblock_print";
        f.Search.SubmitNow();
        await f.UntilAsync(() => page.Title.Buttons.Update, "Update");
        await TilesAsync();
        await walk.ScreenAsync("page-smart-changed", window, Close);

        page.SelectedView = page.NavItems[0];
        f.Search.Text = "tigerr size:x flowr qqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqqq -rain ";
        f.Search.SubmitNow();
        await f.UntilAsync(() => f.Search.HasFeedback, "the warnings");
        await walk.ScreenAsync("page-search-warning", window, Close);
        f.Search.Text = "nothingissimilartothis";
        f.Search.SubmitNow();
        await f.UntilAsync(() => page.IsEmpty, "no match");
        await walk.ScreenAsync("empty-search", window, Close);
        f.Search.Text = "";
        f.Search.SubmitNow();

        await f.Host.Trash.TrashAsync(ids[5]);
        await f.Host.Trash.TrashAsync(ids[6]);
        page.SelectedView = page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => grid.IsTrashView && grid.Items.Count == 2, "the Trash");
        await SelectAsync(0);
        await TilesAsync();
        await walk.ScreenAsync("page-trash", window, Close);

        page.SelectedView = page.NavItems.Single(n => n.Key == "tags");
        var tags = page.TagsPage!;
        async Task TagsReadAsync()
        {
            await f.UntilAsync(() => tags.Idle.IsCompleted && tags.GroupList.Idle.IsCompleted && tags.Rows.Count > 0, "the tags page");
        }

        await f.Host.Tags.AddGroupAsync("студия", "teal", false, Ct);
        var long_ = (await f.Host.Suggest.FindAsync("character", "очень_длинное_имя_персонажа_которое_не_помещается_ни_в_одну_строку_панели", Ct))!.Id;
        var tiger = (await f.Host.Suggest.FindAsync("", "tiger", Ct))!.Id;
        await f.Host.Tags.AddParentAsync(tiger, long_, Ct);
        await f.Host.Tags.AddSynonymAsync(await f.Host.Tags.EnsureTagAsync(TagFixture.Tag("тигрица"), Ct), tiger, Ct);
        await TagsReadAsync();
        await walk.ScreenAsync("tags", window, Close);
        var at = -1;
        for (var i = 0; i < tags.Rows.Count && at < 0; i++)
        {
            var row = tags.Rows[i];
            await f.UntilAsync(() => row.IsLoaded, "a row");
            if (row.Name == "tiger") at = i;
        }

        tags.Selection.Select(at);
        await TagsReadAsync();
        await walk.ScreenAsync("tags-chosen", window, Close);
        tags.GroupList.Edit(tags.GroupList.Groups.Single(g => g.ColorKey == "teal" && g.Display == "студия"));
        await walk.ScreenAsync("tags-group", window, Close);
        tags.GroupList.Close();

        page.SelectedView = page.NavItems[0];
        await f.UntilAsync(() => !page.IsTagsView && grid.Items.Count > 0, "the files");
        await SelectAsync(0);
        Resize(window, 1440, 900);
        page.RightPane.Open(RightPaneTab.Jobs);
        var release = await JobsSnapshotTests.FillAsync(f);
        await walk.ScreenAsync("jobs", window, narrow => Open(narrow, RightPaneTab.Jobs));
        await release();
        page.RightPane.Open(RightPaneTab.Review);
        await ReviewSnapshotTests.FillAsync(f);
        await walk.ScreenAsync("review", window, narrow => Open(narrow, RightPaneTab.Review));
    }

    // A library of its own: the check's damaged file has to be imported, not held as a look-alike of another.
    private static async Task CheckAsync(Walk walk)
    {
        await using var f = await OpenLibraryAsync();
        var page = f.Page;
        page.RightPane.Open(RightPaneTab.Check);
        await CheckSnapshotTests.FillAsync(f);
        await walk.ScreenAsync("check", f.Window, narrow =>
        {
            if (narrow) page.RightPane.Open(RightPaneTab.Check);
            return Task.CompletedTask;
        });
    }

    private static async Task EmptyAsync(Walk walk, string screen)
    {
        await using var f = await FolderFixture.OpenAsync(screen == "empty-inbox" ? 3 : 0, width: 1440, height: 900);
        if (screen == "empty-inbox")
        {
            await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE files SET status = 'archived'";
                return cmd.ExecuteNonQuery();
            }, Ct);
            f.Search.Refresh();
        }
        else
        {
            f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "all");
        }

        await f.UntilAsync(() => f.Page.IsEmpty && f.Page.Places.All(p => p.Count is not null), "the empty page");
        await walk.ScreenAsync(screen, f.Window);
    }

    // ---- start, opening, settings, the tool windows and the dialogs

    private static async Task StartAsync(Walk walk)
    {
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        var window = new MainWindow { DataContext = shell };
        try
        {
            window.Show();
            await walk.ScreenAsync("start", window);
            var start = (StartPageViewModel)shell.CurrentPage!;
            start.ShowFailure(OpenFailure.Unreadable, "database disk image is malformed");
            start.OfferRestore(() => Task.CompletedTask, older: true);
            shell.ToastHost.Show(new ToastMessage("Restored the backup of 21 December.", []));
            await Task.Delay(300, Ct);   // past the message's slide in
            await walk.ScreenAsync("start-damaged", window);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task OpeningAsync(Walk walk)
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform());
        var window = new MainWindow { DataContext = shell };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        shell.OpenForTests = async (_, progress, ct) =>
        {
            progress.Report(OpenStage.Repairing);
            await gate.Task.WaitAsync(ct);
            throw new OperationCanceledException(ct);
        };
        var wait = OpeningPage.Wait;
        OpeningPage.Wait = (_, _) => Task.CompletedTask;   // the column shows at once
        try
        {
            window.Show();
            var open = shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
            await walk.ScreenAsync("opening", window);
            gate.TrySetResult();
            await open;
        }
        finally
        {
            OpeningPage.Wait = wait;
            window.Close();
        }
    }

    private static async Task SettingsAsync(Walk walk)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var window = new SettingsWindow { DataContext = vm };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var sections = window.GetVisualDescendants().OfType<ListBox>().Single(l => l.Name == "SectionList");
            var names = new[] { "appearance", "library", "import", "grid" };
            for (var i = 0; i < names.Length; i++)
            {
                sections.SelectedIndex = i;
                await walk.ScreenAsync("settings-" + names[i], window);
            }
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task CompareAsync(Walk walk)
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        vm.Selection.Select(0);
        vm.PeekCommand.Execute(null);
        await peek!.Loaded;
        var window = new ReviewPeekWindow { DataContext = peek };
        window.Show();
        try
        {
            await walk.ScreenAsync("compare", window);
        }
        finally
        {
            window.Close();
        }
    }

    private static async Task ThumbnailAsync(Walk walk)
    {
        await using var f = await CheckFixture.CreateAsync();
        var path = Path.Combine(f.Tmp, "in", "rgb.gif");
        await File.WriteAllBytesAsync(path, MakeThumbnailViewModelTests.Gif(), Ct);
        var outcome = await f.Host.Pipeline.ImportAsync(new ImportRequest(path, "rgb.gif", false), Ct);
        var vm = new MakeThumbnailViewModel(f.Host, f.Ui with { Dispatcher = AvaloniaUiDispatcher.Instance }, outcome.FileId!.Value);
        var window = new MakeThumbnailWindow { DataContext = vm };
        window.Show();
        try
        {
            await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.Preview is not null; }, "the preview");
            vm.Position = 1;
            await SearchTestSupport.UntilAsync(() => { Dispatcher.UIThread.RunJobs(); return vm.UseCommand.CanExecute(null); }, "the second frame");
            await walk.ScreenAsync("make-thumbnail", window);
        }
        finally
        {
            window.Close();
            await vm.CloseAsync();
        }
    }

    private static async Task DialogAsync(Walk walk, string name)
    {
        await using var subject = await DialogLookTests.CreateAsync(name);
        var owner = new MainWindow { DataContext = UiTestHarness.DemoShell(0), Width = 900, Height = 560 };
        owner.Show();
        try
        {
            _ = subject.Dialog.ShowDialog(owner);
            await walk.ScreenAsync("dialog-" + name, subject.Dialog, resizes: false);
        }
        finally
        {
            owner.Close();
        }
    }
}
