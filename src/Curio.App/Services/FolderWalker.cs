namespace Curio.App.Services;

using Curio.Core.Files;
using Curio.Data.Library;

/// <summary>
/// The files under a folder, for an import (spec §10): depth first in name order, without hidden and system entries (and,
/// outside Windows, names that start with a dot). A link (<see cref="Links"/>: not a cloud placeholder) is never followed and never returned, and nothing
/// inside an excluded folder (the library's) is, also when the walk reaches it through a link above the folder given.
/// </summary>
public static class FolderWalker
{
    private static readonly EnumerationOptions Listing = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    /// <summary>
    /// Lazy. <paramref name="unreadable"/> gets each folder that cannot be listed and each entry that cannot be looked at,
    /// and the walk goes on. <paramref name="linkSkipped"/> gets each link that was left alone.
    /// </summary>
    /// <exception cref="OperationCanceledException">Thrown as soon as <paramref name="ct"/> is cancelled.</exception>
    public static IEnumerable<string> Enumerate(string root, IReadOnlyList<string> excluded, Action<string> unreadable, CancellationToken ct,
        Action<string>? linkSkipped = null)
    {
        ArgumentNullException.ThrowIfNull(excluded);
        ArgumentNullException.ThrowIfNull(unreadable);
        return Walk(root, excluded, unreadable, ct, linkSkipped);
    }

    private static IEnumerable<string> Walk(string root, IReadOnlyList<string> excluded, Action<string> unreadable, CancellationToken ct,
        Action<string>? linkSkipped)
    {
        ct.ThrowIfCancellationRequested();
        if (LibraryPaths.Normalize(root) is not { } start) yield break;
        var info = new DirectoryInfo(start);
        if (Attributes(info) is not { } attributes)
        {
            unreadable(start);
            yield break;
        }

        if (!attributes.HasFlag(FileAttributes.Directory) || IsLink(info, attributes)) yield break;

        // Where the folder really is: a link above it must not make a library folder look like any other.
        var realStart = Real(start);
        var walls = excluded.Select(LibraryPaths.Normalize).OfType<string>().SelectMany(e => new[] { e, Real(e) }).ToArray();
        bool Excluded(string folder)
        {
            if (walls.Length == 0) return false;
            var real = string.Concat(realStart, folder.AsSpan(start.Length));
            return walls.Any(w => LibraryPaths.IsSameOrInside(folder, w) || LibraryPaths.IsSameOrInside(real, w));
        }

        if (Excluded(start)) yield break;

        var pending = new Stack<FileSystemInfo>();
        Push(pending, info, unreadable, ct);
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var entry = pending.Pop();
            if (Attributes(entry) is not { } a)
            {
                unreadable(entry.FullName);
                continue;
            }

            if (IsSkipped(entry, a)) continue;
            if (IsLink(entry, a))
            {
                linkSkipped?.Invoke(entry.FullName);
                continue;
            }

            if (entry is DirectoryInfo folder)
            {
                if (!Excluded(folder.FullName)) Push(pending, folder, unreadable, ct);
            }
            else
            {
                yield return entry.FullName;
            }
        }
    }

    /// <summary>True for a symbolic link, a junction or a mount point (<see cref="Links"/>).</summary>
    internal static bool IsLink(FileSystemInfo info, FileAttributes attributes) => Links.IsLink(info.FullName, attributes);

    /// <summary>
    /// <paramref name="path"/> (normalised) with every link along it replaced by what it points to. A part that cannot be
    /// resolved stays as written.
    /// </summary>
    internal static string Real(string path, int depth = 0)
    {
        var parent = Path.GetDirectoryName(path);
        if (parent is null || depth > 40) return path;
        var here = Path.Combine(Real(parent, depth), Path.GetFileName(path));
        try
        {
            var info = new DirectoryInfo(here);
            if (info.LinkTarget is null) return here;
            return info.ResolveLinkTarget(returnFinalTarget: true) is { } target
                ? Real(Path.TrimEndingDirectorySeparator(target.FullName), depth + 1)
                : here;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return here;
        }
    }

    private static bool IsSkipped(FileSystemInfo entry, FileAttributes attributes) =>
        (attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0
        || (!OperatingSystem.IsWindows() && entry.Name.StartsWith('.'));

    // Null when the entry cannot be looked at (gone since it was listed, or no access).
    private static FileAttributes? Attributes(FileSystemInfo info)
    {
        try
        {
            info.Refresh();
            var attributes = info.Attributes;
            return (int)attributes == -1 ? null : attributes;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // The folder's entries, last name first, so that the stack hands them out in name order.
    private static void Push(Stack<FileSystemInfo> pending, DirectoryInfo folder, Action<string> unreadable, CancellationToken ct)
    {
        var entries = new List<FileSystemInfo>();
        try
        {
            foreach (var entry in folder.EnumerateFileSystemInfos("*", Listing))
            {
                ct.ThrowIfCancellationRequested();
                entries.Add(entry);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            unreadable(folder.FullName);   // what was listed before the failure is still walked
        }

        entries.Sort(static (a, b) =>
        {
            var byName = StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
            return byName != 0 ? byName : StringComparer.Ordinal.Compare(a.Name, b.Name);
        });
        for (var i = entries.Count - 1; i >= 0; i--) pending.Push(entries[i]);
    }
}
