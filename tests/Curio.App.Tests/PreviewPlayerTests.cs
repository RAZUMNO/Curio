using System.Runtime.InteropServices;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Data.Queries;

namespace Curio.App.Tests;

public class PreviewPlayerTests
{
    private readonly FakeLoopSource _source = new();
    private readonly ManualPlaybackClock _clock = new();
    private readonly QueuedUiDispatcher _ui = new();
    private readonly Queue<Func<Task>> _held = new();
    private bool _hold;

    private static readonly byte[] Four = Loops.Webp(64, 48, 100, 100, 100, 100);

    private PreviewPlayer Player(long budget = 64L << 20, byte[]? loop = null)
    {
        _source.Loop = _ => loop ?? Four;
        _source.Stored = _ => loop ?? Four;
        var player = new PreviewPlayer(_source, _ui, _clock, budget);
        // Work runs inline (nothing is left to a thread pool), except while a test holds it back.
        player.Work = work =>
        {
            if (!_hold) return work();
            var done = new TaskCompletionSource();
            _held.Enqueue(async () =>
            {
                await work();
                done.SetResult();
            });
            return done.Task;
        };
        return player;
    }

    private static FileTile Tile(long id, string mime = "image/gif", string ext = "gif", int frames = 4) => new(id)
    {
        Info = new TileInfo(id, mime, ext, 64, 48, mime.StartsWith("video", StringComparison.Ordinal) ? 5_000 : null, frames,
            DecodeState.Ok, "inbox"),
    };

    private void Tick(int times = 1)
    {
        for (var i = 0; i < times; i++)
        {
            _clock.Tick();
            _ui.RunAll();
        }
    }

    // Long enough for the tiles to have stayed visible and their loops to be read.
    private void Settle() => Tick(5);

    private void TickUntilShown(FileTile tile)
    {
        for (var i = 0; i < 20 && tile.PreviewFrame is null; i++) Tick();
        Assert.NotNull(tile.PreviewFrame);
    }

    private void RunHeld()
    {
        while (_held.TryDequeue(out var work)) work().GetAwaiter().GetResult();
        _ui.RunAll();
    }

    private static byte Shown(FileTile tile)
    {
        using var locked = Assert.IsType<WriteableBitmap>(tile.PreviewFrame).Lock();
        return Marshal.ReadByte(locked.Address);
    }

    [AvaloniaFact]
    public void Plays_only_visible_tiles()
    {
        var player = Player();
        var (seen, unseen) = (Tile(1), Tile(2));

        player.Visible(seen);
        Settle();

        Assert.NotNull(seen.PreviewFrame);
        Assert.Null(unseen.PreviewFrame);
        Assert.Equal([1L], _source.Calls.Select(c => c.Id));
    }

    [AvaloniaFact]
    public void A_tile_must_stay_visible_before_its_loop_is_asked_for()
    {
        var player = Player();
        var passing = Tile(1);

        player.Visible(passing);
        Tick(2);
        Assert.Empty(_source.Calls);
        player.Hidden(passing);
        Settle();

        Assert.Empty(_source.Calls);
        Assert.Equal(0, _clock.Running);
    }

    [AvaloniaTheory]
    [InlineData(PlayInGrid.Off, "")]
    [InlineData(PlayInGrid.GifsOnly, "1")]
    [InlineData(PlayInGrid.GifsAndVideos, "1,2,3")]
    public void Mode_filters_kinds(PlayInGrid mode, string asked)
    {
        var player = Player();
        player.Mode = mode;
        FileTile[] tiles =
        [
            Tile(1), Tile(2, "image/webp", "webp"), Tile(3, "video/mp4", "mp4", frames: 100),
            Tile(4, "image/png", "png", frames: 1), Tile(5, frames: 1),
            new(6) { Info = new TileInfo(6, "video/mp4", "mp4", 64, 48, 5_000, 100, DecodeState.Unsupported, "inbox") },
        ];

        foreach (var tile in tiles) player.Visible(tile);
        Settle();

        Assert.Equal(asked, string.Join(',', _source.Calls.Select(c => c.Id).Order()));
        Assert.Equal(asked.Length == 0 ? 0 : 1, _clock.Running);
    }

    [AvaloniaFact]
    public void A_tile_whose_information_arrives_late_still_plays()
    {
        var player = Player();
        var tile = new FileTile(1);
        player.Visible(tile);
        Settle();
        Assert.Equal(0, _clock.Running);

        tile.Info = Tile(1).Info;
        Settle();

        Assert.NotNull(tile.PreviewFrame);
    }

    [AvaloniaFact]
    public void Shared_timer_advances_frames()
    {
        var player = Player(loop: Loops.Webp(64, 48, 100, 200, 100));
        var (a, b) = (Tile(1), Tile(2));
        var drawn = 0;
        a.PropertyChanged += (_, e) => drawn += e.PropertyName == nameof(FileTile.PreviewFrame) ? 1 : 0;
        player.Visible(a);
        player.Visible(b);
        TickUntilShown(a);

        var seen = new List<byte> { Shown(a) };
        for (var i = 0; i < 6; i++)
        {
            Tick();
            seen.Add(Shown(a));
            Assert.Equal(Shown(a), Shown(b));
        }

        // 100 ms, 200 ms (two ticks), 100 ms, then from the start again: each frame's own delay.
        Assert.Equal([Loops.Level(0), Loops.Level(1), Loops.Level(1), Loops.Level(2), Loops.Level(0), Loops.Level(1), Loops.Level(1)], seen);
        Assert.Equal(1, _clock.Running);
        Assert.True(drawn >= 5, $"the view was told {drawn} times");   // once per new frame, so that it draws again
    }

    [AvaloniaFact]
    public void Skips_late_frames()
    {
        var player = Player(loop: Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100, 100, 100));
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);

        _hold = true;
        Tick();               // asks for frame 1, which is slow
        Tick(2);              // ticks while it decodes queue nothing
        Assert.Single(_held);
        Assert.Equal(Loops.Level(0), Shown(tile));
        _hold = false;
        RunHeld();
        Assert.Equal(Loops.Level(1), Shown(tile));

        Tick();               // the clock is at frame 4 now: frames 2 and 3 are passed over, not shown late
        Assert.Equal(Loops.Level(4), Shown(tile));
    }

    [AvaloniaFact]
    public void Playing_tiles_keep_playing_while_scrolling()
    {
        var player = Player(loop: Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100, 100, 100));
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);

        var seen = new List<byte>();
        for (var i = 0; i < 4; i++)
        {
            player.ScrollActivity();
            Assert.NotNull(tile.PreviewFrame);
            Tick();
            seen.Add(Shown(tile));
        }

        Tick(2);   // the scroll ends: no jump
        seen.Add(Shown(tile));

        Assert.Equal([Loops.Level(1), Loops.Level(2), Loops.Level(3), Loops.Level(4), Loops.Level(6)], seen);
    }

    private static readonly byte[] Eight = Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100, 100, 100);

    // A scroll that goes on for a while, then the 200 ms pause after it, at the end of which the clock is taken up again.
    private void ScrollFor(PreviewPlayer player, int ticks)
    {
        for (var i = 0; i < ticks; i++)
        {
            player.ScrollActivity();
            Tick();
        }
    }

    [AvaloniaFact]
    public void Without_playing_while_scrolling_a_tile_holds_its_picture_and_goes_on_after_the_pause()
    {
        var player = Player(loop: Eight);
        player.PlayWhileScrolling = false;
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);
        var (picture, decoded) = (tile.PreviewFrame, player.FramesDecoded);

        for (var i = 0; i < 5; i++)
        {
            player.ScrollActivity();
            Tick();
            Assert.Same(picture, tile.PreviewFrame);
            Assert.Equal(Loops.Level(0), Shown(tile));
        }

        Assert.Equal(decoded, player.FramesDecoded);
        Tick();   // 200 ms after the last scroll
        Assert.Equal(Loops.Level(0), Shown(tile));
        Tick();

        Assert.Equal(Loops.Level(1), Shown(tile));   // no catching up
        Assert.Equal(decoded + 1, player.FramesDecoded);
    }

    [AvaloniaFact]
    public void A_scroll_that_no_tick_saw_is_not_caught_up_on_either()
    {
        var player = Player(loop: Eight);
        player.PlayWhileScrolling = false;
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);

        player.ScrollActivity();
        _clock.Tick(400);   // the UI thread was busy: the first tick comes after the pause
        _ui.RunAll();
        Tick();

        Assert.Equal(Loops.Level(1), Shown(tile));
    }

    [AvaloniaFact]
    public void A_decode_in_flight_when_a_scroll_starts_leaves_the_picture_and_the_clock_alone()
    {
        var player = Player(loop: Eight);
        player.PlayWhileScrolling = false;
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);
        var decoded = player.FramesDecoded;
        _hold = true;
        Tick();   // asks for frame 1
        player.ScrollActivity();
        _hold = false;
        RunHeld();
        Assert.Equal(Loops.Level(0), Shown(tile));

        ScrollFor(player, 4);
        Assert.Equal(Loops.Level(0), Shown(tile));
        Tick(2);

        Assert.Equal(Loops.Level(1), Shown(tile));
        Assert.Equal(decoded + 1, player.FramesDecoded);   // the frame made meanwhile is used
        Tick();
        Assert.Equal(Loops.Level(2), Shown(tile));
    }

    [AvaloniaFact]
    public void A_first_frame_that_lands_during_a_scroll_is_shown_after_it()
    {
        var player = Player();
        player.PlayWhileScrolling = false;
        var tile = Tile(1);
        _hold = true;
        player.Visible(tile);
        Settle();   // the loop is being read

        player.ScrollActivity();
        _hold = false;
        RunHeld();
        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.FramesDecoded);
        Tick(2);   // the second is 200 ms after the scroll

        Assert.Equal(Loops.Level(0), Shown(tile));
    }

    [AvaloniaFact]
    public void Decodes_that_wait_for_a_turn_are_not_run_during_a_scroll()
    {
        var player = Player(loop: Eight);
        player.PlayWhileScrolling = false;
        FileTile[] tiles = [.. Enumerable.Range(1, 8).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);
        Tick(20);
        var before = tiles.Select(Shown).ToArray();
        var decoded = player.FramesDecoded;
        _hold = true;
        Tick();   // four run, four wait

        player.ScrollActivity();
        _hold = false;
        RunHeld();

        Assert.Equal(decoded + 4, player.FramesDecoded);
        Assert.Equal(before, tiles.Select(Shown));
        Tick(3);
        Assert.All(tiles.Zip(before), pair => Assert.NotEqual(pair.Second, Shown(pair.First)));
    }

    [AvaloniaFact]
    public void Switching_play_while_scrolling_applies_at_once()
    {
        var player = Player(loop: Eight);
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);
        ScrollFor(player, 1);
        Assert.Equal(Loops.Level(1), Shown(tile));

        player.PlayWhileScrolling = false;
        ScrollFor(player, 3);
        Assert.Equal(Loops.Level(1), Shown(tile));

        player.ScrollActivity();
        player.PlayWhileScrolling = true;
        ScrollFor(player, 1);
        Assert.Equal(Loops.Level(2), Shown(tile));
    }

    [AvaloniaFact]
    public void A_loop_read_before_a_scroll_starts_during_it()
    {
        var player = Player();
        var tile = Tile(1);
        _hold = true;
        player.Visible(tile);
        Settle();

        player.ScrollActivity();
        _hold = false;
        RunHeld();

        Assert.NotNull(tile.PreviewFrame);
    }

    [AvaloniaFact]
    public void A_scroll_is_over_after_the_pause_even_if_the_timer_stopped_meanwhile()
    {
        var player = Player();
        var gone = Tile(1);
        player.Visible(gone);
        Settle();
        player.ScrollActivity();
        player.Hidden(gone);
        Assert.Equal(0, _clock.Running);

        _clock.Tick(5_000);
        player.Visible(Tile(2));
        Settle();

        Assert.Equal(2, _source.Calls.Count);
    }

    [AvaloniaFact]
    public void A_tile_that_stays_in_view_during_a_scroll_gets_its_loop_and_plays()
    {
        var player = Player(loop: Eight);
        var tile = Tile(1);
        player.Visible(tile);

        ScrollFor(player, 2);
        Assert.Empty(_source.StoredCalls);   // not before it stayed for the dwell time
        ScrollFor(player, 1);
        Assert.Single(_source.StoredCalls);
        Assert.Empty(_source.Calls);   // a scroll only reads what is stored
        Assert.Equal(Loops.Level(0), Shown(tile));
        ScrollFor(player, 1);

        Assert.Equal(Loops.Level(1), Shown(tile));
    }

    [AvaloniaFact]
    public void Tiles_that_rush_past_in_a_fling_start_nothing()
    {
        var player = Player();
        FileTile[] before = [];
        for (var step = 0; step < 10; step++)
        {
            // Each row is in view for 200 ms, less than the dwell time.
            FileTile[] row = [.. Enumerable.Range(1, 4).Select(i => Tile((step * 4) + i))];
            foreach (var tile in before) player.Hidden(tile);
            foreach (var tile in row) player.Visible(tile);
            before = row;
            ScrollFor(player, 2);
        }

        Assert.Empty(_source.Calls);
        Assert.Empty(_source.StoredCalls);
    }

    [AvaloniaFact]
    public void A_scroll_over_files_without_a_stored_loop_makes_none_and_they_are_made_once_at_rest()
    {
        var player = Player();
        _source.Stored = _ => null;
        FileTile[] tiles = [.. Enumerable.Range(1, 10).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);

        ScrollFor(player, 20);
        Assert.Empty(_source.Calls);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), _source.StoredCalls.Order());   // each read once
        Assert.Equal(1, _clock.Running);
        Tick(10);

        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), _source.Calls.Select(c => c.Id).Order());
        Assert.All(tiles, t => Assert.NotNull(t.PreviewFrame));
    }

    [AvaloniaFact]
    public void Stored_loops_among_unmade_ones_play_during_the_scroll()
    {
        var player = Player();
        _source.Stored = id => id > 4 ? Four : null;   // the first four, as many as there are slots, are not made
        FileTile[] tiles = [.. Enumerable.Range(1, 8).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);

        ScrollFor(player, 6);

        Assert.All(tiles.Skip(4), t => Assert.NotNull(t.PreviewFrame));
        Assert.All(tiles.Take(4), t => Assert.Null(t.PreviewFrame));
        Assert.Empty(_source.Calls);
    }

    [AvaloniaFact]
    public void A_loop_being_made_when_a_scroll_starts_goes_on_and_holds_no_slot_of_the_stored_ones()
    {
        var player = Player();
        _source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);   // the making takes long
        var stills = false;
        player.HoldRequests = () => stills;
        foreach (var i in Enumerable.Range(1, 4)) player.Visible(Tile(i));
        Settle();
        Assert.Equal(4, _source.Calls.Count);
        var stored = Tile(5);
        player.Visible(stored);
        Settle();
        Assert.Empty(_source.StoredCalls);

        player.ScrollActivity();
        Tick();
        Assert.Equal([5L], _source.StoredCalls);
        Assert.NotNull(stored.PreviewFrame);

        stills = true;   // the scroll brought stills: they do not kill what is being made
        ScrollFor(player, 2);
        Assert.All(_source.Calls, c => Assert.False(c.Token.IsCancellationRequested));
        Assert.Equal(4, _source.Calls.Count);
    }

    [AvaloniaFact]
    public void Without_playing_while_scrolling_no_loop_is_asked_for_until_the_grid_rests()
    {
        var player = Player();
        player.PlayWhileScrolling = false;
        player.Visible(Tile(1));

        for (var i = 0; i < 10; i++)
        {
            player.ScrollActivity();
            Tick();
        }

        Assert.Empty(_source.Calls);
        Tick(3);
        Assert.Single(_source.Calls);
    }

    [AvaloniaFact]
    public void No_loop_is_asked_for_while_stills_are_loading()
    {
        var player = Player();
        var busy = true;
        player.HoldRequests = () => busy;
        player.Visible(Tile(1));

        Settle();
        Assert.Empty(_source.Calls);
        busy = false;
        Tick();

        Assert.Single(_source.Calls);
    }

    [AvaloniaFact]
    public void Few_requests_run_at_a_time_and_hiding_cancels_them()
    {
        var player = Player();
        _source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FileTile[] tiles = [.. Enumerable.Range(1, 100).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);

        Settle();
        Assert.Equal(4, _source.Calls.Count);

        foreach (var tile in tiles) player.Hidden(tile);
        Assert.All(_source.Calls, c => Assert.True(c.Token.IsCancellationRequested));
    }

    [AvaloniaFact]
    public void Stops_when_minimized()
    {
        var player = Player();
        var tile = Tile(1);
        player.Visible(tile);
        Settle();
        var before = Shown(tile);

        player.WindowMinimized = true;
        Assert.Equal(0, _clock.Running);
        Tick(3);
        Assert.Equal(before, Shown(tile));

        player.WindowMinimized = false;
        Assert.Equal(1, _clock.Running);
    }

    [AvaloniaFact]
    public void The_timer_stops_with_nothing_to_play()
    {
        var player = Player();
        Assert.Equal(0, _clock.Started);
        var still = Tile(1, frames: 1);
        player.Visible(still);
        Assert.Equal(0, _clock.Started);

        var tile = Tile(2);
        player.Visible(tile);
        Assert.Equal(1, _clock.Running);
        Settle();
        player.Hidden(tile);

        Assert.Equal(0, _clock.Running);
    }

    [AvaloniaTheory]
    [InlineData("none")]
    [InlineData("still")]
    [InlineData("damaged")]
    public void A_file_without_a_loop_is_not_asked_for_again_and_again(string what)
    {
        var player = Player();
        var bytes = what switch { "still" => Loops.Webp(64, 48, 100), "damaged" => new byte[] { 1, 2, 3, 4 }, _ => null };
        _source.Loop = _ => bytes;
        var tile = Tile(1);
        player.Visible(tile);

        Tick(30);

        Assert.Single(_source.Calls);
        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
        Assert.Equal(0, _clock.Running);

        // Scrolled away and back at once: not asked for either. A while later it is.
        player.Hidden(tile);
        player.Visible(tile);
        Tick(10);
        Assert.Single(_source.Calls);
        player.Hidden(tile);
        _clock.Tick(120_000);
        player.Visible(tile);
        Settle();
        Assert.Equal(2, _source.Calls.Count);
    }

    [AvaloniaFact]
    public void A_frame_that_cannot_be_decoded_stops_that_tile_quietly()
    {
        var player = Player(loop: Loops.Damaged(Four, frame: 2));
        var tile = Tile(1);
        player.Visible(tile);

        Tick(40);

        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
        Assert.Single(_source.Calls);
        Assert.Equal(0, _clock.Running);
    }

    [AvaloniaFact]
    public void Budget_caps_decoded_bytes()
    {
        var player = Player(loop: Loops.Webp(256, 256, 100, 100));
        FileTile[] tiles = [.. Enumerable.Range(1, 300).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);

        Tick(20);

        const long perTile = 256 * 256 * 4 * 2;   // the decoder's canvas and the bitmap on screen
        Assert.Equal(128 * perTile, player.DecodedBytes);
        Assert.True(player.DecodedBytes <= 64L << 20);
        Assert.Equal(128, tiles.Count(t => t.PreviewFrame is not null));
        // The tiles beyond the budget stay still and are not read over and over.
        Assert.InRange(_source.Calls.Count, 129, 132);

        foreach (var tile in tiles.Where(t => t.PreviewFrame is not null).Take(10).ToArray()) player.Hidden(tile);
        Tick(10);
        Assert.Equal(128 * perTile, player.DecodedBytes);   // the room goes to others
    }

    [AvaloniaFact]
    public void Hidden_tile_releases_buffer()
    {
        var player = Player();
        var tile = Tile(1);
        player.Visible(tile);
        Settle();
        Assert.Equal(64 * 48 * 4 * 2, player.DecodedBytes);

        player.Hidden(tile);

        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
    }

    [AvaloniaFact]
    public void A_tile_hidden_while_it_decodes_is_freed_when_the_decode_ends()
    {
        var player = Player();
        var tile = Tile(1);
        player.Visible(tile);
        Settle();
        _hold = true;
        Tick();
        Assert.Single(_held);

        player.Hidden(tile);
        Assert.Null(tile.PreviewFrame);
        Assert.Equal(64 * 48 * 4 * 2, player.DecodedBytes);   // the buffers are in use still, and counted
        _hold = false;
        RunHeld();

        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
    }

    [AvaloniaFact]
    public void A_tile_hidden_while_its_loop_is_read_gets_nothing()
    {
        var player = Player();
        var tile = Tile(1);
        _hold = true;
        player.Visible(tile);
        Settle();
        Assert.Single(_held);

        player.Hidden(tile);
        _hold = false;
        RunHeld();
        Tick(3);

        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
        Assert.Equal(0, _clock.Running);
    }

    [AvaloniaFact]
    public void Closing_while_a_decode_runs_waits_for_it_and_frees_everything()
    {
        var player = Player();
        var tile = Tile(1);
        player.Visible(tile);
        Settle();
        _hold = true;
        Tick();

        var closing = player.CloseAsync();
        Assert.False(closing.IsCompleted);
        Assert.Equal(0, _clock.Running);
        _hold = false;
        RunHeld();

        Assert.True(closing.IsCompletedSuccessfully);
        Assert.Equal(0, player.DecodedBytes);
        player.Visible(Tile(2));
        Tick(5);
        Assert.Single(_source.Calls);
    }

    [AvaloniaFact]
    public void Mode_change_applies_live()
    {
        var player = Player();
        var (gif, video) = (Tile(1), Tile(2, "video/mp4", "mp4", frames: 100));
        player.Visible(gif);
        player.Visible(video);
        Settle();
        Assert.NotNull(video.PreviewFrame);

        player.Mode = PlayInGrid.GifsOnly;
        Assert.Null(video.PreviewFrame);
        Assert.NotNull(gif.PreviewFrame);
        Assert.Equal(64 * 48 * 4 * 2, player.DecodedBytes);

        player.Mode = PlayInGrid.Off;
        Assert.Null(gif.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
        Assert.Equal(0, _clock.Running);

        player.Mode = PlayInGrid.GifsAndVideos;
        Settle();
        Assert.NotNull(gif.PreviewFrame);
        Assert.NotNull(video.PreviewFrame);
    }

    [AvaloniaFact]
    public void Reload_asks_again_for_the_files_that_had_no_loop()
    {
        var player = Player();
        _source.Loop = _ => null;
        var tile = Tile(1);
        player.Visible(tile);
        Settle();

        _source.Loop = _ => Four;
        player.Reload();
        Settle();

        Assert.NotNull(tile.PreviewFrame);
    }

    [AvaloniaFact]
    public void After_being_minimized_it_goes_on_from_the_frame_it_showed()
    {
        var player = Player(loop: Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100, 100, 100));
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);
        var decoded = player.FramesDecoded;

        player.WindowMinimized = true;
        _clock.Tick(5_050);
        player.WindowMinimized = false;
        Tick();

        Assert.Equal(Loops.Level(1), Shown(tile));
        Assert.Equal(decoded + 1, player.FramesDecoded);
    }

    [AvaloniaFact]
    public void A_decode_in_flight_across_a_pause_goes_on_from_the_frame_it_lands_on()
    {
        var player = Player(loop: Loops.Webp(64, 48, 100, 100, 100, 100, 100, 100, 100, 100));
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);
        _hold = true;
        Tick();               // asks for frame 1, which is slow

        player.WindowMinimized = true;
        _clock.Tick(5_050);
        player.WindowMinimized = false;
        Tick(5);              // still decoding
        _hold = false;
        RunHeld();
        Assert.Equal(Loops.Level(1), Shown(tile));
        Tick();

        Assert.Equal(Loops.Level(2), Shown(tile));   // not wherever the clock went while it decoded
    }

    [AvaloniaFact]
    public void Few_frames_are_decoded_at_a_time_and_every_tile_gets_its_turn()
    {
        var player = Player();
        FileTile[] tiles = [.. Enumerable.Range(1, 20).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);
        Tick(20);
        Assert.All(tiles, t => Assert.NotNull(t.PreviewFrame));
        var before = tiles.Select(Shown).ToArray();

        _hold = true;
        Tick();
        Assert.Equal(4, _held.Count);
        _hold = false;
        RunHeld();

        Assert.All(tiles.Zip(before), pair => Assert.NotEqual(pair.Second, Shown(pair.First)));
    }

    [AvaloniaFact]
    public void A_queued_decode_of_a_hidden_tile_frees_it_at_once()
    {
        var player = Player();
        FileTile[] tiles = [.. Enumerable.Range(1, 8).Select(i => Tile(i))];
        foreach (var tile in tiles) player.Visible(tile);
        Tick(20);
        _hold = true;
        Tick();

        foreach (var tile in tiles.Skip(4)) player.Hidden(tile);

        Assert.Equal(4 * 64 * 48 * 4 * 2, player.DecodedBytes);
        var closing = player.CloseAsync();
        _hold = false;
        RunHeld();
        Assert.True(closing.IsCompletedSuccessfully);
        Assert.Equal(0, player.DecodedBytes);
    }

    [AvaloniaFact]
    public void Buffers_that_cannot_be_allocated_give_that_tile_up()
    {
        var player = Player();
        player.Allocate = (_, _) => throw new InvalidOperationException("no surface");
        var tile = Tile(1);
        player.Visible(tile);

        Tick(20);

        Assert.Null(tile.PreviewFrame);
        Assert.Equal(0, player.DecodedBytes);
        Assert.Single(_source.Calls);
        Assert.Equal(0, _clock.Running);
    }

    [AvaloniaFact]
    public void Stills_that_start_loading_take_the_turn_of_a_loop_being_made()
    {
        var player = Player();
        _source.Gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var busy = false;
        player.HoldRequests = () => busy;
        player.Visible(Tile(1));
        Settle();
        var first = Assert.Single(_source.Calls);

        busy = true;
        Tick();
        Assert.True(first.Token.IsCancellationRequested);
        Tick(5);
        Assert.Single(_source.Calls);

        busy = false;
        Tick();
        Assert.Equal(2, _source.Calls.Count);
    }

    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_damaged_stored_loop_is_discarded_once(bool damagedFrame)
    {
        var player = Player();
        var bytes = damagedFrame ? Loops.Damaged(Four, frame: 2) : [1, 2, 3, 4];
        _source.Loop = _ => bytes;
        var tile = Tile(1);
        player.Visible(tile);
        Tick(40);
        Assert.Equal([1L], _source.Discarded);

        player.Hidden(tile);
        _clock.Tick(120_000);
        player.Visible(tile);
        Tick(40);

        Assert.Equal(2, _source.Calls.Count);
        Assert.Equal([1L], _source.Discarded);
    }

    [AvaloniaFact]
    public void The_test_loops_have_frames_that_build_on_earlier_ones()
    {
        using var data = SkiaSharp.SKData.CreateCopy(Four);
        using var codec = SkiaSharp.SKCodec.Create(data);

        Assert.Contains(codec.FrameInfo, f => f.RequiredFrame >= 0);
    }

    [AvaloniaFact]
    public void A_transparent_loop_keeps_its_transparency()
    {
        using var clear = NetVips.Image.Black(32, 32, bands: 4);
        using var solid = (clear + new[] { 200.0, 200.0, 200.0, 255.0 }).Cast(NetVips.Enums.BandFormat.Uchar);
        using var half = clear.Insert(solid.Crop(0, 0, 16, 32), 0, 0).Cast(NetVips.Enums.BandFormat.Uchar);
        using var stack = half.Join(half.Flip(NetVips.Enums.Direction.Horizontal), NetVips.Enums.Direction.Vertical)
            .Copy(interpretation: NetVips.Enums.Interpretation.Srgb);
        using var animated = stack.Mutate(m =>
        {
            m.Set(NetVips.GValue.GIntType, "page-height", 32);
            m.Set(NetVips.GValue.ArrayIntType, "delay", new[] { 100, 100 });
        });
        var player = Player(loop: animated.WebpsaveBuffer(lossless: true));
        var tile = Tile(1);
        player.Visible(tile);
        TickUntilShown(tile);

        for (var frame = 0; frame < 2; frame++)
        {
            using (var locked = Assert.IsType<WriteableBitmap>(tile.PreviewFrame).Lock())
            {
                var (left, right) = (Marshal.ReadByte(locked.Address + 3), Marshal.ReadByte(locked.Address + (31 * 4) + 3));
                Assert.Equal(frame == 0 ? ((byte)255, (byte)0) : ((byte)0, (byte)255), (left, right));
            }

            Tick();
        }
    }

    [AvaloniaFact]
    public async Task Frames_are_decoded_off_the_UI_thread_and_random_showing_and_hiding_frees_everything()
    {
        _source.Loop = _ => Four;
        var player = new PreviewPlayer(_source, _ui, _clock);
        var onUi = 0;
        var off = 0;
        player.Decoding = () =>
        {
            if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Interlocked.Increment(ref onUi);
            else Interlocked.Increment(ref off);
        };
        var random = new Random(7);
        FileTile[] tiles = [.. Enumerable.Range(1, 30).Select(i => Tile(i))];
        for (var i = 0; i < 600; i++)
        {
            var tile = tiles[random.Next(tiles.Length)];
            if (random.Next(3) == 0) player.Hidden(tile);
            else player.Visible(tile);
            if (i % 3 == 0) Tick();
            if (i % 50 == 0) await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        for (var i = 0; i < 200 && Volatile.Read(ref off) == 0; i++)
        {
            Tick();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        var closing = player.CloseAsync();
        var until = Environment.TickCount64 + 30_000;
        while (!closing.IsCompleted && Environment.TickCount64 < until)
        {
            _ui.RunAll();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        await closing;
        _ui.RunAll();

        Assert.Equal(0, onUi);
        Assert.True(off > 0);
        Assert.Equal(0, player.DecodedBytes);
    }

    [AvaloniaFact]
    public void A_full_budget_takes_the_next_tile_once_the_released_buffers_are_free()
    {
        var player = Player(budget: 64 * 48 * 4 * 2);
        var (first, second) = (Tile(1), Tile(2));
        player.Visible(first);
        Settle();
        _hold = true;
        Tick();
        player.Hidden(first);
        _hold = false;
        player.Visible(second);
        Tick(10);
        Assert.Null(second.PreviewFrame);
        Assert.Equal(64 * 48 * 4 * 2, player.DecodedBytes);

        RunHeld();
        Tick(10);

        Assert.NotNull(second.PreviewFrame);
    }
}
