namespace Curio.Core.Search;

/// <summary>Which files a search looks at: the Inbox, "All files" (Inbox + Archived, not the Trash) or the Trash.</summary>
public enum LibraryView { Inbox, All, Trash }

/// <summary>What the grid is sorted by. <see cref="Resolution"/> is width × height; files without it sort as -1 (first when ascending, last when descending).</summary>
public enum SortKey { Imported, Size, Resolution, Duration }

/// <summary>A sort key and direction. Ties are broken by file id in the same direction.</summary>
public sealed record SortOrder(SortKey Key, bool Descending)
{
    /// <summary>Imported, newest first.</summary>
    public static SortOrder Default { get; } = new(SortKey.Imported, true);
}

/// <summary>One search: the parsed query (null = everything in the view), the view and the sort.</summary>
public sealed record SearchRequest(SearchNode? Query, LibraryView View, SortOrder Sort);

/// <summary>
/// A hash in the query that the library remembers as deleted or skipped, and holds no file for: the App tells the user why
/// it finds nothing. <see cref="Skipped"/> = the row is <c>ignored</c> (skipped in Import review), otherwise <c>deleted</c>;
/// <see cref="AtMs"/> = when its status last changed (UTC Unix ms), null for a row written before migration 0002.
/// </summary>
public sealed record DeletedHashNotice(HashAlgoFilter Algo, bool Skipped, long? AtMs);

/// <summary>Finds file ids for the grid (spec §11). Library work runs on the calling thread pool; never call it on the UI thread's stack.</summary>
public interface ISearchEngine
{
    /// <summary>
    /// The ids matching <paramref name="request"/>, in sort order, in chunks: the first is small so the grid paints at once,
    /// the rest are large. Each chunk is one keyset-seek statement on its own connection; no transaction or reader is held
    /// while the caller works between chunks. Cancelling stops before the next chunk and interrupts a running statement.
    /// </summary>
    IAsyncEnumerable<long[]> StreamIdsAsync(SearchRequest request, CancellationToken ct);

    /// <summary>One notice per hash predicate of <paramref name="query"/> (any depth, negated ones included, in query order) whose row says deleted or skipped and that names no file.</summary>
    Task<IReadOnlyList<DeletedHashNotice>> DeletedHashesAsync(SearchNode? query, CancellationToken ct);
}
