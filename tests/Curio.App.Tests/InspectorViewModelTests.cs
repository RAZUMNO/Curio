using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Import;
using Curio.Data.Queries;
using static Curio.App.Tests.SearchTestSupport;

namespace Curio.App.Tests;

/// <summary>The clipboard the test reads.</summary>
internal sealed class FakeClipboardText : IClipboardText
{
    public List<string> Texts { get; } = [];

    public Exception? Error { get; set; }

    public Task SetTextAsync(string text)
    {
        if (Error is not null) return Task.FromException(Error);
        Texts.Add(text);
        return Task.CompletedTask;
    }

    /// <summary>What a paste reads.</summary>
    public string? Text { get; set; }

    /// <summary>Set to hold a paste's reading until the test completes it.</summary>
    public TaskCompletionSource<string?>? Held { get; set; }

    public Task<string?> GetTextAsync() =>
        Error is not null ? Task.FromException<string?>(Error) : Held?.Task ?? Task.FromResult(Text);
}

public sealed class InspectorViewModelTests
{
    private static readonly TimeZoneInfo PlusTwo = TimeZoneInfo.CreateCustomTimeZone("p2", TimeSpan.FromHours(2), "p2", "p2");

    private readonly FakeToastService _toasts = new();
    private readonly FakeClipboardText _clipboard = new();
    private readonly Dictionary<long, FileDetails?> _files = [];

    internal static FileDetails File(long id = 1, string mime = "image/png", string ext = "png", long size = 1000, int? width = 640,
        int? height = 480, long? duration = null, int? frames = 1, bool? audio = null, string status = "inbox",
        DecodeState state = DecodeState.Ok, IReadOnlyList<FileName>? names = null, IReadOnlyList<FileHashRow>? hashes = null) =>
        new(id, mime, ext, size, width, height, duration, frames, audio, 0, 3_600_000, status, state, names ?? [], hashes ?? []);

    private InspectorViewModel Inspector(Func<long, CancellationToken, Task<FileDetails?>>? details = null,
        Func<IReadOnlyList<long>, CancellationToken, Task<long>>? total = null)
    {
        var ui = new UiContext(ImmediateUiDispatcher.Instance, new FakeDialogService(), _toasts,
            new AppSettingsStore(Path.Combine(Path.GetTempPath(), "curio-unused-settings.json"))) { ClipboardText = _clipboard };
        return new InspectorViewModel(ui, details ?? ((id, _) => Task.FromResult(_files.GetValueOrDefault(id))),
            total ?? ((ids, _) => Task.FromResult(ids.Count * 1024L)), PlusTwo);
    }

    private async Task<InspectorViewModel> ShowingAsync(FileDetails file)
    {
        _files[file.Id] = file;
        var vm = Inspector();
        vm.Show([file.Id], file.Id);
        await vm.Idle;
        return vm;
    }

    private static string? Row(InspectorViewModel vm, string label) => vm.Rows.Concat(vm.MoreRows).SingleOrDefault(r => r.Label == label)?.Value;

    private static string Format(string format, params object[] args) => string.Format(CultureInfo.CurrentCulture, format, args);

    [Theory]
    [InlineData(512, 0.5, "KB")]
    [InlineData(1536, 1.5, "KB")]
    [InlineData(1048575, 1024.0, "KB")]
    [InlineData(1048576, 1.0, "MB")]
    [InlineData(5767168, 5.5, "MB")]
    [InlineData(1073741824, 1.0, "GB")]
    [InlineData(2684354560, 2.5, "GB")]
    public async Task Formats_sizes(long size, double value, string unit)
    {
        var vm = await ShowingAsync(File(size: size));

        var format = unit == "KB" ? Strings.InspectorSizeKb : unit == "MB" ? Strings.InspectorSizeMb : Strings.InspectorSizeGb;
        Assert.Equal(Format(format, value), Row(vm, Strings.InspectorSize));
        Assert.EndsWith(value.ToString("N1", CultureInfo.CurrentCulture) + " " + unit, Row(vm, Strings.InspectorSize));
    }

    [Theory]
    [InlineData(999, "0:00")]
    [InlineData(83_000, "1:23")]
    [InlineData(3_723_000, "1:02:03")]
    public async Task Formats_durations(long ms, string text)
    {
        var vm = await ShowingAsync(File(mime: "video/mp4", ext: "mp4", duration: ms, frames: null, audio: true));

        Assert.Equal(text, Row(vm, Strings.InspectorDuration));
    }

    [Fact]
    public async Task A_video_shows_type_dimensions_audio_and_no_frame_count_it_has_not()
    {
        var vm = await ShowingAsync(File(mime: "video/mp4", ext: "mp4", width: 1920, height: 1080, duration: 5000, frames: null, audio: false));

        Assert.True(vm.HasFile);
        Assert.Null(vm.Message);
        Assert.Equal(Format(Strings.InspectorTypeVideo, "MP4"), Row(vm, Strings.InspectorType));
        Assert.Equal(Format(Strings.InspectorDimensionsValue, 1920, 1080), Row(vm, Strings.InspectorDimensions));
        Assert.Equal(Strings.CommonNo, Row(vm, Strings.InspectorAudio));
        Assert.Null(Row(vm, Strings.InspectorFrames));
    }

    [Theory]
    [InlineData("image/png", "png", 1, "Image")]
    [InlineData("image/gif", "gif", 12, "Animation")]
    [InlineData("image/svg+xml", "svg", null, "Vector")]
    [InlineData("video/webm", "webm", null, "Video")]
    [InlineData("application/octet-stream", "bin", null, "Other")]
    public async Task Type_names_the_format_and_kind(string mime, string ext, int? frames, string kind)
    {
        var vm = await ShowingAsync(File(mime: mime, ext: ext, frames: frames));

        var format = kind switch
        {
            "Image" => Strings.InspectorTypeImage,
            "Animation" => Strings.InspectorTypeAnimation,
            "Vector" => Strings.InspectorTypeVector,
            "Video" => Strings.InspectorTypeVideo,
            _ => Strings.InspectorTypeOther,
        };
        Assert.Equal(Format(format, ext.ToUpperInvariant()), Row(vm, Strings.InspectorType));
        Assert.Equal(frames > 1 ? "12" : null, Row(vm, Strings.InspectorFrames));
    }

    [Fact]
    public async Task Missing_values_have_no_row()
    {
        var vm = await ShowingAsync(File(width: null, height: null, frames: null));

        Assert.Equal(
            [Strings.InspectorType, Strings.InspectorSize, Strings.InspectorImported, Strings.InspectorStatus, Strings.InspectorModified],
            vm.Rows.Concat(vm.MoreRows).Select(r => r.Label));
    }

    [Fact]
    public async Task Local_times()
    {
        var vm = await ShowingAsync(File());

        Assert.Equal(new DateTime(1970, 1, 1, 2, 0, 0).ToString("g", CultureInfo.CurrentCulture), Row(vm, Strings.InspectorImported));
        Assert.Equal(new DateTime(1970, 1, 1, 3, 0, 0).ToString("g", CultureInfo.CurrentCulture), Row(vm, Strings.InspectorModified));
    }

    [Theory]
    [InlineData("inbox")]
    [InlineData("archived")]
    [InlineData("trashed")]
    public async Task Status_in_words(string status)
    {
        var vm = await ShowingAsync(File(status: status));

        var text = status == "inbox" ? Strings.InspectorStatusInbox
            : status == "archived" ? Strings.InspectorStatusArchived : Strings.InspectorStatusTrashed;
        Assert.Equal(text, Row(vm, Strings.InspectorStatus));
    }

    [Fact]
    public async Task Decode_state_texts()
    {
        Assert.Null((await ShowingAsync(File())).DecodeNote);
        Assert.Equal("Curio can't show this format yet", (await ShowingAsync(File(state: DecodeState.Unsupported))).DecodeNote);
        Assert.Equal("This file crashed the image decoder; it is not opened again",
            (await ShowingAsync(File(state: DecodeState.Quarantined))).DecodeNote);
    }

    [Fact]
    public async Task Names_are_sanitized_and_the_real_type_shows_when_it_differs()
    {
        var vm = await ShowingAsync(File(names:
        [
            new FileName("cat\u202Egnp.PNG", "import", 1), new FileName("setup.exe", "download", 2),
            new FileName("noext", "import", 3), new FileName("\u202E\u200F", "import", 4),
        ]));

        Assert.True(vm.HasNames);
        var real = Format(Strings.InspectorRealType, "png");
        Assert.Equal(["catgnp.PNG", "setup.exe", "noext", Strings.CommonNoName], vm.Names.Select(n => n.Name));
        Assert.Equal([null, real, real, real], vm.Names.Select(n => n.RealType));
    }

    [Fact]
    public async Task Hash_rows_say_algorithm_short_hex_and_status()
    {
        var hex = new string('a', 12) + new string('b', 52);
        var vm = await ShowingAsync(File(hashes:
        [
            new FileHashRow("sha256", hex, "in_library", false), new FileHashRow("md5", hex, "same_pixels", false),
            new FileHashRow("pixel", hex, "replaced", true), new FileHashRow("sha256", hex, "deleted", false),
            new FileHashRow("sha256", hex, "ignored", false),
        ]));

        Assert.True(vm.HasHashes);
        Assert.Equal(
            [Strings.InspectorHashSha256, Strings.InspectorHashMd5, Strings.InspectorHashPixel, Strings.InspectorHashSha256, Strings.InspectorHashSha256],
            vm.Hashes.Select(h => h.Algorithm));
        Assert.Equal(
            [Strings.InspectorHashThisFile, Strings.InspectorHashSamePixels, Strings.InspectorHashReplaced, Strings.InspectorHashDeleted, Strings.InspectorHashSkipped],
            vm.Hashes.Select(h => h.Status));
        Assert.All(vm.Hashes, h => Assert.Equal(("aaaaaaaaaaaa", hex), (h.ShortHex, h.Hex)));
    }

    [Fact]
    public async Task Copy_hash_copies_full_hex()
    {
        var hex = new string('c', 64);
        var vm = await ShowingAsync(File(hashes: [new FileHashRow("sha256", hex, "in_library", false)]));

        await vm.Hashes[0].CopyCommand.ExecuteAsync(null);

        Assert.Equal([hex], _clipboard.Texts);
        Assert.Empty(_toasts.Shown);
    }

    [Fact]
    public async Task A_copy_that_fails_says_so()
    {
        var vm = await ShowingAsync(File(hashes: [new FileHashRow("sha256", "ab", "in_library", false)]));
        _clipboard.Error = new InvalidOperationException("busy");

        await vm.Hashes[0].CopyCommand.ExecuteAsync(null);

        Assert.Equal(Strings.ToastCopyFailed, Assert.Single(_toasts.Shown).Text);
    }

    [Fact]
    public async Task The_facts_of_the_file_before_stay_until_the_new_ones_are_read_but_copy_nothing()
    {
        _files[1] = File(1, hashes: [new FileHashRow("sha256", "ab", "in_library", false)]);
        var held = new TaskCompletionSource<FileDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Inspector((id, _) => id == 1 ? Task.FromResult(_files[1]) : held.Task);
        vm.Show([1], 1);
        await vm.Idle;
        var copy = vm.Hashes[0].CopyCommand;
        var rows = vm.Rows;

        vm.Show([2], 2);

        Assert.Same(rows, vm.Rows);
        Assert.True(vm.HasFile);
        await copy.ExecuteAsync(null);
        Assert.Empty(_clipboard.Texts);
        held.SetResult(File(2, size: 4096));
        await vm.Idle;
        Assert.NotSame(rows, vm.Rows);
    }

    [Fact]
    public async Task Nothing_selected_shows_the_empty_text_even_with_a_focused_tile()
    {
        var vm = await ShowingAsync(File());

        vm.Show([], 1);

        Assert.Equal(Strings.InspectorEmpty, vm.Message);
        Assert.False(vm.HasFile);
        Assert.Empty(vm.Rows);
        Assert.False(vm.HasNames);
    }

    [Fact]
    public async Task Multi_selection_total()
    {
        var asked = new List<int>();
        var gate = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Inspector(total: (ids, _) =>
        {
            asked.Add(ids.Count);
            return gate.Task;
        });

        vm.Show([1, 2, 3], 2);

        Assert.Equal(Format(Strings.InspectorSelected, 3), vm.Message);
        Assert.Null(vm.TotalText);
        Assert.False(vm.HasFile);

        vm.Show([1, 2, 3], 3);   // the same selection is not summed again
        gate.SetResult(5 * 1024 * 1024);
        await vm.Idle;

        Assert.Equal(Format(Strings.InspectorTotalSize, Format(Strings.InspectorSizeMb, 5.0)), vm.TotalText);
        Assert.Equal([3], asked);
    }

    [Fact]
    public async Task Stale_load_is_ignored()
    {
        var first = new TaskCompletionSource<FileDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken firstToken = default;
        var vm = Inspector((id, ct) =>
        {
            if (id != 1) return Task.FromResult<FileDetails?>(File(2, size: 2048));
            firstToken = ct;
            return first.Task;   // ignores the cancel: its result comes late
        });

        vm.Show([1], 1);
        vm.Show([2], 2);
        Assert.True(firstToken.IsCancellationRequested);
        first.SetResult(File(1, size: 1024 * 1024));
        await vm.Idle;

        Assert.Equal(Format(Strings.InspectorSizeKb, 2.0), Row(vm, Strings.InspectorSize));
    }

    [Fact]
    public async Task A_late_total_does_not_replace_a_file()
    {
        var total = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        _files[3] = File(3);
        var vm = Inspector(total: (_, ct) =>
        {
            token = ct;
            return total.Task;
        });

        vm.Show([1, 2], null);
        vm.Show([3], 3);
        Assert.True(token.IsCancellationRequested);
        total.SetResult(1);
        await vm.Idle;

        Assert.True(vm.HasFile);
        Assert.Null(vm.Message);
        Assert.Null(vm.TotalText);
    }

    [Fact]
    public async Task Showing_the_same_file_again_reads_it_again()
    {
        var vm = await ShowingAsync(File());
        var rows = vm.Rows;

        vm.Show([1], 1);   // unchanged: the rows stay as they are
        await vm.Idle;
        Assert.Same(rows, vm.Rows);

        _files[1] = File(status: "trashed");
        vm.Show([1], 1);
        await vm.Idle;
        Assert.Equal(Strings.InspectorStatusTrashed, Row(vm, Strings.InspectorStatus));

        _files.Remove(1);
        vm.Show([1], 1);
        await vm.Idle;
        Assert.False(vm.HasFile);
        Assert.Equal(Strings.InspectorEmpty, vm.Message);
    }

    [Fact]
    public async Task A_failed_read_says_so()
    {
        var vm = Inspector((_, _) => Task.FromException<FileDetails?>(new IOException("disk")));

        vm.Show([1], 1);
        await vm.Idle;

        Assert.False(vm.HasFile);
        Assert.Equal(Strings.InspectorFailed, vm.Message);
    }

    [Fact]
    public async Task Close_cancels_waits_and_drops_the_late_result()
    {
        var load = new TaskCompletionSource<FileDetails?>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        var vm = Inspector((_, ct) =>
        {
            token = ct;
            return load.Task;
        });
        vm.Show([1], 1);

        var closing = vm.CloseAsync();

        Assert.True(token.IsCancellationRequested);
        Assert.False(closing.IsCompleted);
        load.SetResult(File());
        await closing;
        Assert.False(vm.HasFile);
        vm.Show([1], 1);
        Assert.False(vm.HasFile);
    }
}
