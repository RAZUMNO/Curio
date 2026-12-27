namespace Curio.Data.Maintenance;

/// <summary>A trashed file as the user was asked about it. <paramref name="TrashedAt"/>: -1 when the row has none.</summary>
public sealed record TrashedFile(long Id, long TrashedAt, long Size);

/// <summary>What a delete from the Trash did.</summary>
/// <param name="Deleted">The rows that went.</param>
/// <param name="Missing">Kept: their stored copy was not found.</param>
/// <param name="Left">How many of the deleted still have a file on disk.</param>
/// <param name="FreedBytes">Sizes of the files really removed.</param>
public sealed record TrashDeletion(IReadOnlyList<long> Deleted, IReadOnlyList<long> Missing, int Left, long FreedBytes);
