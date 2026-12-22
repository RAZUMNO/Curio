using Avalonia.Headless.XUnit;
using Curio.App.Resources;
using Curio.App.ViewModels;
using Curio.Core.Hashing;
using Curio.Core.Import;
using Curio.Core.Library;
using Curio.Core.Thumbs;
using Curio.Data.Repositories;

namespace Curio.App.Tests;

public class ImportReviewViewModelTests
{
    private static string F(string format, params object[] args) => string.Format(System.Globalization.CultureInfo.CurrentCulture, format, args);

    private static void Select(ImportReviewViewModel vm, params string[] kinds)
    {
        vm.Selection.Clear();
        for (var i = 0; i < vm.Items.Count; i++)
        {
            if (kinds.Length == 0 || kinds.Contains(vm.Items[i].Kind)) vm.Selection.Select(i);
        }
    }

    [AvaloniaFact]
    public async Task Lists_held_items_by_kind()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();

        Assert.Equal(["binned.png", "gone.png", "small.jpg"], vm.Items.Select(i => i.Name));   // newest first
        Assert.Equal(3, vm.Count);

        vm.KindFilter = ImportReasons.PreviouslyDeleted;
        Assert.Equal("gone.png", Assert.Single(vm.Items).Name);
        Assert.Equal(3, vm.Count);   // the tab header counts all of them

        vm.KindFilter = null;
        Assert.Equal(3, vm.Items.Count);
    }

    [AvaloniaFact]
    public async Task Explanations_per_kind()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();

        var near = vm.Items.Single(i => i.Kind == ImportReasons.NearMatch);
        Assert.Equal(F(Strings.ReviewNearFile, near.Distance!), near.Explanation);
        Assert.Null(near.Warning);
        Assert.Equal(Strings.ReviewPreviouslyDeleted, vm.Items.Single(i => i.Kind == ImportReasons.PreviouslyDeleted).Explanation);
        Assert.Equal(Strings.ReviewInTrash, vm.Items.Single(i => i.Kind == ImportReasons.InTrash).Explanation);
    }

    [AvaloniaFact]
    public async Task Library_check_hold_has_its_own_explanation_and_warns_it_is_the_only_copy()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var path = f.Write("x.png", 41);
        var sha = Curio.Core.Hashing.Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            KnownHashesRepository.Upsert(c, tx, new KnownHash(HashAlgo.Sha256, sha.ToArray(),
                KnownHashStatus.Deleted, null, null, null, false), 1);
            return 0;
        }, TestContext.Current.CancellationToken);
        var stored = f.Host.Session.Layout.StoredPath(sha, "png");
        Directory.CreateDirectory(Path.GetDirectoryName(stored)!);
        File.Copy(path, stored);
        Assert.Equal(ImportOutcomeKind.HeldForReview, (await f.Host.Pipeline.AdoptStoredAsync(stored, TestContext.Current.CancellationToken)).Kind);

        var item = Assert.Single((await f.PanelAsync()).Items);

        Assert.Equal(Strings.ReviewFoundInStorage, item.Explanation);
        Assert.Equal(Strings.ReviewOnlyCopy, item.Warning);
    }

    [AvaloniaFact]
    public async Task A_name_from_elsewhere_is_shown_clean_with_its_real_extension()
    {
        await using var f = await ReviewFixture.CreateAsync();
        using (var img = ReviewFixture.Photo(400, 300, 11))
        {
            img.WriteToFile(f.Src("orig.png"));
            await f.ImportAsync(f.Src("orig.png"));
            using var half = img.Resize(0.5);
            half.Jpegsave(f.Src("small.jpg"), q: 75);
        }

        await f.ImportAsync(f.Src("small.jpg"), "holiday\u202Egnp.exe");

        var item = Assert.Single((await f.PanelAsync()).Items);

        Assert.Equal("holidaygnp.exe", item.Name);
        Assert.Equal(F(Strings.ReviewRealType, "jpg"), item.RealType);
    }

    [AvaloniaFact]
    public async Task Skip_removes_and_marks_ignored()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        Select(vm, ImportReasons.NearMatch);

        await vm.SkipCommand.ExecuteAsync(null);

        Assert.Equal("gone.png", Assert.Single(vm.Items).Name);   // only the selected one
        Assert.Equal(1, vm.Count);
        Assert.Equal(1, f.StagedFiles);
        Assert.Equal(["ignored"], f.Rows("SELECT status FROM known_hashes WHERE algo='sha256' AND status='ignored'"));
        Assert.True(File.Exists(f.Src("small.jpg")));
    }

    [AvaloniaFact]
    public async Task Import_anyway_imports()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        var changed = 0;
        vm.LibraryChanged += () => changed++;
        Select(vm);

        await vm.ImportAnywayCommand.ExecuteAsync(null);

        Assert.Empty(vm.Items);
        Assert.Equal(0, vm.Count);
        Assert.Equal(["2"], f.Rows("SELECT count(*) FROM files"));
        Assert.Equal(0, f.StagedFiles);
        Assert.Equal(1, changed);
    }

    [AvaloniaFact]
    public async Task A_failed_import_anyway_keeps_the_item_with_the_reason()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        File.Delete(Directory.GetFiles(f.Host.Session.Layout.StagingDir, "*.jpg").Single());
        Select(vm);

        await vm.ImportAnywayCommand.ExecuteAsync(null);

        var kept = Assert.Single(vm.Items);
        Assert.Equal("small.jpg", kept.Name);
        Assert.Equal(Strings.ReviewStagedMissing, kept.Problem);
        Assert.Equal(["2"], f.Rows("SELECT count(*) FROM files"));   // the other one still went in
    }

    [AvaloniaFact]
    public async Task Restore_now_restores_trashed_file()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var id = await f.InTrashAsync();
        var vm = await f.PanelAsync();
        Select(vm);
        Assert.True(vm.ShowTrashActions);
        Assert.False(vm.ShowImportActions);

        await vm.RestoreCommand.ExecuteAsync(null);

        Assert.Empty(vm.Items);
        Assert.Equal([], f.Rows($"SELECT status FROM files WHERE id={id} AND status='trashed'"));
        Assert.Equal(0, f.StagedFiles);
    }

    [AvaloniaFact]
    public async Task Discard_drops_hold()
    {
        await using var f = await ReviewFixture.CreateAsync();
        var id = await f.InTrashAsync();
        var vm = await f.PanelAsync();
        Select(vm);

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.Empty(vm.Items);
        Assert.Equal(0, f.StagedFiles);
        Assert.Equal(["trashed"], f.Rows($"SELECT status FROM files WHERE id={id}"));
        Assert.Equal(["0"], f.Rows("SELECT count(*) FROM known_hashes WHERE status='ignored'"));
        Assert.True(File.Exists(f.Src("binned.png")));
    }

    [AvaloniaFact]
    public async Task Mixed_selection_acts_only_on_the_kinds_the_button_is_for()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        Select(vm);
        Assert.True(vm.ShowImportActions);
        Assert.True(vm.ShowTrashActions);

        await vm.DiscardCommand.ExecuteAsync(null);

        Assert.Equal("small.jpg", Assert.Single(vm.Items).Name);
    }

    [AvaloniaFact]
    public async Task Later_deselects_the_in_trash_item_and_keeps_it()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.InTrashAsync();
        var vm = await f.PanelAsync();
        Select(vm);

        vm.LaterCommand.Execute(null);

        Assert.Single(vm.Items);
        Assert.Equal(0, vm.Selection.Count);
    }

    [AvaloniaFact]
    public async Task Busy_library_keeps_item()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        Select(vm);
        using (await f.Host.Session.Maintenance.EnterExclusiveAsync(TestContext.Current.CancellationToken))
        {
            await vm.SkipCommand.ExecuteAsync(null);
        }

        Assert.Equal(2, vm.Items.Count);
        Assert.Equal(2, f.StagedFiles);
        var toast = Assert.Single(f.Toasts.Shown);
        Assert.Equal(Strings.ToastLibraryBusy, toast.Text);
    }

    [AvaloniaFact]
    public async Task A_second_press_takes_only_what_is_not_already_being_done()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        using var release = new ManualResetEventSlim();
        var acted = new List<long>();
        vm.Acting = id =>
        {
            lock (acted) acted.Add(id);
            release.Wait(TimeSpan.FromSeconds(30));
        };
        vm.Selection.Select(0);
        var first = vm.SkipCommand.ExecuteAsync(null);
        vm.Selection.Select(1);
        var second = vm.SkipCommand.ExecuteAsync(null);
        release.Set();
        await first;
        await second;

        Assert.Equal(2, acted.Count);
        Assert.Equal(2, acted.Distinct().Count());
        Assert.Empty(vm.Items);
    }

    [AvaloniaFact]
    public async Task Closing_finishes_the_item_in_hand_and_stops()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        using var release = new ManualResetEventSlim();
        using var started = new ManualResetEventSlim();
        var acted = 0;
        vm.Acting = _ =>
        {
            Interlocked.Increment(ref acted);
            started.Set();
            release.Wait(TimeSpan.FromSeconds(30));
        };
        Select(vm);
        var action = vm.SkipCommand.ExecuteAsync(null);
        Assert.True(started.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        var closing = vm.CloseAsync();
        Assert.False(closing.IsCompleted);
        release.Set();
        await closing;
        await action;

        Assert.Equal(1, acted);
        Assert.Equal(1, f.StagedFiles);   // the second one was not touched
        Assert.False(vm.SkipCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Peek_renders_both_sides()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        var rendered = new List<(string Path, int Side)>();
        var asked = new List<long>();
        vm.RenderStaged = (path, _, side, _) =>
        {
            rendered.Add((path, side));
            return Task.FromResult<EncodedThumb?>(new EncodedThumb([1], 1, 1));
        };
        vm.MatchThumb = (id, _) =>
        {
            asked.Add(id);
            return Task.FromResult<EncodedThumb?>(new EncodedThumb([2], 1, 1));
        };
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        Select(vm);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded;

        var (path, side) = Assert.Single(rendered);
        Assert.StartsWith(f.Host.Session.Layout.StagingDir, path);
        Assert.Equal(768, side);
        Assert.Equal([1L], asked);
        Assert.Equal([1], peek.NewImage!.Data);
        Assert.Equal([2], peek.MatchImage!.Data);
        Assert.Equal(Strings.ReviewPeekMatch, peek.MatchTitle);
        Assert.Null(peek.MatchHash);
    }

    [AvaloniaFact]
    public async Task Peek_match_gone()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.PreviouslyDeletedAsync();
        var vm = await f.PanelAsync();
        vm.RenderStaged = (_, _, _, _) => Task.FromResult<EncodedThumb?>(null);
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        Select(vm);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded;

        Assert.Equal(Strings.ReviewPeekDeleted, peek.MatchTitle);
        Assert.Equal(f.Rows("SELECT lower(hex(sha256)) FROM import_review").Single(), peek.MatchHash);
        Assert.Null(peek.MatchImage);
        Assert.Equal(Strings.ReviewNoPreview, peek.NewNote);
    }

    [AvaloniaFact]
    public async Task Peek_does_not_render_a_quarantined_copy()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        await f.Host.Session.Db.Writer.RunAsync((c, tx) =>
        {
            using var cmd = c.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE import_review SET decode_state='quarantined'";
            return cmd.ExecuteNonQuery();
        }, TestContext.Current.CancellationToken);
        var vm = await f.PanelAsync();
        var renders = 0;
        vm.RenderStaged = (_, _, _, _) =>
        {
            renders++;
            return Task.FromResult<EncodedThumb?>(null);
        };
        vm.MatchThumb = (_, _) => Task.FromResult<EncodedThumb?>(null);
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        Select(vm);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded;

        Assert.Equal(0, renders);
        Assert.Equal(Strings.ReviewNoPreview, peek.NewNote);
    }

    [AvaloniaFact]
    public async Task Peek_renders_the_real_staged_and_stored_files()
    {
        await using var f = await ReviewFixture.CreateAsync();
        await f.NearMatchAsync();
        var vm = await f.PanelAsync();
        ReviewPeekViewModel? peek = null;
        vm.PeekRequested += p => peek = p;
        Select(vm);

        vm.PeekCommand.Execute(null);
        await peek!.Loaded;

        Assert.Equal(200, peek.NewImage!.Width);
        Assert.Equal(400, peek.MatchImage!.Width);
    }
}
