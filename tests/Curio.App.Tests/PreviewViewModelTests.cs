using Avalonia.Headless.XUnit;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Queries;

namespace Curio.App.Tests;

/// <summary>What the preview shows and when it reads it, over fake reads and a wait the test ends.</summary>
public sealed class PreviewViewModelTests
{
    private readonly List<(long Id, ThumbKind Kind)> _asked = [];
    private readonly List<TaskCompletionSource> _waits = [];
    private readonly List<TimeSpan> _waited = [];
    private readonly List<object> _released = [];
    private readonly Dictionary<long, TaskCompletionSource> _held = [];
    private Func<long, TileInfo> _info = id => Info(id);
    private Func<long, ThumbKind, bool> _has = (_, _) => true;

    private static TileInfo Info(long id, DecodeState state = DecodeState.Ok, string mime = "image/png") =>
        new(id, mime, "png", 4000, 3000, null, 1, state, "inbox", $"file{id}.png");

    private PreviewViewModel Preview()
    {
        var ui = new UiContext(ImmediateUiDispatcher.Instance, new FakeDialogService(), new FakeToastService(),
            new AppSettingsStore(Path.Combine(Path.GetTempPath(), "curio-unused-settings.json")))
        {
            Delay = (time, ct) =>
            {
                var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                ct.Register(() => wait.TrySetCanceled(ct));
                lock (_waits)
                {
                    _waited.Add(time);
                    _waits.Add(wait);
                }

                return wait.Task;
            },
        };
        return new PreviewViewModel(ui, (id, _) => Task.FromResult<TileInfo?>(_info(id)), async (id, kind, _) =>
        {
            lock (_asked) _asked.Add((id, kind));
            if (_held.TryGetValue(id, out var gate)) await gate.Task;
            var side = kind == ThumbKind.T256 ? 64 : 192;
            return _has(id, kind) ? new EncodedThumb(FakeTileSource.Webp(side, side * 3 / 4), side, side * 3 / 4) : null;
        }) { Release = b => { _released.Add(b); b.Dispose(); } };
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        var start = Environment.TickCount64;
        while (!condition())
        {
            Assert.True(Environment.TickCount64 - start < 30_000, "timed out");
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private void EndWait()
    {
        lock (_waits) _waits[^1].TrySetResult();
    }

    // The selection has rested: the wait for the large picture of the file shown last.
    private void EndRest()
    {
        lock (_waits) _waits[_waited.LastIndexOf(TimeSpan.FromMilliseconds(150))].TrySetResult();
    }

    private ThumbKind[] AskedOf(long id)
    {
        lock (_asked) return [.. _asked.Where(a => a.Id == id).Select(a => a.Kind)];
    }

    [AvaloniaFact]
    public async Task The_small_picture_shows_before_the_large_one()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        var small = vm.Picture!;
        Assert.Equal(64, small.PixelSize.Width);
        Assert.Equal(PreviewState.One, vm.State);
        Assert.Equal("file1.png", vm.FileName);
        Assert.Equal(4000, vm.LongestSide);
        Assert.Equal([ThumbKind.T256], AskedOf(1));
        Assert.Equal(TimeSpan.FromMilliseconds(150), Assert.Single(_waited));

        EndWait();
        await UntilAsync(() => vm.Picture!.PixelSize.Width == 192);
        Assert.Same(small, Assert.Single(_released));
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_late_picture_of_another_file_is_dropped()
    {
        var vm = Preview();
        var gate = _held[1] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Show([1], 1);
        await UntilAsync(() => AskedOf(1).Length == 1);
        vm.Show([2], 2);
        await UntilAsync(() => vm.Picture is not null);
        var second = vm.Picture;

        gate.SetResult();
        Assert.Same(second, vm.Picture);
        EndRest();
        await vm.Idle;
        Assert.Equal(192, vm.Picture!.PixelSize.Width);
        Assert.Equal("file2.png", vm.FileName);
        Assert.Equal([ThumbKind.T256], AskedOf(1));
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task The_name_and_picture_change_together()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        var first = vm.Picture;
        _held[2] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Show([2], 2);
        await UntilAsync(() => AskedOf(2).Length == 1);
        Assert.Equal("file1.png", vm.FileName);
        Assert.Same(first, vm.Picture);
        Assert.Empty(_released);

        var seen = new List<(string?, bool)>();
        vm.PropertyChanged += (_, _) => seen.Add((vm.FileName, ReferenceEquals(vm.Picture, first)));
        _held[2].SetResult();
        await UntilAsync(() => vm.Picture is not null && !ReferenceEquals(vm.Picture, first));
        Assert.Equal("file2.png", vm.FileName);
        Assert.Contains(first!, _released);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_picture_that_takes_long_leaves_the_mat_under_the_new_name()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        _held[2] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Show([2], 2);
        await UntilAsync(() => AskedOf(2).Length == 1 && _waited[^1] == TimeSpan.FromMilliseconds(100));

        EndWait();
        await UntilAsync(() => vm.FileName == "file2.png");
        Assert.Null(vm.Picture);
        Assert.Single(_released);

        _held[2].SetResult();
        await UntilAsync(() => vm.Picture is not null);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Holding_an_arrow_key_asks_for_no_large_pictures()
    {
        var vm = Preview();
        for (var id = 1; id <= 8; id++)
        {
            vm.Show([id], id);
            await UntilAsync(() => vm.FileName == $"file{id}.png" && vm.Picture is not null);
        }

        Assert.DoesNotContain(_asked, a => a.Kind == ThumbKind.T768);
        EndRest();
        await UntilAsync(() => AskedOf(8).Contains(ThumbKind.T768));
        Assert.Single(_asked, a => a.Kind == ThumbKind.T768);
        await vm.CloseAsync();
    }

    [AvaloniaTheory]
    [InlineData(DecodeState.Unsupported, "PlaceholderUnsupportedGeometry")]
    [InlineData(DecodeState.Quarantined, "PlaceholderQuarantinedGeometry")]
    [InlineData(DecodeState.Ok, "PlaceholderVideoGeometry")]
    public async Task A_file_without_a_picture_shows_its_icon(DecodeState state, string icon)
    {
        _info = id => Info(id, state, "video/mp4");
        _has = (_, _) => false;
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.PlaceholderIcon is not null);
        await vm.Idle;
        Assert.Equal(icon, vm.PlaceholderIcon);
        Assert.Null(vm.Picture);
        // One try: no endless retry.
        Assert.Equal(state == DecodeState.Ok ? 1 : 0, AskedOf(1).Length);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task The_same_file_shown_again_is_not_read_again_until_its_thumbnail_changes()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        EndWait();
        await UntilAsync(() => vm.Picture!.PixelSize.Width == 192);
        await vm.Idle;
        var shown = vm.Picture;

        _info = id => Info(id) with { Name = "renamed.png" };
        vm.Show([1], 1);
        await vm.Idle;
        Assert.Same(shown, vm.Picture);
        Assert.Equal("renamed.png", vm.FileName);
        Assert.Equal(2, AskedOf(1).Length);

        vm.Refresh(1);
        await UntilAsync(() => AskedOf(1).Length == 3);
        await UntilAsync(() => !ReferenceEquals(vm.Picture, shown));
        Assert.NotNull(vm.Picture);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Several_files_show_their_count_and_no_picture()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        vm.Show([.. Enumerable.Range(1, 40).Select(i => (long)i)], 1);
        Assert.Equal(PreviewState.Several, vm.State);
        Assert.Equal("40 files", vm.CountText);
        Assert.Null(vm.Picture);
        Assert.Null(vm.FileName);
        Assert.Empty(vm.Stack);

        vm.Show([], null);
        Assert.Equal(PreviewState.Nothing, vm.State);
        Assert.Null(vm.CountText);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task Closing_frees_the_pictures()
    {
        var vm = Preview();
        vm.Show([1], 1);
        await UntilAsync(() => vm.Picture is not null);
        var picture = vm.Picture!;

        await vm.CloseAsync();

        Assert.Null(vm.Picture);
        Assert.Same(picture, Assert.Single(_released));
        Assert.True(vm.Idle.IsCompleted);
        vm.Show([2], 2);
        Assert.Empty(AskedOf(2));
    }

    [AvaloniaFact]
    public async Task Off_screen_nothing_is_rendered_and_coming_back_asks()
    {
        var vm = Preview();
        vm.IsOnScreen = false;
        vm.Show([1], 1);
        await vm.Idle;
        Assert.Empty(AskedOf(1));

        vm.IsOnScreen = true;
        await UntilAsync(() => vm.Picture is not null);
        Assert.Equal([ThumbKind.T256], AskedOf(1));

        // Leaving while the selection rests: no large one.
        vm.IsOnScreen = false;
        EndWait();
        await vm.Idle;
        Assert.Equal([ThumbKind.T256], AskedOf(1));

        vm.IsOnScreen = true;
        await UntilAsync(() => AskedOf(1).Length == 2);
        EndWait();
        await UntilAsync(() => vm.Picture?.PixelSize.Width == 192);
        Assert.Equal(ThumbKind.T768, AskedOf(1)[^1]);
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_stack_of_three_however_many_are_selected()
    {
        var vm = Preview();
        vm.Show([.. Enumerable.Range(1, 100_000).Select(i => (long)i)], 1);
        await UntilAsync(() => vm.Stack.Count == 3);
        lock (_asked) Assert.Equal([(1L, ThumbKind.T256), (2L, ThumbKind.T256), (3L, ThumbKind.T256)], _asked);
        Assert.Equal("100,000 files", vm.CountText);

        // Another file added after them: the same three stay.
        var stack = vm.Stack;
        vm.Show([1, 2, 3], 1);
        await vm.Idle;
        Assert.Same(stack, vm.Stack);
        Assert.Equal("3 files", vm.CountText);
        lock (_asked) Assert.Equal(3, _asked.Count);

        vm.Show([], null);
        Assert.Empty(vm.Stack);
        Assert.All(stack, b => Assert.Contains(b, _released));
        await vm.CloseAsync();
    }

    [AvaloniaFact]
    public async Task A_late_stack_is_dropped_and_files_without_a_picture_leave_an_icon()
    {
        var vm = Preview();
        var gate = _held[2] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Show([1, 2], 1);
        await UntilAsync(() => AskedOf(2).Length == 1);
        _has = (id, _) => id < 4;
        vm.Show([4, 5], 4);
        await UntilAsync(() => vm.PlaceholderIcon is not null);
        gate.SetResult();
        await vm.Idle;
        Assert.Empty(vm.Stack);
        Assert.Equal("2 files", vm.CountText);
        await vm.CloseAsync();
    }
}
