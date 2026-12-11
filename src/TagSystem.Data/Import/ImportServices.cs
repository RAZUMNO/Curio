using TagSystem.Core.Files;
using TagSystem.Core.Import;

namespace TagSystem.Data.Import;

/// <summary>The pipeline's outside collaborators (Media and platform implementations behind Core interfaces).</summary>
public sealed record ImportServices(IStagingCopier Copier, IFileTypeSniffer Sniffer, IMediaAnalyzer Analyzer, IMarkOfTheWeb Motw,
    IRecycleBin RecycleBin, IFreeSpace FreeSpace);
