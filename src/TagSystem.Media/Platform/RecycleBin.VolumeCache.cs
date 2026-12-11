using System.Collections.Concurrent;

namespace TagSystem.Media.Platform;

/// <summary>
/// Remembers, per volume root, whether its Recycle Bin answered, for <c>ttlMs</c> after the answer (a "no" as well as a
/// "yes"). Thread-safe. Callers racing on a root that is not cached yet may each ask once; after that every caller gets the
/// cached answer until it expires. Roots compare case-insensitively (Windows rules).
/// </summary>
internal sealed class RecycleBinVolumeCache
{
    private readonly Func<string, bool> _query;
    private readonly Func<long> _nowMs;
    private readonly long _ttlMs;
    private readonly ConcurrentDictionary<string, (bool Answer, long AtMs)> _answers = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="query">Asks the volume itself; may be slow.</param>
    /// <param name="nowMs">A monotonic clock in milliseconds.</param>
    /// <param name="ttlMs">How long an answer is kept.</param>
    public RecycleBinVolumeCache(Func<string, bool> query, Func<long> nowMs, long ttlMs)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(nowMs);
        _query = query;
        _nowMs = nowMs;
        _ttlMs = ttlMs;
    }

    public bool CanRecycle(string root)
    {
        if (_answers.TryGetValue(root, out var cached) && _nowMs() - cached.AtMs < _ttlMs) return cached.Answer;
        var answer = _query(root);
        _answers[root] = (answer, _nowMs());   // the time of the answer: the query can take seconds
        return answer;
    }
}
