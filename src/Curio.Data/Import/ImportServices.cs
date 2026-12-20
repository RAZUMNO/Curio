using Curio.Core.Files;
using Curio.Core.Import;

namespace Curio.Data.Import;

/// <summary>The pipeline's outside collaborators (Media and platform implementations behind Core interfaces).</summary>
public sealed record ImportServices(IStagingCopier Copier, IFileTypeSniffer Sniffer, IMediaAnalyzer Analyzer, IMarkOfTheWeb Motw,
    IRecycleBin RecycleBin, IFreeSpace FreeSpace);
