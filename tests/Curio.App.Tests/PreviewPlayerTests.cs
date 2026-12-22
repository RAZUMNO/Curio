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
    public void Still_while_scrolling_then_resumes()
    {
        var player = Player();
        var tile = Tile(1);
        player.Visible(tile);
        Settle();

        player.ScrollActivity();
        Assert.Null(tile.PreviewFrame);
        Tick();
        Assert.Null(tile.PreviewFrame);
        player.ScrollActivity();   // still scrolling: the 200 ms start again
        Tick();
        Assert.Null(tile.PreviewFrame);
        Tick();

        Assert.NotNull(tile.PreviewFrame);
    }

    [AvaloniaFact]
    public void No_loop_is_asked_for_while_scrolling()
    {
        var player = Player();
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
}
