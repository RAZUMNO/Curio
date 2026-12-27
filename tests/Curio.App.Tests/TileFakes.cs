using System.Collections.Concurrent;
using Curio.App.Services;
using Curio.Core.Import;
using Curio.Core.Thumbs;
using Curio.Data.Queries;
using NetVips;

namespace Curio.App.Tests;

/// <summary>A tile source that answers from memory, records what it was asked and can hold thumbnails back.</summary>
internal sealed class FakeTileSource : ITileSource
{
    public static byte[] Webp(int width = 64, int height = 48)
    {
        using var image = Image.Black(width, height, bands: 3);
        return image.WebpsaveBuffer();
    }

    private readonly byte[] _webp = Webp();

    public ConcurrentQueue<long[]> InfoCalls { get; } = new();

    public ConcurrentQueue<(long Id, ThumbKind Kind, CancellationToken Token, int Thread)> ThumbCalls { get; } = new();

    /// <summary>When set, thumbnails wait for it (whether or not their token is cancelled).</summary>
    public TaskCompletionSource? Gate { get; set; }

    /// <summary>Which files wait for <see cref="Gate"/>; null: all of them.</summary>
    public Func<long, bool>? Gated { get; set; }

    public Func<long, TileInfo> Info { get; set; } = id => new TileInfo(id, "image/png", "png", 64, 48, null, 1, DecodeState.Ok, "inbox");

    public Func<long, bool> HasThumb { get; set; } = _ => true;

    /// <summary>When set, each file's own thumbnail.</summary>
    public Func<long, byte[]>? Picture { get; set; }

    public Task<IReadOnlyList<TileInfo>> GetInfoAsync(IReadOnlyList<long> ids, CancellationToken ct)
    {
        InfoCalls.Enqueue([.. ids]);
        return Task.FromResult<IReadOnlyList<TileInfo>>([.. ids.Select(Info)]);
    }

    public async Task<EncodedThumb?> GetThumbAsync(long fileId, ThumbKind kind, CancellationToken ct)
    {
        ThumbCalls.Enqueue((fileId, kind, ct, Environment.CurrentManagedThreadId));
        if (Gate is { } gate && (Gated?.Invoke(fileId) ?? true)) await gate.Task.ConfigureAwait(false);
        return HasThumb(fileId) ? new EncodedThumb(Picture?.Invoke(fileId) ?? _webp, 64, 48) : null;
    }
}
