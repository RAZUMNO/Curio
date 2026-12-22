using Curio.Core.Files;
using Curio.Core.Import;

namespace Curio.Data.Import;

/// <summary>The pipeline's outside collaborators (Media and platform implementations behind Core interfaces).</summary>
public sealed record ImportServices(IStagingCopier Copier, IFileTypeSniffer Sniffer, IMediaAnalyzer Analyzer, IMarkOfTheWeb Motw,
    IRecycleBin RecycleBin, IFreeSpace FreeSpace)
{
    /// <summary>
    /// Told, after the commit, whether imports made folders and which folders they put files into
    /// (<c>FolderService.Committed</c>). Called from worker threads; it must not block.
    /// </summary>
    public Action<bool, IReadOnlyCollection<long>>? FoldersCommitted { get; init; }
}
