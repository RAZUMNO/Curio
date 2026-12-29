using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.Themes;
using Curio.App.ViewModels;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class EmptyStateTests
{
    public static TheoryData<EmptyReason?> Reasons => new((IEnumerable<EmptyReason?>)[null, .. Enum.GetValues<EmptyReason>().Cast<EmptyReason?>()]);

    [AvaloniaTheory, MemberData(nameof(Reasons))]
    public void Each_empty_reason_has_a_picture_and_a_text(EmptyReason? reason)
    {
        var note = EmptyState.For(reason, importing: false);

        Assert.NotEmpty(note.Title);
        Assert.Contains(note.Picture, TokenKeys.Pictures);
        Assert.True(App.Themes.Pack.TryGetResource(note.Picture, ThemeVariant.Dark, out var picture));
        Assert.IsAssignableFrom<Geometry>(picture);
    }

    [AvaloniaFact]
    public void What_is_empty_has_its_own_picture_and_the_texts_are_todays()
    {
        EmptyState[] all = [.. new[] { EmptyReason.InboxEmpty, EmptyReason.NoFiles, EmptyReason.EmptyFolder, EmptyReason.NoMatch,
            EmptyReason.TrashEmpty }.Select(r => EmptyState.For(r, false))];

        Assert.Equal(all.Length, all.Select(n => n.Picture).Distinct().Count());
        Assert.Equal("This folder is empty. Drag files onto it, press F on selected files, or import files while it is open.",
            $"{all[2].Title} {all[2].Hint}");
        Assert.Equal("No files yet. Drop files here to import them.", $"{all[1].Title} {all[1].Hint}");
        Assert.Equal(Strings.EmptyImporting, EmptyState.For(EmptyReason.InboxEmpty, importing: true).Title);
        // The empty Inbox and an empty library offer to add files; nothing else does.
        Assert.Equal([true, true, false, false, false], all.Select(n => n.OffersAdd));
        Assert.False(EmptyState.For(EmptyReason.InboxEmpty, importing: true).OffersAdd);
    }

    [AvaloniaTheory]
    [InlineData(ThemeMode.Dark, 1440, 900, "Inbox", "mda-empty-inbox-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "Inbox", "mda-empty-inbox-light")]
    [InlineData(ThemeMode.Light, 900, 560, "Inbox", "mda-empty-inbox-900-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Library", "mda-empty-library-dark")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Trash", "mda-empty-trash-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "Trash", "mda-empty-trash-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Search", "mda-empty-search-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "Search", "mda-empty-search-light")]
    [InlineData(ThemeMode.Dark, 900, 560, "Folder", "mda-empty-folder-900-dark")]
    [InlineData(ThemeMode.Light, 1440, 900, "Folder", "mda-empty-folder-light")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Inbox", "ef-dark-empty-inbox", "endfield")]
    [InlineData(ThemeMode.Light, 1440, 900, "Inbox", "ef-light-empty-inbox", "endfield")]
    [InlineData(ThemeMode.Dark, 900, 560, "Inbox", "ef-dark-empty-inbox-900", "endfield")]
    [InlineData(ThemeMode.Light, 900, 560, "Inbox", "ef-light-empty-inbox-900", "endfield")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Trash", "ef-dark-empty-trash", "endfield")]
    [InlineData(ThemeMode.Light, 1440, 900, "Trash", "ef-light-empty-trash", "endfield")]
    [InlineData(ThemeMode.Dark, 1440, 900, "Search", "ef-dark-empty-search", "endfield")]
    [InlineData(ThemeMode.Light, 1440, 900, "Folder", "ef-light-empty-folder", "endfield")]
    [InlineData(ThemeMode.Dark, 1440, 760, "Folder", "ef-dark-empty-folder-760", "endfield")]
    public async Task The_empty_page(ThemeMode mode, int width, int height, string what, string name, string key = "curio")
    {
        App.Themes.Apply(key, mode);
        try
        {
            await using var f = await FolderFixture.OpenAsync(what == "Library" ? 0 : 3, width: width, height: height);
            f.Window.RequestedThemeVariant = ThemeVariant.Default;
            var (reason, offersAdd) = (EmptyReason.NoFiles, true);
            switch (what)
            {
                case "Inbox":
                    reason = EmptyReason.InboxEmpty;
                    await f.UntilAsync(() => f.Page.Grid!.Items.Count == 3, "the files");
                    f.Page.Grid!.Selection.Source = f.Page.Grid.Items;
                    TagChipsTests.Pump(f);
                    f.Page.Grid.Selection.SelectAll();
                    f.Page.Grid.ArchiveCommand!.Execute(null);
                    break;
                case "Library":
                    f.Page.SelectedView = f.Page.NavItems.First(n => n.Key == "all");
                    break;
                case "Trash":
                    (reason, offersAdd) = (EmptyReason.TrashEmpty, false);
                    f.Page.SelectedView = f.Page.NavItems.First(n => n.Key == "trash");
                    break;
                case "Search":
                    (reason, offersAdd) = (EmptyReason.NoMatch, false);
                    f.Search.Text = "zzz";
                    f.Search.SubmitNow();
                    break;
                default:
                    (reason, offersAdd) = (EmptyReason.EmptyFolder, false);
                    await f.FolderAsync("Botanical");
                    f.Tree.Open(f.Row("Botanical"));
                    break;
            }

            var expected = EmptyState.For(reason, false);
            EmptyNote Note() => f.Window.GetVisualDescendants().OfType<EmptyNote>().Single(n => n.Name == "EmptyState");
            await f.UntilAsync(() => f.Page.IsEmpty && Note() is { IsEffectivelyVisible: true } note && note.Title == expected.Title,
                "the empty state");
            PanelTests.Settle(f.Window);

            Assert.Equal(expected.Picture, Note().IconKey);
            Assert.Equal(expected.Hint, Note().Text);
            var buttons = Note().GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible).ToList();
            if (offersAdd)
            {
                Assert.Equal([Strings.ImportAddFiles, Strings.ImportAddFolder], buttons.Select(b => (string)b.Content!));
                Assert.Same(f.Page.Import!.AddFilesCommand, buttons[0].Command);
                Assert.Same(f.Page.Import.AddFolderCommand, buttons[1].Command);
            }
            else
            {
                Assert.Empty(buttons);
            }

            Snapshots.Capture(f.Window, name);
        }
        finally
        {
            App.Themes.Apply("curio", ThemeMode.System);
        }
    }
}
