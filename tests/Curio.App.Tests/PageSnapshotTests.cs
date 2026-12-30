using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Hashing;
using Curio.Core.Search;
using Curio.Core.Tags;
using Curio.Core.Thumbs;
using Curio.Data.Folders;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The library page as a person would see it, over a library like the design board's.</summary>
public class PageSnapshotTests
{
    internal sealed record Picture(string Asset, string Name, int Width, int Height, long Size, string Mime, int Day,
        string Tags, FileRating? Rating, string Folder, bool Inbox = true);

    // Newest first; the second one is the one selected.
    internal static readonly Picture[] Library =
    [
        new("rain", "tokaido_46_shono.jpg", 11966, 7990, 14_365_000, "image/jpeg", 22, "artist:utagawa hiroshige, rain, umbrella, tree, meta:woodblock print, meta:highres", null, "Japanese prints"),
        new("tiger", "rousseau_tiger_buffalo.png", 12503, 11202, 43_200_000, "image/png", 21, "artist:henri rousseau, jungle, tiger, animal focus, plant, meta:oil painting, meta:highres", FileRating.Sensitive, "Paintings"),
        new("fuji", "hokusai_red_fuji.jpg", 7800, 5400, 9_100_000, "image/jpeg", 21, "artist:katsushika hokusai, mountain, cloud, meta:woodblock print", null, "Japanese prints"),
        new("coral", "sandys_coral_necklace.jpg", 3753, 5333, 6_400_000, "image/jpeg", 21, "artist:frederick sandys, portrait, necklace, profile, meta:chalk drawing", null, "Paintings"),
        new("flowers", "bosschaert_flowers.jpg", 3987, 4764, 5_900_000, "image/jpeg", 20, "artist:ambrosius bosschaert, flower, vase, tulip, meta:oil painting", null, "Botanical"),
        new("fox", "dancing_fox.gif", 614, 1178, 2_300_000, "image/gif", 20, "artist:ohara koson, fox, animal focus, meta:woodblock print", null, "Japanese prints"),
        new("turner", "turner_burning_1834.jpg", 15155, 11254, 23_900_000, "image/jpeg", 20, "artist:j. m. w. turner, fire, river, night, meta:oil painting", null, "Paintings"),
        new("helmet", "helmet_turntable.mp4", 3906, 5000, 92_700_000, "video/mp4", 20, "armor, helmet, still life, meta:reference", null, "Reference"),
        new("crow", "kyosai_crow_moon.jpg", 7709, 5549, 8_300_000, "image/jpeg", 20, "artist:kawanabe kyosai, bird, moon, night, meta:woodblock print", null, "Japanese prints"),
        new("takigawa", "utamaro_takigawa.jpg", 5129, 7436, 6_900_000, "image/jpeg", 19, "artist:kitagawa utamaro, portrait, profile, meta:woodblock print", null, "Japanese prints"),
        new("planes", "van_gogh_plane_trees.jpg", 14395, 11486, 31_600_000, "image/jpeg", 19, "artist:vincent van gogh, tree, street, meta:oil painting", null, "Paintings"),
        new("passion", "temple_of_flora_passion.jpg", 4247, 5684, 5_600_000, "image/jpeg", 19, "artist:robert john thornton, flower, plant, meta:engraving", null, "Botanical"),
        new("heade", "heade_point_judith.jpg", 5721, 3183, 3_600_000, "image/jpeg", 18, "artist:martin johnson heade, sea, night, moon, meta:oil painting", null, "Paintings"),
        new("redon", "redon_vase.jpg", 4190, 5699, 6_200_000, "image/jpeg", 18, "artist:odilon redon, flower, vase, meta:pastel", null, "Botanical"),
        new("shower", "hiroshige_sudden_shower.jpg", 8000, 6000, 10_200_000, "image/jpeg", 18, "artist:utagawa hiroshige, rain, bridge, meta:woodblock print", null, "Japanese prints"),
        new("peaches", "pomona_33_peaches.jpg", 6151, 8081, 9_200_000, "image/jpeg", 17, "artist:george brookshaw, fruit, plant, meta:engraving", null, "Botanical"),
        new("flirt", "utamaro_flirtatious.jpg", 8042, 12022, 10_700_000, "image/jpeg", 17, "artist:kitagawa utamaro, portrait, hair ornament, meta:woodblock print", null, "Japanese prints"),
        new("nocturne", "whistler_nocturne.jpg", 5570, 3722, 3_100_000, "image/jpeg", 16, "artist:james whistler, river, boat, night, meta:lithograph", null, "Reference"),
        new("denis", "denis_moonrise.jpg", 6749, 7693, 10_100_000, "image/jpeg", 16, "artist:maurice denis, moon, garden, night, meta:oil painting", null, "Paintings"),
        new("court", "burne_jones_garden_court.jpg", 2048, 1094, 1_200_000, "image/jpeg", 15, "artist:edward burne-jones, garden, meta:watercolor", null, "Paintings"),
        new("cliff", "richards_cormorant_cliff.jpg", 5000, 3098, 4_000_000, "image/jpeg", 15, "artist:william trost richards, sea, rock, cloud, meta:watercolor", null, "Paintings", false),
        new("tulip", "morris_tulip_1875.png", 12997, 10345, 60_800_000, "image/png", 14, "artist:william morris, flower, tulip, pattern, meta:highres", null, "Botanical", false),
        new("futami", "kuniyoshi_futamigaura.jpg", 12649, 6352, 12_100_000, "image/jpeg", 14, "artist:utagawa kuniyoshi, sea, umbrella, meta:woodblock print", null, "Japanese prints", false),
        new("gachet", "van_gogh_gachet.jpg", 4096, 5248, 4_600_000, "image/jpeg", 13, "artist:vincent van gogh, portrait, meta:etching", null, "Reference", false),
        new("linbu", "boating_moonlight.jpg", 4512, 5149, 6_300_000, "image/jpeg", 13, "boat, moon, tree, night, meta:ink painting", null, "Paintings", false),
    ];

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, false, "mda-page-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, false, "mda-page-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, true, "mda-page-several-dark")]
    [InlineData(ThemeMode.Light, 900, 560, false, "mda-page-900-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, false, "sp-page", "silver-palace", 3)]
    [InlineData(ThemeMode.Dark, 1440, 900, true, "sp-page-several", "silver-palace")]
    [InlineData(ThemeMode.Dark, 900, 560, false, "sp-page-900", "silver-palace", 3)]
    [InlineData(ThemeMode.Dark, 1200, 760, false, "sp-page-1200", "silver-palace", 0)]
    [InlineData(ThemeMode.Dark, 1440, 900, false, "ef-dark-page", "endfield", 5)]
    [InlineData(ThemeMode.Light, 1440, 900, false, "ef-light-page", "endfield", 5)]
    [InlineData(ThemeMode.Dark, 1440, 900, true, "ef-dark-several", "endfield")]
    [InlineData(ThemeMode.Light, 1440, 900, true, "ef-light-several", "endfield")]
    [InlineData(ThemeMode.Dark, 900, 560, false, "ef-dark-900", "endfield", 5)]
    [InlineData(ThemeMode.Light, 900, 560, false, "ef-light-900", "endfield", 5)]
    public async Task The_whole_page(ThemeMode mode, int width, int height, bool several, string name,
        string key = "curio", int selected = 1)
    {
        var ct = TestContext.Current.CancellationToken;
        App.Themes.Apply(key, mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(Library.Length, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;   // the mode is the theme service's, as in the app
            var ids = await FillAsync(f);
            var page = f.Page;

            await f.UntilAsync(() => page.Grid!.Items.Count == 20 && page.Grid.Items.IdAt(1) == ids[1], "the Inbox");
            page.Grid!.Selection.Source = page.Grid.Items;
            TagChipsTests.Pump(f);
            page.Grid.Selection.Select(selected);
            if (several)
            {
                page.Grid.Selection.Select(2);
                page.Grid.Selection.Select(3);
                page.Grid.Selection.Select(6);
            }

            if (width < 1040) page.RightPane.Open(RightPaneTab.Info);
            await f.UntilAsync(() => page.Tags!.HasFiles && page.Tags.Idle.IsCompleted && page.Tags.Groups.Count > 0, "the tags");
            await f.UntilAsync(() => several ? page.Preview!.Stack.Count == 3 && page.Inspector!.HasTotal
                : page.Preview!.Picture is { PixelSize.Width: > 256 } && page.Inspector!.HasFile, "the preview");
            await f.UntilAsync(() => f.Tree.Rows.Count == 4 && f.Tree.Rows.All(r => r.Cover is not null)
                && page.SmartFolders!.Rows.Count == 2 && page.SmartFolders.Rows.All(r => r is { Cover: not null, Count: not null }),
                "the folders' covers");
            if (width >= 1040) await f.UntilAsync(() => page.Places.All(p => p.Count is not null), "the counts");
            for (var i = 0; i < 20; i++)
            {
                TagChipsTests.Pump(f);
                await Task.Delay(25, ct);   // the tiles' pictures
            }

            var frame = Snapshots.Capture(f.Window, name);
            Assert.True(Snapshots.DistinctColors(frame) >= 16);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "td-trash-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "td-trash-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "td-trash-narrow")]   // the smallest window
    public async Task The_Trash(ThemeMode mode, int width, int height, string name)
    {
        var ct = TestContext.Current.CancellationToken;
        App.Themes.Apply("curio", mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(Library.Length, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            var ids = await FillAsync(f);
            var page = f.Page;
            await f.UntilAsync(() => page.Grid!.Items.Count == 20 && page.Grid.Items.IdAt(1) == ids[1], "the Inbox");
            foreach (var id in ids.Take(9)) await f.Host.Trash.TrashAsync(id);
            page.SelectedView = page.NavItems.Single(n => n.Key == "trash");
            await f.UntilAsync(() => page.Grid!.IsTrashView && page.Grid.Items.Count == 9, "the Trash");
            page.Grid!.Selection.Source = page.Grid.Items;
            TagChipsTests.Pump(f);
            page.Grid.Selection.Select(1);
            if (width >= 1040) await f.UntilAsync(() => page.Places.All(p => p.Count is not null), "the counts");
            for (var i = 0; i < 20; i++)
            {
                TagChipsTests.Pump(f);
                await Task.Delay(25, ct);   // the tiles' pictures
            }

            var frame = Snapshots.Capture(f.Window, name);
            Assert.True(Snapshots.DistinctColors(frame) >= 16);
            var row = f.Named<TitleRow>("TitleRow");
            foreach (var button in new[] { "RestoreButton", "DeleteForeverButton", "EmptyTrashButton", "SortButton" })
            {
                var shown = f.Named<Button>(button);
                var at = new Rect(shown.TranslatePoint(default, row)!.Value, shown.Bounds.Size);
                Assert.True(shown.IsEffectivelyVisible && new Rect(row.Bounds.Size).Contains(at), $"{button} at {at} in {row.Bounds.Size}");
                Assert.True(shown.Bounds.Width >= shown.DesiredSize.Width - 0.5, $"{button} is cut");
            }
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // ---- readability on what is really behind the text

    private static readonly string[] Screens =
        ["page", "page-many-folders", "page-many-folders-keys", "page-few-files", "page-several", "page-nothing", "page-900",
         "jobs", "review", "check", "tags", "trash-empty", "settings"];

    public static TheoryData<string, bool, string> ReadScreens()
    {
        var data = new TheoryData<string, bool, string>();
        foreach (var theme in ThemeList.All)
        {
            foreach (var screen in Screens)
            {
                data.Add(theme.Key, true, screen);
                if (theme.HasLight) data.Add(theme.Key, false, screen);
            }
        }

        return data;
    }

    [AvaloniaTheory]
    [MemberData(nameof(ReadScreens))]
    public async Task Text_is_readable_on_what_is_behind_it(string key, bool dark, string screen)
    {
        App.Themes.Apply(key, dark ? ThemeMode.Dark : ThemeMode.Light);
        try
        {
            var name = $"contrast-{key}-{(dark ? "dark" : "light")}-{screen}";
            if (screen == "settings") await SettingsReadableAsync(name);
            else await PageReadableAsync(screen, name, key switch
            {
                "silver-palace" => "sp-" + PictureName(screen),
                "endfield" => $"ef-{(dark ? "dark" : "light")}-{PictureName(screen)}",
                _ => null,
            });
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    // A game theme's screens, to be looked at.
    private static string PictureName(string screen) => screen switch
    {
        "page" => "message-banners",
        "jobs" or "review" or "check" => "panel-" + screen,
        _ => screen,
    };

    private static void Readable(Window window, string name)
    {
        var found = LookChecks.Contrast(window, name);
        Assert.True(found.Count == 0, string.Join(Environment.NewLine, found));
    }

    private static async Task SettingsReadableAsync(string name)
    {
        await using var f = await SettingsFixture.CreateAsync();
        var vm = await f.OpenAsync();
        var owner = new Window { Width = 1440, Height = 900 };
        owner.Show();
        var window = new SettingsWindow { DataContext = vm };
        try
        {
            _ = window.ShowDialog(owner);
            window.RequestedThemeVariant = ThemeVariant.Default;
            await WholeLook.SettleAsync(window);
            Readable(window, name);
        }
        finally
        {
            window.Close();
            owner.Close();
        }
    }

    private static async Task PageReadableAsync(string screen, string name, string? picture)
    {
        var ct = TestContext.Current.CancellationToken;
        var whole = screen is "page" or "page-several" or "page-nothing" or "page-900" or "page-many-folders"
            or "page-many-folders-keys";
        var (width, height) = screen == "page-900" ? (900, 560) : (1440, 900);
        await using var f = await FolderFixture.OpenAsync(whole ? Library.Length : 3, width: width, height: height);
        var window = f.Window;
        window.RequestedThemeVariant = ThemeVariant.Default;
        var page = f.Page;
        var grid = page.Grid!;
        if (whole) await FillAsync(f);
        else await RightSideTests.PutPicturesAsync(f, f.Files, ["coral", "fuji", "crow"]);
        await f.UntilAsync(() => grid.Items.Count > 0, "the files");
        using var messages = new ToastHostViewModel(AvaloniaUiDispatcher.Instance, (_, c) => Task.Delay(Timeout.InfiniteTimeSpan, c));
        Func<ValueTask>? release = null;

        async Task SelectAsync(params int[] at)
        {
            grid.Selection.Source = grid.Items;
            TagChipsTests.Pump(f);
            foreach (var i in at) grid.Selection.Select(i);
            page.ShowSelection();
            await f.UntilAsync(() => page.Tags!.Idle.IsCompleted, "the tags");
            if (at.Length == 1) await f.UntilAsync(() => page.Preview!.Picture is not null && page.Inspector!.HasFile, "the preview");
            if (at.Length > 1) await f.UntilAsync(() => page.Preview!.Stack.Count == 3, "the stack");
        }

        switch (screen)
        {
            case "page":
                await SelectAsync(3);
                page.Messages = messages;
                messages.Show(new ToastMessage("Archived 1 file.", [new ToastAction("Undo", () => Task.CompletedTask)]));
                page.ActivityText = "Importing 120 of 3,000 files…";
                page.Banners = [.. Banners()];
                await Task.Delay(300, ct);   // past the message's slide in
                break;
            case "page-several":
                await SelectAsync(1, 2, 3);
                break;
            case "page-nothing":
                await SelectAsync();
                break;
            case "page-900":
                page.RightPane.Open(RightPaneTab.Info);   // a closed right side reads no picture
                await SelectAsync(3);
                break;
            case "page-few-files":
                await SelectAsync(0);
                break;
            case "page-many-folders" or "page-many-folders-keys":
                for (var i = 1; i <= 56; i++) await f.FolderAsync($"Folder {i:00}");
                await f.UntilAsync(() => f.Tree.Rows.Count == 60, "the folders");
                await SelectAsync(3);
                // The folders reach the sidebar's end: without the keys, and with them over it.
                if (screen == "page-many-folders") page.Layout = page.Layout with { SidebarKeys = false };
                await WholeLook.SettleAsync(window);
                var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == "SidebarScroll");
                scroll.Offset = new Vector(0, screen == "page-many-folders" ? scroll.Extent.Height : 30 * 42);
                break;
            case "tags":
                await SelectAsync(0);
                page.SelectedView = page.NavItems.Single(n => n.Key == "tags");
                await f.Host.Tags.AddAsync([.. f.Files], [TagFixture.Tag("landscape")], null, ct);
                page.TagsPage!.Reload();
                await f.UntilAsync(() => page.TagsPage.Idle.IsCompleted && page.TagsPage.Rows.Count > 0, "the tags page");
                break;
            case "trash-empty":
                page.SelectedView = page.NavItems.Single(n => n.Key == "trash");
                await f.UntilAsync(() => page.IsEmpty && grid.IsTrashView, "the empty Trash");
                break;
            case "jobs":
                page.RightPane.Open(RightPaneTab.Jobs);
                release = await JobsSnapshotTests.FillAsync(f);
                break;
            case "review":
                page.RightPane.Open(RightPaneTab.Review);
                await ReviewSnapshotTests.FillAsync(f);
                break;
            case "check":
                page.RightPane.Open(RightPaneTab.Check);
                await CheckSnapshotTests.FillAsync(f);
                break;
        }

        for (var i = 0; i < 16; i++)
        {
            await WholeLook.SettleAsync(window);   // the tiles' and covers' pictures
        }

        if (picture is not null) Snapshots.Capture(window, picture).Dispose();
        Readable(window, name);
        page.Messages = null;
        if (release is not null) await release();
    }

    // The count beside Check is read on a worker and can arrive at any time: it moves the tools to its left. Here it
    // arrives while the check looks at the page, as under load.
    [AvaloniaTheory]
    [MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task A_late_count_does_not_put_words_beside_their_picture(string key)
    {
        App.Themes.Apply(key, ThemeMode.Dark);
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            var check = f.Page.CheckPanel!;
            await check.RefreshAsync();
            await WholeLook.SettleAsync(f.Window);
            Assert.Equal(0, check.Count);

            Dispatcher.UIThread.Post(() =>
                typeof(LibraryCheckViewModel).GetProperty(nameof(LibraryCheckViewModel.Count))!.SetValue(check, 12));

            Readable(f.Window, $"contrast-{key}-late-count");
            Assert.Equal(12, check.Count);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    private static List<BannerViewModel> Banners() =>
    [
        new BannerViewModel("The library folder is inside a folder that is synced to the cloud.", [], true, BannerTone.Warning),
        new BannerViewModel("The disk is almost full. Free up space before you import more files.",
            [new BannerAction(Strings.ReviewRestore, () => Task.CompletedTask)], true, BannerTone.Error),
        new BannerViewModel("The backup from 21 December was restored.", [], true, BannerTone.Info),
    ];

    // ---- letters and the sidebar's end

    [AvaloniaTheory]
    [MemberData(nameof(PackData.Keys), MemberType = typeof(PackData))]
    public async Task A_title_in_any_script_has_its_letters(string key)
    {
        App.Themes.Apply(key, ThemeMode.Dark);
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
            foreach (var folder in (string[])["Ελληνικά", "Отпуск", "日本の版画"])
            {
                // Curio ships no Japanese font: those letters come from the system. GitHub's Linux machine has none.
                if (folder[0] == '日' && !FontManager.Current.TryMatchCharacter('日', FontStyle.Normal, FontWeight.Normal,
                        FontStretch.Normal, null, null, out _)) continue;
                await f.FolderAsync(folder);
                await f.UntilAsync(() => f.Tree.Rows.Any(r => r.Name == folder), folder);
                f.Tree.Open(f.Row(folder));
                await f.UntilAsync(() => f.Page.Title.Title == folder, "the folder's page");
                await WholeLook.SettleAsync(f.Window);
                var texts = f.Window.GetVisualDescendants().OfType<TextBlock>()
                    .Where(t => t.IsEffectivelyVisible && t.Text == folder).ToList();
                Assert.Contains(texts, t => t.Name == "TitleText");
                Assert.Contains(texts, t => t.Name == "RowName");
                foreach (var text in texts)
                {
                    var runs = text.TextLayout.TextLines.SelectMany(l => l.TextRuns).OfType<ShapedTextRun>().ToList();
                    Assert.NotEmpty(runs);
                    Assert.All(runs.SelectMany(r => r.GlyphRun.GlyphInfos), g => Assert.NotEqual(0, g.GlyphIndex));
                }
            }
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    [AvaloniaFact]
    public async Task The_sidebar_ends_dark_without_its_keys()
    {
        App.Themes.Apply("silver-palace", ThemeMode.System);
        try
        {
            await using var f = await FolderFixture.OpenAsync(3, width: 1440, height: 900);
            await WholeLook.SettleAsync(f.Window);

            // The sidebar's lower left corner, beside the keys' plate.
            Color Corner(string name)
            {
                using var frame = Snapshots.Capture(f.Window, name);
                var pixel = Snapshots.PixelAt(frame, 3, frame.PixelSize.Height - 3);
                using var locked = frame.Lock();
                var red = locked.Format == Avalonia.Platform.PixelFormat.Rgba8888 ? 0 : 16;
                return Color.FromRgb((byte)(pixel >> red), (byte)(pixel >> 8), (byte)(pixel >> (16 - red)));
            }

            // The painted ground, under the sidebar's veil.
            var horizon = Corner("sp-sidebar-keys");
            Assert.True(horizon.R > 0x60 && horizon.B > 0x60, $"with the keys: {horizon}");

            f.Page.Layout = f.Page.Layout with { SidebarKeys = false };
            await WholeLook.SettleAsync(f.Window);
            var dark = Corner("sp-sidebar-no-keys");
            Assert.True(dark.R < 0x28 && dark.B < 0x70, $"without them: {dark}");
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }

    internal static async Task<long[]> FillAsync(FolderFixture f)
    {
        var ct = TestContext.Current.CancellationToken;
        // The fixture's files by age: the first of the list is the newest.
        var ids = f.Files.Reverse().ToArray();
        for (var i = 0; i < Library.Length; i++)
        {
            var picture = Library[i];
            var at = new DateTimeOffset(2026, 12, picture.Day, 18, 40 - i, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
            var video = picture.Mime == "video/mp4";
            await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
            {
                using var cmd = c.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE files SET width = $w, height = $h, size = $size, mime = $mime, ext = $ext, imported_at = $at,
                        modified_at = $at, status = $status, duration_ms = $duration, frame_count = $frames WHERE id = $id;
                    INSERT INTO file_names(file_id, name, source, first_seen) VALUES ($id, $name, 'import', $at);
                    """;
                cmd.Parameters.AddWithValue("$w", picture.Width);
                cmd.Parameters.AddWithValue("$h", picture.Height);
                cmd.Parameters.AddWithValue("$size", picture.Size);
                cmd.Parameters.AddWithValue("$mime", picture.Mime);
                cmd.Parameters.AddWithValue("$ext", Path.GetExtension(picture.Name)[1..]);
                cmd.Parameters.AddWithValue("$at", at);
                cmd.Parameters.AddWithValue("$status", picture.Inbox ? "inbox" : "archived");
                cmd.Parameters.AddWithValue("$duration", video ? 42_000 : DBNull.Value);
                cmd.Parameters.AddWithValue("$frames", picture.Mime == "image/gif" ? 36 : 1);
                cmd.Parameters.AddWithValue("$id", ids[i]);
                cmd.Parameters.AddWithValue("$name", picture.Name);
                return cmd.ExecuteNonQuery();
            });
        }

        // Where the app would have put each file's bytes: the extension changed with its type.
        var stored = new List<(Hash256 Sha, string Ext, string Status)>();
        using (var c = f.Host.Session.Db.OpenReader())
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "SELECT sha256, ext, status FROM files";
            using var r = cmd.ExecuteReader();
            while (r.Read()) stored.Add((Hash256.FromBytes((byte[])r.GetValue(0)), r.GetString(1), r.GetString(2)));
        }

        foreach (var file in stored)
        {
            var path = f.Host.Session.Layout.StoredPath(file.Sha, file.Ext);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, [], ct);
        }

        await RightSideTests.PutPicturesAsync(f, ids, [.. Library.Select(p => p.Asset)]);

        foreach (var (picture, id) in Library.Zip(ids))
        {
            await f.Host.Tags.AddAsync([id], TagList.Parse(picture.Tags.Replace(", ", "\n", StringComparison.Ordinal), f.Host.Tags.Groups)!, null, ct);
            if (picture.Rating is { } rating) await f.Host.Tags.SetRatingAsync([id], rating, null, ct);
        }

        foreach (var folder in (string[])["Japanese prints", "Paintings", "Botanical", "Reference"])
        {
            var made = await f.FolderAsync(folder);
            await f.PutAsync(made, [.. ids.Where((_, i) => Library[i].Folder == folder)]);
        }

        await f.Host.Folders.SaveSmartAsync("Night scenes", new SmartSearch("night", LibraryView.All, SortOrder.Default), ct);
        await f.Host.Folders.SaveSmartAsync("By the sea", new SmartSearch("sea", LibraryView.All, SortOrder.Default), ct);
        f.Search.Refresh();
        return ids;
    }
}
