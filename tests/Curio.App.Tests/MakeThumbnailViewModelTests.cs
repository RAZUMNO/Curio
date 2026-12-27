using System.Collections.Concurrent;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Import;
using Curio.Core.Search;
using Curio.Core.Thumbs;
using Curio.Data.Maintenance;
using Curio.Data.Thumbs;
using Curio.Media.Files;
using Curio.Media.Imaging;
using Curio.TestSupport;
using NetVips;
using Image = NetVips.Image;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

public sealed class MakeThumbnailViewModelTests : IAsyncDisposable
{
    private CheckFixture _f = null!;
    private readonly List<MakeThumbnailViewModel> _open = [];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        foreach (var vm in _open) await vm.CloseAsync();
        if (_f is not null) await _f.DisposeAsync();
    }

    private async Task<long> VideoAsync(long? durationMs = 65_000, long? thumbTime = null)
    {
        _f = await CheckFixture.CreateAsync();
        await _f.ImportAsync("clip.png", 3);
        await _f.SqlAsync($"UPDATE files SET mime='video/mp4', duration_ms={durationMs?.ToString() ?? "NULL"}, thumb_time_ms={thumbTime?.ToString() ?? "NULL"}, modified_at=1");
        return Id();
    }

    /// <summary>An imported three-frame animation: red, green, blue, shown 100, 200 and 300 ms.</summary>
    private async Task<long> AnimationAsync()
    {
        _f = await CheckFixture.CreateAsync();
        var path = Path.Combine(_f.Tmp, "in", "rgb.gif");
        await File.WriteAllBytesAsync(path, Gif(), Ct);
        var outcome = await _f.Host.Pipeline.ImportAsync(new ImportRequest(path, "rgb.gif", false), Ct);
        Assert.Equal(ImportOutcomeKind.Imported, outcome.Kind);
        await _f.SqlAsync("UPDATE files SET modified_at=1");
        return Id();
    }

    internal static byte[] Gif()
    {
        static Image Solid(double r, double g, double b)
        {
            using var black = Image.Black(120, 90, bands: 3);
            return (black + new[] { r, g, b }).Cast(Enums.BandFormat.Uchar).Copy(interpretation: Enums.Interpretation.Srgb);
        }

        using var red = Solid(255, 0, 0);
        using var green = Solid(0, 255, 0);
        using var blue = Solid(0, 0, 255);
        using var stacked = Image.Arrayjoin([red, green, blue], across: 1);
        using var animated = stacked.Mutate(m =>
        {
            m.Set(GValue.GIntType, "page-height", 90);
            m.Set(GValue.ArrayIntType, "delay", new[] { 100, 200, 300 });
        });
        return animated.WriteToBuffer(".gif");
    }

    private long Id() => long.Parse(Rows("SELECT id FROM files").Single(), System.Globalization.CultureInfo.InvariantCulture);

    private List<string> Rows(string sql)
    {
        using var c = _f.Host.Session.Db.OpenReader();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        var rows = new List<string>();
        while (r.Read())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, r.FieldCount)
                .Select(i => r.IsDBNull(i) ? "null" : r.GetValue(i) is byte[] b ? Convert.ToHexString(b) : r.GetValue(i).ToString())));
        }

        return rows;
    }

    private string ThumbTime() => Rows("SELECT thumb_time_ms FROM files").Single();

    private async Task<MakeThumbnailViewModel> OpenAsync(long id, IThumbnailMaker? maker = null, HeldDelay? delay = null)
    {
        var ui = delay is null ? _f.Ui : _f.Ui with { Delay = delay.Wait };
        var vm = maker is null
            ? new MakeThumbnailViewModel(_f.Host, ui, id)
            : new MakeThumbnailViewModel(_f.Host, ui, id, new ThumbnailService(_f.Host.Session, maker));
        _open.Add(vm);
        await vm.Idle;
        return vm;
    }

    [AvaloniaFact]
    public async Task Video_slider_range_and_steps()
    {
        var vm = await OpenAsync(await VideoAsync(), new FrameMaker());

        Assert.False(vm.IsAnimation);
        Assert.Equal((64_900L, 6_500L), (vm.Maximum, vm.Position));   // starts on the automatic frame
        Assert.True(vm.HasRange);
        vm.Step(1, fine: false);
        Assert.Equal(7_500, vm.Position);
        vm.Step(-1, fine: true);
        Assert.Equal(7_400, vm.Position);
        vm.Position = 0;
        vm.Step(-1, fine: false);
        Assert.Equal(0, vm.Position);
        vm.Position = 64_800;
        vm.Step(1, fine: false);
        Assert.Equal(64_900, vm.Position);   // a little before the end: the very end may have no frame
    }

    [AvaloniaFact]
    public async Task Video_slider_starts_at_the_stored_time()
    {
        var vm = await OpenAsync(await VideoAsync(thumbTime: 12_000), new FrameMaker());

        Assert.Equal(12_000, vm.Position);
    }

    [AvaloniaFact]
    public async Task Arrow_keys_step_a_second_and_shift_a_tenth()
    {
        var vm = await OpenAsync(await VideoAsync(), new FrameMaker());
        var window = new MakeThumbnailWindow { DataContext = vm };
        window.Show();
        try
        {
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowRight, Avalonia.Input.RawInputModifiers.None);
            Assert.Equal(7_500, vm.Position);
            window.KeyPressQwerty(Avalonia.Input.PhysicalKey.ArrowLeft, Avalonia.Input.RawInputModifiers.Shift);
            Assert.Equal(7_400, vm.Position);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData(90_000_000L, "25:00:00.0")]
    [InlineData(long.MaxValue / 1000, "10000:00:00.0")]
    public async Task A_long_video_says_its_hours(long duration, string shown)
    {
        var vm = await OpenAsync(await VideoAsync(duration), new FrameMaker { Result = _ => null });

        vm.Position = vm.Maximum;

        Assert.EndsWith(" of " + shown, vm.PositionText);
    }

    [AvaloniaTheory]
    [InlineData(null)]
    [InlineData(0L)]
    public async Task A_video_of_unknown_length_offers_its_first_frame(long? duration)
    {
        var maker = new FrameMaker();
        var vm = await OpenAsync(await VideoAsync(duration), maker);

        Assert.Equal((0L, 0L, false), (vm.Maximum, vm.Position, vm.HasRange));
        vm.Step(1, fine: false);
        Assert.Equal(0, vm.Position);
        Assert.Equal([0L], maker.Times);
        await vm.UseCommand.ExecuteAsync(null);
        Assert.Equal("0", ThumbTime());
    }

    [AvaloniaFact]
    public async Task Animation_steps_by_frame()
    {
        var maker = new FrameMaker { Delays = [100, 200, 300] };
        var vm = await OpenAsync(await AnimationAsync(), maker);

        Assert.True(vm.IsAnimation);
        Assert.Equal((2L, 0L), (vm.Maximum, vm.Position));
        vm.Step(1, fine: false);
        await vm.Idle;
        vm.Step(1, fine: true);   // there is nothing finer than a frame
        await vm.Idle;
        Assert.Equal(2, vm.Position);
        Assert.Equal([0L, 100L, 300L], maker.Times);   // each frame's start
        Assert.Equal(string.Format(Strings.ThumbFrameOf, 3, 3), vm.PositionText);
    }

    [AvaloniaFact]
    public async Task Preview_debounced()
    {
        var maker = new FrameMaker();
        var delay = new HeldDelay();
        var vm = await OpenAsync(await VideoAsync(), maker, delay);
        Assert.Empty(delay.Waits);   // the first preview does not wait

        vm.Position = 10_000;
        vm.Position = 20_000;
        vm.Position = 30_000;

        Assert.False(vm.UseCommand.CanExecute(null));
        Assert.Equal([150.0, 150.0, 150.0], delay.Waits.Select(w => w.Span.TotalMilliseconds));
        Assert.Equal([true, true, false], delay.Waits.Select(w => w.Token.IsCancellationRequested));
        Assert.Equal([6_500L], maker.Times);
        delay.Release();
        await vm.Idle;
        Assert.Equal([6_500L, 30_000L], maker.Times);
        Assert.True(vm.UseCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task One_decode_at_a_time_and_the_newest_position_wins()
    {
        var maker = new FrameMaker();
        var delay = new HeldDelay();
        var vm = await OpenAsync(await VideoAsync(), maker, delay);
        maker.Hold = new TaskCompletionSource();

        vm.Position = 10_000;
        delay.Release();
        await UntilAsync(() => maker.Times.Count == 2, "the first render");
        vm.Position = 20_000;
        delay.Release();
        vm.Position = 30_000;
        delay.Release();

        Assert.True(maker.Tokens[1].IsCancellationRequested);
        Assert.Equal(2, maker.Times.Count);   // nothing starts while a decode runs
        var hold = maker.Hold;
        maker.Hold = null;
        hold.SetResult();
        await vm.Idle;
        Assert.Equal([6_500L, 10_000L, 30_000L], maker.Times);
        Assert.Equal(FrameMaker.WidthFor(30_000), vm.Preview!.PixelSize.Width);
    }

    [AvaloniaFact]
    public async Task Use_is_disabled_until_the_shown_preview_is_the_slider_position()
    {
        var maker = new FrameMaker();
        var delay = new HeldDelay();
        var vm = await OpenAsync(await VideoAsync(), maker, delay);
        Assert.True(vm.UseCommand.CanExecute(null));

        vm.Position = 40_000;

        Assert.False(vm.UseCommand.CanExecute(null));
        Assert.Equal(FrameMaker.WidthFor(6_500), vm.Preview!.PixelSize.Width);   // the old picture stays meanwhile
    }

    [AvaloniaFact]
    public async Task Use_frame_stores_time_and_updates_tile()
    {
        var id = await AnimationAsync();
        var dialogs = new FakeDialogService();
        var ui = _f.Ui with { Dialogs = dialogs };
        var page = new LibraryPageViewModel(_f.Host, ui);
        try
        {
            var grid = page.Grid!;
            grid.Selection.Source = grid.Items;
            await UntilAsync(() => grid.Items.Count == 1, "the file");
            var tile = grid.Items[0];
            grid.Tiles.Realized(tile);
            await UntilAsync(() => tile.Thumbnail is not null, "the thumbnail");
            var before = tile.Thumbnail;
            grid.Selection.Select(0);
            string? Modified() => page.Inspector!.MoreRows.FirstOrDefault(r => r.Label == Strings.InspectorModified)?.Value;
            await UntilAsync(() => Modified() is not null, "the inspector");
            var modified = Modified();
            var closed = false;
            dialogs.MakeThumbnailDialog = async vm =>
            {
                vm.CloseRequested += () => closed = true;
                await vm.Idle;
                vm.Position = 2;
                await vm.Idle;
                await vm.UseCommand.ExecuteAsync(null);
            };

            grid.MakeThumbnailCommand.Execute(null);
            await UntilAsync(() => closed && !ReferenceEquals(tile.Thumbnail, before) && tile.Thumbnail is not null, "the new picture");

            await UntilAsync(() => Modified() is { } now && now != modified, "the new modified time");
            Assert.Equal("300", ThumbTime());
            Assert.NotEqual("1", Rows("SELECT modified_at FROM files").Single());
            Assert.Equal(id, grid.SelectedIds().Single());   // no new search
            using var stored = Image.NewFromBuffer(_f.Host.Session.Thumbs.Get(id, ThumbKind.T256)!.Data);
            var px = stored.Getpoint(60, 45);
            Assert.True(px[2] > 180 && px[0] < 80, string.Join(",", px));
        }
        finally
        {
            await page.CloseThumbnailAsync();
            await page.CloseSearchAsync();
            await page.Inspector!.CloseAsync();
            await page.Review!.CloseAsync();
            await page.CheckPanel!.CloseAsync();
        }
    }

    [AvaloniaFact]
    public async Task Reset_stores_null()
    {
        var maker = new FrameMaker();
        var id = await VideoAsync(thumbTime: 12_000);
        var vm = await OpenAsync(id, maker);
        var applied = new List<long>();
        vm.Applied += applied.Add;

        await vm.ResetCommand.ExecuteAsync(null);

        Assert.Equal("null", ThumbTime());
        Assert.Equal([id], applied);
        Assert.Equal((null, ThumbSpec.SmallSide), maker.Calls.Last());   // the automatic frame, regenerated
    }

    [AvaloniaFact]
    public async Task Hashes_and_loop_unchanged()
    {
        var id = await AnimationAsync();
        const string columns = "SELECT sha256, md5, phash, pixel_hash, pixel_hash_decoder FROM files";
        var row = Rows(columns);
        var known = Rows("SELECT algo, hash, status FROM known_hashes ORDER BY algo, hash");
        Assert.DoesNotContain("null", row.Single());
        await _f.Host.Scheduler.WhenIdleAsync();
        Assert.NotNull(await _f.Host.Thumbs.GetAsync(id, ThumbKind.Loop, Ct));
        var loop = _f.Host.Session.Thumbs.Get(id, ThumbKind.Loop)!;
        var vm = await OpenAsync(id);
        vm.Position = 1;
        await vm.Idle;

        await vm.UseCommand.ExecuteAsync(null);
        await vm.ResetCommand.ExecuteAsync(null);

        Assert.Equal(row, Rows(columns));
        Assert.Equal(known, Rows("SELECT algo, hash, status FROM known_hashes ORDER BY algo, hash"));
        var after = _f.Host.Session.Thumbs.Get(id, ThumbKind.Loop)!;
        Assert.Equal((loop.SourceKey, Convert.ToHexString(loop.Data)), (after.SourceKey, Convert.ToHexString(after.Data)));
    }

    [AvaloniaTheory]
    [InlineData("null")]
    [InlineData("garbage")]
    [InlineData("throws")]
    public async Task Failed_frame_shows_message(string how)
    {
        var maker = new FrameMaker
        {
            Result = _ => how switch
            {
                "null" => null,
                "garbage" => new EncodedThumb([1, 2, 3], 10, 10),
                _ => throw new IOException("gone"),
            },
        };
        var vm = await OpenAsync(await VideoAsync(), maker);

        Assert.Null(vm.Preview);
        Assert.Equal(Strings.ThumbCannotShow, vm.Message);
        Assert.False(vm.UseCommand.CanExecute(null));
        Assert.True(vm.ResetCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Video_preview_comes_from_the_frame_grab_inside_the_marker()
    {
        var id = await VideoAsync();
        using var black = Image.Black(64, 48, bands: 3);
        var probe = new FakeVideoProbe(null, black.WriteToBuffer(".png"));
        var marker = new CountingMarker();
        var vm = new MakeThumbnailViewModel(_f.Host, _f.Ui, id,
            new ThumbnailService(_f.Host.Session, new ThumbnailMaker(new DecodeMemoryGate(), marker, probe)));
        _open.Add(vm);

        await vm.Idle;

        var request = Assert.Single(probe.FrameRequests);
        Assert.Equal((6_500L, ThumbSpec.LargeSide), (request.AtMs, request.MaxSide));
        Assert.True(marker.Entered > 0);
        Assert.NotNull(vm.Preview);
    }

    [AvaloniaFact]
    public async Task A_time_without_a_frame_is_not_shown_or_offered_as_the_first_frame()
    {
        var id = await VideoAsync();
        using var black = Image.Black(64, 48, bands: 3);
        var probe = new EndlessProbe(black.WriteToBuffer(".png"), lastFrameMs: 30_000);
        var vm = new MakeThumbnailViewModel(_f.Host, _f.Ui, id,
            new ThumbnailService(_f.Host.Session, new ThumbnailMaker(new DecodeMemoryGate(), new CountingMarker(), probe)));
        _open.Add(vm);
        await vm.Idle;
        Assert.NotNull(vm.Preview);

        vm.Position = 60_000;
        await UntilAsync(() => vm.HasMessage, "the message");
        await vm.Idle;

        Assert.Null(vm.Preview);
        Assert.Equal(Strings.ThumbCannotShow, vm.Message);
        Assert.False(vm.UseCommand.CanExecute(null));
    }

    /// <summary>A video whose frames stop at <paramref name="lastFrameMs"/>: the fallback grab gives the first one, the exact grab none.</summary>
    private sealed class EndlessProbe(byte[] frame, long lastFrameMs) : IVideoProbe
    {
        public Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct) => Task.FromResult<VideoInfo?>(null);

        public Task<byte[]?> GrabFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct) => Task.FromResult<byte[]?>(frame);

        public Task<byte[]?> GrabExactFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct) =>
            Task.FromResult<byte[]?>(atMs <= lastFrameMs ? frame : null);
    }

    [AvaloniaFact]
    public async Task A_move_or_a_missing_files_folder_is_refused_politely()
    {
        var id = await VideoAsync();
        var vm = await OpenAsync(id, new FrameMaker());

        using (await _f.Host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            await vm.UseCommand.ExecuteAsync(null);
        }

        Assert.Equal("null", ThumbTime());
        Assert.Equal(Strings.ToastLibraryBusy, _f.Toasts.Shown.Single().Text);
    }

    [AvaloniaFact]
    public async Task A_preview_during_a_move_says_the_files_are_moving()
    {
        var id = await VideoAsync();
        var vm = await OpenAsync(id, new FrameMaker());

        using (await _f.Host.Session.Maintenance.EnterExclusiveAsync(Ct))
        {
            vm.Position = 9_000;
            await UntilAsync(() => vm.HasMessage, "the message");
        }

        Assert.Equal(Strings.ToastLibraryBusy, vm.Message);
        Assert.False(vm.UseCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_missing_files_folder_is_told_and_changes_nothing()
    {
        var id = await VideoAsync();
        var vm = await OpenAsync(id, new FrameMaker());
        var root = _f.Host.Session.Layout.FilesRoot;
        Directory.Move(root, root + ".away");
        try
        {
            // Anything that needs the files finds out and marks the library.
            await Assert.ThrowsAsync<Curio.Data.Library.FilesRootUnavailableException>(() => _f.Host.Trash.TrashAsync(id));
            Assert.False(_f.Host.Session.FilesRootAvailable);

            await vm.UseCommand.ExecuteAsync(null);
            vm.Position = 9_000;
            await UntilAsync(() => vm.HasMessage, "the message");

            Assert.Equal(Strings.ToastFilesUnavailable, _f.Toasts.Shown.Last(t => t.Text == Strings.ToastFilesUnavailable).Text);
            Assert.Equal(Strings.ToastFilesUnavailable, vm.Message);
            Assert.Equal("null", ThumbTime());
        }
        finally
        {
            Directory.Move(root + ".away", root);
        }
    }

    [AvaloniaFact]
    public async Task Bytes_that_are_gone_after_the_preview_are_told_and_the_thumbnail_stays()
    {
        var id = await VideoAsync();
        var vm = await OpenAsync(id, new FrameMaker());
        var sha = Curio.Core.Hashing.Hash256.FromBytes(Convert.FromHexString(Rows("SELECT sha256 FROM files").Single()));
        File.Delete(_f.Host.Session.Layout.StoredPath(sha, "png"));
        var closed = 0;
        vm.CloseRequested += () => closed++;

        await vm.UseCommand.ExecuteAsync(null);

        Assert.Equal(Strings.ToastThumbGone, _f.Toasts.Shown.Single().Text);
        Assert.Equal(0, closed);
        Assert.Equal("null", ThumbTime());
    }

    [AvaloniaFact]
    public async Task A_file_in_the_Trash_can_still_have_its_thumbnail_chosen()
    {
        var id = await VideoAsync();
        await _f.Host.Trash.TrashAsync(id);
        var vm = await OpenAsync(id, new FrameMaker());

        vm.Position = 9_000;
        await vm.Idle;
        await vm.UseCommand.ExecuteAsync(null);

        Assert.Equal("9000", ThumbTime());
    }

    [AvaloniaFact]
    public async Task Frames_with_tiny_delays_are_timed_as_they_play()
    {
        var maker = new FrameMaker { Delays = [10, 0, 5] };
        var vm = await OpenAsync(await AnimationAsync(), maker);

        vm.Position = 2;
        await vm.Idle;
        await vm.UseCommand.ExecuteAsync(null);

        Assert.Equal([0L, 200L], maker.Times);
        Assert.Equal("200", ThumbTime());
    }

    [AvaloniaFact]
    public async Task Closing_while_the_choice_is_stored_waits_for_it()
    {
        var id = await VideoAsync();
        var maker = new FrameMaker();
        var vm = await OpenAsync(id, maker);
        var hold = new TaskCompletionSource();
        maker.Hold = hold;
        var use = vm.UseCommand.ExecuteAsync(null);
        await UntilAsync(() => maker.Calls.Any(c => c.MaxSide == ThumbSpec.SmallSide), "the new thumbnail");

        var closing = vm.CloseAsync();
        hold.SetResult();
        await closing.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await use;

        Assert.NotEqual("null", ThumbTime());
        Assert.Empty(_f.Toasts.Shown);
    }

    [AvaloniaFact]
    public async Task Closing_cancels_the_preview_and_closes_the_window()
    {
        var maker = new FrameMaker();
        var delay = new HeldDelay();
        var vm = await OpenAsync(await VideoAsync(), maker, delay);
        maker.Hold = new TaskCompletionSource();
        vm.Position = 10_000;
        delay.Release();
        await UntilAsync(() => maker.Times.Count == 2, "the render");
        var closed = 0;
        vm.CloseRequested += () => closed++;

        var closing = vm.CloseAsync();

        Assert.False(closing.IsCompleted);   // the decode in hand is awaited
        Assert.True(maker.Tokens[1].IsCancellationRequested);
        maker.Hold.SetResult();
        await closing;
        Assert.Equal(1, closed);
        Assert.Null(vm.Preview);
        Assert.False(vm.ResetCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task Closing_the_library_closes_the_open_window()
    {
        await AnimationAsync();
        var dialogs = new FakeDialogService();
        using var shell = UiTestHarness.Shell(_f.Ui.AppSettings, dialogs: dialogs);
        shell.OpenForTests = (_, _, _) => Task.FromResult(_f.Host);
        await shell.OpenLibraryAsync(new HostOpenRequest(_f.Host.Session.Layout.LibraryRoot, Create: false));
        var page = (LibraryPageViewModel)shell.CurrentPage!;
        var grid = page.Grid!;
        grid.Selection.Source = grid.Items;
        await UntilAsync(() => grid.Items.Count == 1, "the file");
        var tile = grid.Items[0];
        grid.Tiles.Realized(tile);
        await UntilAsync(() => tile.Info is not null, "what the file is");
        grid.Selection.Select(0);
        var window = new TaskCompletionSource();
        dialogs.MakeThumbnailDialog = vm =>
        {
            vm.CloseRequested += window.SetResult;
            return window.Task;
        };
        grid.MakeThumbnailCommand.Execute(null);
        Assert.NotNull(page.MakeThumbnail);

        await shell.CloseLibraryAsync();

        Assert.True(window.Task.IsCompletedSuccessfully);
        await UntilAsync(() => page.MakeThumbnail is null, "the window's end");
    }

    [AvaloniaFact]
    public async Task Menu_only_for_video_and_animation()
    {
        _f = await CheckFixture.CreateAsync();
        await SeedAsync(_f.Host, 7);
        await _f.SqlAsync("""
            UPDATE files SET mime='video/mp4', decode_state='ok', frame_count=NULL WHERE id=1;
            UPDATE files SET mime='image/gif', decode_state='ok', frame_count=3 WHERE id=2;
            UPDATE files SET mime='image/gif', decode_state='ok', frame_count=1 WHERE id=3;
            UPDATE files SET mime='image/png', decode_state='ok', frame_count=1 WHERE id=4;
            UPDATE files SET mime='video/mp4', decode_state='quarantined' WHERE id=5;
            UPDATE files SET mime='video/mp4', decode_state='unsupported' WHERE id=6;
            UPDATE files SET mime='image/png', decode_state='ok', frame_count=3 WHERE id=7;   -- an APNG: only its first picture can be read
            """);
        var ui = Ui(AvaloniaUiDispatcher.Instance, _f.Tmp) with { Toasts = _f.Toasts };
        var grid = new GridViewModel(_f.Host, ui);
        var view = new ResultsGrid { DataContext = grid };
        var window = new Window { Width = 900, Height = 600, Content = view };
        window.Show();
        try
        {
            await grid.RunAsync(new SearchRequest(new AndNode([]), LibraryView.All, SortOrder.Default));
            FileTile[] Shown() => [.. view.GetVisualDescendants().OfType<ListBoxItem>().Select(i => i.DataContext).OfType<FileTile>()];
            await UntilAsync(() => Shown() is { Length: 7 } tiles && tiles.All(t => t.Info is not null), "the tiles");
            var list = view.FindControl<ListBox>("Tiles")!;
            var menu = list.ContextMenu!;
            var item = menu.Items.OfType<MenuItem>().Single(m => m.Name == "MakeThumbnailMenuItem");
            var offered = new List<long>();
            for (var i = 0; i < grid.Items.Count; i++)
            {
                grid.Selection.Clear();
                grid.Selection.Select(i);
                list.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
                Dispatcher.UIThread.RunJobs();
                if (item.IsVisible) offered.Add(grid.Items.IdAt(i));
                menu.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.Equal([1L, 2L], offered.Order());

            grid.Selection.Clear();
            grid.Selection.Select(0);
            grid.Selection.Select(1);
            list.RaiseEvent(new Avalonia.Input.ContextRequestedEventArgs());
            Dispatcher.UIThread.RunJobs();
            Assert.False(item.IsVisible);   // one file at a time
            menu.Close();

            var asked = new List<long>();
            grid.MakeThumbnailRequested += asked.Add;
            grid.Selection.Clear();
            grid.Selection.Select(Enumerable.Range(0, 7).First(i => grid.Items.IdAt(i) == 1));
            using (await _f.Host.Session.Maintenance.EnterExclusiveAsync(Ct))
            {
                grid.MakeThumbnailCommand.Execute(null);
            }

            Assert.Empty(asked);
            Assert.Equal(Strings.ToastLibraryBusy, _f.Toasts.Shown.Single().Text);
            grid.MakeThumbnailCommand.Execute(null);
            Assert.Equal([1L], asked);
        }
        finally
        {
            await grid.CloseAsync();
            window.Close();
        }
    }

    private sealed class CountingMarker : IDecodeMarker
    {
        public int Entered { get; private set; }

        public IDisposable Enter(string key)
        {
            Entered++;
            return new Exit();
        }

        private sealed class Exit : IDisposable
        {
            public void Dispose()
            {
            }
        }
    }
}

/// <summary>Answers a picture whose width says which time it is; records the calls and can hold them back (ignoring cancellation).</summary>
internal sealed class FrameMaker : IThumbnailMaker
{
    private readonly ConcurrentQueue<(long? AtMs, int MaxSide, CancellationToken Token)> _calls = new();

    public TaskCompletionSource? Hold { get; set; }

    public Func<long?, EncodedThumb?>? Result { get; set; }

    public IReadOnlyList<int>? Delays { get; set; }

    public IReadOnlyList<(long? AtMs, int MaxSide)> Calls => [.. _calls.Select(c => (c.AtMs, c.MaxSide))];

    public IReadOnlyList<long> Times => [.. _calls.Where(c => c.MaxSide == ThumbSpec.LargeSide).Select(c => c.AtMs!.Value)];

    public IReadOnlyList<CancellationToken> Tokens => [.. _calls.Select(c => c.Token)];

    public static int WidthFor(long atMs) => 16 + (int)(atMs / 1000);

    public async Task<EncodedThumb?> MakeAsync(string path, FileType type, int maxSide, long? atMs, CancellationToken ct)
    {
        _calls.Enqueue((atMs, maxSide, ct));
        if (Hold is { } hold) await hold.Task;
        if (Result is { } result) return result(atMs);
        var width = WidthFor(atMs ?? 0);
        return new EncodedThumb(FakeTileSource.Webp(width, 16), width, 16);
    }

    public Task<IReadOnlyList<int>?> ReadFrameDelaysAsync(string path, FileType type, CancellationToken ct) => Task.FromResult(Delays);
}

/// <summary>A delay that ends when the test says so (or when cancelled).</summary>
internal sealed class HeldDelay
{
    private readonly List<(TimeSpan Span, CancellationToken Token, TaskCompletionSource Done)> _waits = [];

    public IReadOnlyList<(TimeSpan Span, CancellationToken Token)> Waits => [.. _waits.Select(w => (w.Span, w.Token))];

    public Task Wait(TimeSpan span, CancellationToken ct)
    {
        var done = new TaskCompletionSource();
        ct.Register(() => done.TrySetCanceled(ct));
        _waits.Add((span, ct, done));
        return done.Task;
    }

    public void Release()
    {
        foreach (var wait in _waits.ToArray()) wait.Done.TrySetResult();
    }
}
