namespace Curio.Core.Folders;

/// <summary>
/// Where an import puts a file: the folder <see cref="Path"/> below <see cref="ParentFolderId"/> (null: from the top), made
/// when it is missing. An empty path means the parent itself.
/// </summary>
public sealed record FolderTarget(long? ParentFolderId, IReadOnlyList<string> Path)
{
    public IReadOnlyList<string> Path { get; init; } =
        Path is null ? throw new ArgumentNullException(nameof(Path))
        : Path.Count == 0 && ParentFolderId is null ? throw new ArgumentException("A target needs a parent or a path.", nameof(Path))
        : Path;

    public bool Equals(FolderTarget? other) =>
        other is not null && ParentFolderId == other.ParentFolderId && Path.SequenceEqual(other.Path, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ParentFolderId);
        foreach (var name in Path) hash.Add(name, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}
