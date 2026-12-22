using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Core.Thumbs;

namespace Curio.App.Tests;

/// <summary>Review actions that fail, and a preview that cannot be decoded (T18-1, T18-2, T18-3).</summary>
public class ReviewFailureTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    [AvaloniaFact]
    public async Task A_failed_restore_from_the_toast_says_why_on_a_toast()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var id = await f.InTrashAsync();
        var vm = await f.PanelAsync();
        await InTrashPrompt.ShowAsync(vm, [vm.Items[0].Id], f.Ui);
        f.Rows($"UPDATE files SET trashed_at=0 WHERE id={id}");
        Assert.Equal(1, await f.Host.Trash.PurgeAsync(TestContext.Current.CancellationToken));
        File.Delete(Directory.GetFiles(f.Host.Session.Layout.StagingDir).Single());

        await f.Toasts.Shown[0].Actions[0].Run();

        Assert.Equal(F(Strings.ReviewToastFailed, "binned.png", Strings.ReviewStagedMissing), f.Toasts.Shown.Last().Text);
        Assert.Equal(2, f.Toasts.Shown.Count);
    }

    [AvaloniaTheory]
    [InlineData("skip")]
    [InlineData("import")]
    [InlineData("restore")]
    [InlineData("discard")]
    public async Task A_failed_action_says_what_failed_and_on_which_file(string action)
    {
        await using var f = await ReviewFixture.CreateAsync();
        if (action is "skip" or "import") await f.NearMatchAsync();
        else await f.InTrashAsync();
        var vm = await f.PanelAsync();
        vm.Acting = _ => throw new IOException("sharing violation");
        vm.Selection.Select(0);
        var (command, text) = action switch
        {
            "skip" => (vm.SkipCommand, F(Strings.ReviewSkipFailed, "small.jpg")),
            "import" => (vm.ImportAnywayCommand, F(Strings.ReviewImportFailed, "small.jpg")),
            "restore" => (vm.RestoreCommand, F(Strings.ReviewRestoreFailed, "binned.png")),
            _ => (vm.DiscardCommand, F(Strings.ReviewDiscardFailed, "binned.png")),
        };

        await command.ExecuteAsync(null);

        Assert.Equal(text, Assert.Single(vm.Items).Problem);
    }

    [AvaloniaFact]
    public async Task A_restore_that_cannot_place_the_file_says_the_library_check_finishes_it()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var id = await f.InTrashAsync();
        var vm = await f.PanelAsync();
        var rel = f.Rows($"SELECT lower(hex(sha256)) FROM files WHERE id={id}").Single();
        var stored = f.Host.Session.Layout.StoredPath(Curio.Core.Hashing.Hash256.FromBytes(Convert.FromHexString(rel)), "png");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        await File.WriteAllTextAsync(stored, "other bytes", TestContext.Current.CancellationToken);
        vm.Selection.Select(0);

        await vm.RestoreCommand.ExecuteAsync(null);

        Assert.Empty(vm.Items);
        Assert.Equal(F(Strings.ReviewRestoreUnplaced, "binned.png"), Assert.Single(f.Toasts.Shown).Text);
    }

    [AvaloniaFact]
    public async Task A_preview_that_cannot_be_decoded_shows_no_preview_and_the_window_closes()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        vm.RenderStaged = (_, _, _, _) => Task.FromResult<EncodedThumb?>(new EncodedThumb([1, 2, 3], 1, 1));
        vm.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(new EncodedThumb([4, 5, 6], 1, 1));
        ReviewPeekWindow? window = null;
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p =>
        {
            peek = p;
            window = new ReviewPeekWindow { DataContext = p };
            window.Show();
        };
        vm.Selection.Select(0);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(Strings.ReviewNoPreview, peek.NewNote);
        Assert.Equal(Strings.ReviewNoPreview, peek.MatchNote);
        Assert.Null(window!.FindControl<Image>("NewPicture")!.Source);
        window!.Close();
        await vm.CloseAsync().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }
}
