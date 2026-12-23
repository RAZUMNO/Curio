namespace Curio.Core.Folders;

/// <summary>
/// Where an import puts a file: the folder <see cref="Path"/> below <see cref="ParentFolderId"/> (null: from the top), made
/// when it is missing. An empty path means the parent itself.
/// </summary>
/// <param name="Since">
/// The <see cref="FolderTree.Moves"/> of the tree the import was asked under: a folder renamed or moved after that is still
/// found under its old name and place. 0 follows every rename and move.
/// </param>
public sealed record FolderTarget(long? ParentFolderId, IReadOnlyList<string> Path, long Since = 0)
{
    public IReadOnlyList<string> Path { get; init; } =
        Path is null ? throw new ArgumentNullException(nameof(Path))
        : Path.Count == 0 && ParentFolderId is null ? throw new ArgumentException("A target needs a parent or a path.", nameof(Path))
        : Path;

    public bool Equals(FolderTarget? other) =>
        other is not null && ParentFolderId == other.ParentFolderId && Since == other.Since && Path.SequenceEqual(other.Path, StringComparer.Ordinal);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(ParentFolderId);
        hash.Add(Since);
        foreach (var name in Path) hash.Add(name, StringComparer.Ordinal);
        return hash.ToHashCode();
    }
}
