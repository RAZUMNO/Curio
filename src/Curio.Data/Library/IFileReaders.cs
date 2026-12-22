namespace Curio.Data.Library;

/// <summary>What has stored files open in the background and can let go of them (<see cref="LibrarySession.StopReadersAsync"/>).</summary>
internal interface IFileReaders
{
    Task<IDisposable?> StopAsync(IReadOnlyCollection<long> fileIds);
}
