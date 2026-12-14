using TagSystem.Core.Import;

namespace TagSystem.TestSupport;

/// <summary>A video probe that answers every file with <see cref="Info"/> and <see cref="Frame"/>, recording the requests.</summary>
public sealed class FakeVideoProbe(VideoInfo? info, byte[]? frame) : IVideoProbe
{
    private readonly List<(string Path, long AtMs, int MaxSide)> _frames = [];

    public VideoInfo? Info { get; } = info;
    public byte[]? Frame { get; } = frame;

    public IReadOnlyList<(string Path, long AtMs, int MaxSide)> FrameRequests
    {
        get
        {
            lock (_frames)
                return [.. _frames];
        }
    }

    public Task<VideoInfo?> ProbeAsync(string path, CancellationToken ct) => Task.FromResult(Info);

    public Task<byte[]?> GrabFramePngAsync(string path, long atMs, int maxSide, CancellationToken ct)
    {
        lock (_frames)
            _frames.Add((path, atMs, maxSide));
        return Task.FromResult(Frame);
    }
}
