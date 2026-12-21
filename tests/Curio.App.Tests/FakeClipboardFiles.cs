using Curio.App.Services;

namespace Curio.App.Tests;

/// <summary>A clipboard that holds the paths the test gives it (empty: no files on it).</summary>
public sealed class FakeClipboardFiles : IClipboardFiles
{
    public IReadOnlyList<string> Files { get; set; } = [];

    public int Reads { get; private set; }

    public Task<IReadOnlyList<string>> GetFilesAsync()
    {
        Reads++;
        return Task.FromResult(Files);
    }
}
