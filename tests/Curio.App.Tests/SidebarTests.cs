using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Search;
using Curio.Core.Thumbs;
using Curio.Data.Folders;
using Enums = NetVips.Enums;

namespace Curio.App.Tests;

/// <summary>The sidebar: folders and smart folders with their covers and numbers, and the keys under them.</summary>
public class SidebarTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Settle(FolderFixture f)
    {
        Dispatcher.UIThread.RunJobs();
        f.Window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    // A sky over a ground, in other colours for each file, so that a snapshot shows covers.
    private static EncodedThumb Painted(int file)
    {
        double[][] skies = [[120, 160, 190], [200, 120, 60], [60, 90, 70], [210, 190, 160]];
        using var sky = NetVips.Image.Black(96, 40, bands: 3) + skies[file % skies.Length];
        using var ground = NetVips.Image.Black(96, 32, bands: 3) + skies[(file + 1) % skies.Length];
        using var both = sky.Join(ground, Enums.Direction.Vertical);
        using var bytes = both.Cast(Enums.BandFormat.Uchar);
        return new EncodedThumb(bytes.WebpsaveBuffer(), 96, 72);
    }

    private static EncodedThumb Thumb(int width = 32, int height = 24) => new(FakeTileSource.Webp(width, height), width, height);

    /// <summary>Covers come from here, not from the (empty) files of the fixture.</summary>
    private static List<long> Covers(FolderFixture f, Func<long, EncodedThumb?>? thumb = null)
    {
        var read = new List<long>();
        f.Page.Covers!.Loader.Read = (id, _) =>
        {
            lock (read) read.Add(id);
            return Task.FromResult(thumb is null ? Thumb() : thumb(id));
        };
        return read;
    }

    private static SidebarRow RowView(FolderFixture f, string name) => f.Window.GetVisualDescendants().OfType<SidebarRow>()
        .Single(r => r.IsEffectivelyVisible && r.DataContext is SidebarRowViewModel row && row.Name == name);

    private static string Count(SidebarRow row) =>
        row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RowCount").Text ?? "";

    private static FolderIcon Icon(SidebarRow row) => row.GetVisualDescendants().OfType<FolderIcon>().Single();

    private static async Task<long> SmartAsync(FolderFixture f, string name, string text)
    {
        var change = await f.Host.Folders.SaveSmartAsync(name, new SmartSearch(text, LibraryView.All, SortOrder.Default), Ct);
        await f.UntilAsync(() => f.Page.SmartFolders!.Rows.Any(r => r.Name == name));
        return change.Folder!.Value;
    }

    [AvaloniaFact]
    public async Task A_row_shows_its_number_and_cover()
    {
        await using var f = await FolderFixture.OpenAsync(3);
        var read = Covers(f);
        var art = await f.FolderAsync("Art");
        await f.PutAsync(art, f.Files[0], f.Files[1]);
        await SmartAsync(f, "Wide", "width:>1");
        await f.UntilAsync(() => f.Tree.Rows.Single().Cover is not null
            && f.Page.SmartFolders!.Rows.Single() is { Count: 3, Cover: not null }, "covers");
        Settle(f);

        var row = RowView(f, "Art");
        Assert.Equal("2", Count(row));
        Assert.NotNull(Icon(row).Cover);
        Assert.False(Icon(row).IsSmart);
        Assert.Equal("Art, 2", AutomationProperties.GetName(f.Container("Art")));
        var smart = RowView(f, "Wide");
        Assert.Equal("3", Count(smart));
        Assert.True(Icon(smart).IsSmart);
        Assert.NotNull(Icon(smart).Cover);
        Assert.Contains(f.Page.Counts!.Current!.Covers[art], read);
    }

    [AvaloniaFact]
    public async Task A_folder_without_pictures_shows_the_empty_folder()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        var read = Covers(f, _ => null);
        await f.FolderAsync("Empty");
        var sound = await f.FolderAsync("Sound");
        await f.PutAsync(sound, f.Files[0]);
        await f.UntilAsync(() => f.Row("Sound").Count == 1 && read.Count > 0, "numbers");
        for (var i = 0; i < 5; i++)
        {
            Settle(f);
            await Task.Delay(20, Ct);
        }

        Assert.Equal("0", Count(RowView(f, "Empty")));
        Assert.Null(Icon(RowView(f, "Empty")).Cover);
        Assert.Null(Icon(RowView(f, "Sound")).Cover);
        Assert.Single(read);   // no endless retry
    }

    private static Task ManyFoldersAsync(FolderFixture f, int count) => f.Host.Session.Db.Writer.RunAsync((c, tx) =>
    {
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM n WHERE i < {count})
            INSERT INTO folders(kind, parent_id, name, name_key, position, created_at)
            SELECT 'manual', NULL, printf('F%04d', i), printf('f%04d', i), i, 0 FROM n;
            INSERT INTO folder_files(folder_id, file_id, position, added_at)
            SELECT id, {f.Files[0]}, 1, 0 FROM folders;
            """;
        return cmd.ExecuteNonQuery();
    });

    [AvaloniaFact]
    public async Task Only_rows_on_screen_ask_for_covers()
    {
        await using var f = await FolderFixture.OpenAsync(1);
        Covers(f);
        await ManyFoldersAsync(f, 300);
        f.Host.Folders.Committed(tree: true, smart: false, []);
        await f.UntilAsync(() => f.Tree.Rows.Count == 300 && f.Tree.Rows[0].Cover is not null, "the first rows");
        await f.Page.Counts!.WhenIdle;
        Settle(f);

        Assert.InRange(f.Tree.Rows.Count(r => r.Cover is not null), 1, 30);
        Assert.InRange(f.Page.Counts.Current!.Covers.Count, 1, 30);

        f.Tree.Reveal(f.Tree.Rows[250].Id);
        await f.UntilAsync(() => f.Tree.Rows[250].Cover is not null, "the revealed row");
        Settle(f);
        Assert.Null(f.Tree.Rows[0].Cover);   // left the screen
        Assert.InRange(f.Tree.Rows.Count(r => r.Cover is not null), 1, 30);
    }

    [AvaloniaFact]
    public async Task A_late_cover_does_not_land_on_another_folder()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        var gates = new Dictionary<long, TaskCompletionSource<EncodedThumb?>>
        {
            [f.Files[0]] = new(TaskCreationOptions.RunContinuationsAsynchronously),
            [f.Files[1]] = new(TaskCreationOptions.RunContinuationsAsynchronously),
        };
        var asked = new List<long>();
        f.Page.Covers!.Loader.Read = (id, _) =>
        {
            lock (asked) asked.Add(id);
            return gates[id].Task;   // whether or not it was given up
        };
        var art = await f.FolderAsync("Art");
        await f.PutAsync(art, f.Files[0]);
        await f.UntilAsync(() => asked.Contains(f.Files[0]), "the first cover asked");

        // The folder shows another file before the first picture has come.
        await f.Host.Folders.RemoveFilesAsync(art, [f.Files[0]], null, Ct);
        await f.PutAsync(art, f.Files[1]);
        await f.UntilAsync(() => asked.Contains(f.Files[1]), "the second cover asked");
        gates[f.Files[1]].SetResult(Thumb(40, 24));
        await f.UntilAsync(() => f.Row("Art").Cover is not null, "the second cover");
        var shown = f.Row("Art").Cover;
        gates[f.Files[0]].SetResult(Thumb(20, 24));
        for (var i = 0; i < 10; i++)
        {
            Settle(f);
            await Task.Delay(10, Ct);
        }

        Assert.Same(shown, f.Row("Art").Cover);
        Assert.Equal(40, f.Row("Art").Cover!.PixelSize.Width);
    }

    private static string[] Keys(Visual root) =>
    [
        .. root.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "Keys").GetVisualDescendants()
            .OfType<TextBlock>().Where(t => t.IsEffectivelyVisible).Select(t => t.Text ?? ""),
    ];

    private static bool KeysShown(Visual root) =>
        root.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Name == "Keys").IsEffectivelyVisible;

    [AvaloniaFact]
    public async Task The_keys_change_in_the_Trash()
    {
        await using var f = await FolderFixture.OpenAsync(2);
        Settle(f);
        Assert.Equal(["T", "Add tag", "A", "Archive", "F", "Add to folder", "Del", "Move to Trash"], Keys(f.Window));

        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "trash");
        await f.UntilAsync(() => f.Page.Grid!.IsTrashView);
        Settle(f);
        Assert.Equal(["Ctrl+R", "Restore", "Del", "Delete permanently"], Keys(f.Window));

        f.Page.SelectedView = f.Page.NavItems.Single(n => n.Key == "tags");
        Settle(f);
        Assert.Equal("T", Keys(f.Window)[0]);   // nothing to restore on the Tags page
    }

    [AvaloniaFact]
    public async Task The_keys_give_way_to_the_folders()
    {
        await using (var tall = await FolderFixture.OpenAsync(0, width: 1440, height: 900))
        {
            Settle(tall);
            Assert.True(KeysShown(tall.Window));
        }

        await using var f = await FolderFixture.OpenAsync(0, width: 900, height: 690);
        Settle(f);
        Assert.False(KeysShown(f.Window));   // a window under 700 high

        // And in any window where the folders would get less than 200.
        var alone = new Window { Width = 220, Height = 340, Content = new Sidebar { DataContext = f.Page } };
        f.Page.Layout = PageLayout.For(1440, 900, 400);
        alone.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            Assert.False(KeysShown(alone));
            alone.Height = 420;
            alone.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Assert.True(KeysShown(alone));
        }
        finally
        {
            alone.Close();
        }
    }

    private static Rect In(Visual visual, Visual root) => new(visual.TranslatePoint(default, root)!.Value, visual.Bounds.Size);

    [AvaloniaTheory]
    [InlineData(1440, 900)]
    [InlineData(900, 560)]
    public async Task Long_names_push_nothing_out(int width, int height)
    {
        await using var f = await FolderFixture.OpenAsync(1, width: width, height: height);
        Covers(f);
        var parent = await f.FolderAsync(new string('W', 100) + new string('a', 100));
        string[] path = ["Коллекция", "Японские гравюры", "Пейзажи и виды городов", "Весна в горах", "Очень длинное название папки"];
        long? above = null;
        foreach (var name in path) above = await f.FolderAsync(name, above);
        await f.PutAsync(above!.Value, f.Files[0]);
        await f.PutAsync(parent, f.Files[0]);
        await SmartAsync(f, "Всё, что было добавлено на этой неделе и ещё раньше", "width:>1");
        f.Tree.Reveal(above.Value);
        await f.UntilAsync(() => f.Row(path[^1]).Count == 1);
        Settle(f);

        var sidebar = f.Named<Border>("Sidebar");
        var rows = f.Window.GetVisualDescendants().OfType<SidebarRow>().Where(r => r.IsEffectivelyVisible).ToList();
        Assert.True(rows.Count >= 4);
        foreach (var row in rows)
        {
            var name = ((SidebarRowViewModel)row.DataContext!).Name;
            var text = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RowName");
            var count = row.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RowCount");
            Assert.True(In(count, sidebar).Right <= sidebar.Bounds.Width - 21.5, $"the number of {name}");
            Assert.True(In(text, sidebar).Right <= In(count, sidebar).Left, $"the name of {name}");
            Assert.Equal(name, ToolTip.GetTip(row.FindAncestorOfType<ListBoxItem>()!));
        }

        var long200 = rows.Single(r => ((SidebarRowViewModel)r.DataContext!).Name.StartsWith('W'));
        Assert.True(long200.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "RowName").TextLayout.TextLines[0].HasCollapsed);
    }

    [AvaloniaFact]
    public async Task The_sidebar_stands_where_the_board_has_it()
    {
        await using var f = await FolderFixture.OpenAsync(1, width: 1440, height: 900);
        Covers(f);
        await f.FolderAsync("Japanese prints");
        await f.FolderAsync("Paintings");
        await SmartAsync(f, "Night scenes", "width:>1");
        Settle(f);

        Rect At(Visual v) => In(v, f.Window);
        double Middle(Visual v) => At(v).Center.Y;
        var heading = f.Named<TextBlock>("FoldersTitle");
        Assert.Equal((18d, 72d), (At(heading).X, Middle(heading)));
        var plus = f.Named<Button>("NewFolderButton");
        Assert.Equal(new Rect(182, 58, 28, 28), At(plus));
        Assert.Equal(Strings.FoldersNew, AutomationProperties.GetName(plus));
        Assert.Equal(Strings.FoldersNew, ToolTip.GetTip(plus));
        var first = f.Container("Japanese prints");
        Assert.Equal((86d, 42d), (At(first).Y, At(first).Height));
        var row = RowView(f, "Japanese prints");
        Assert.Equal(18, At(Icon(row)).X);
        Assert.Equal(128, At(f.Container("Paintings")).Y);
        // Smart folders follow the folders, not the window's bottom.
        Assert.Equal(At(f.Container("Paintings")).Bottom + 28, Middle(f.Named<TextBlock>("SmartHeading")), 1.0);
        Assert.Equal(878, Middle(f.Window.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Move to Trash")), 1.0);
    }

    [AvaloniaTheory]
    [InlineData("dark")]
    [InlineData("light")]
    [InlineData("russian")]
    public async Task Sidebar_snapshot(string variant)
    {
        await using var f = await FolderFixture.OpenAsync(12, variant == "light" ? "light" : "dark", width: 1440, height: 900);
        var russian = variant == "russian";
        Covers(f, id => Painted((int)id));
        string[] names = russian
            ? ["Японские гравюры", "Картины", "Ботанические иллюстрации", "Справочное"]
            : ["Japanese prints", "Paintings", "Botanical", "Reference"];
        var folders = new List<long>();
        foreach (var name in names) folders.Add(await f.FolderAsync(name));
        for (var i = 0; i < 3; i++) await f.PutAsync(folders[i], [.. f.Files.Take(8 - i).Skip(i)]);
        var child = await f.FolderAsync(russian ? "Весна в горах" : "Landscapes", folders[0]);
        await f.FolderAsync(russian ? "Очень длинное название папки с весной" : "Prints with a very long name of their own", child);
        await f.PutAsync(child, f.Files[9]);
        await SmartAsync(f, russian ? "Ночные виды" : "Night scenes", "width:>1");
        await SmartAsync(f, russian ? "У моря" : "By the sea", "height:>99999");
        f.Tree.Toggle(f.Row(names[0]));
        await f.OpenFolderAsync(names[1], 6);
        await f.UntilAsync(() => f.Row(names[1]).Cover is not null && f.Page.SmartFolders!.Rows.All(r => r.Count is not null));
        Settle(f);
        var frame = Snapshots.Capture(f.Window, "mda-sidebar-" + variant);
        Assert.True(Snapshots.DistinctColors(frame) >= 4);
    }
}
