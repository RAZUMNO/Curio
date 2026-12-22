using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace Curio.App.Services;

/// <summary>The files on the clipboard.</summary>
public interface IClipboardFiles
{
    /// <summary>
    /// The paths of the files and folders on the clipboard (empty when it holds none). An item without a local path is an
    /// empty string, so that the caller can say how many were skipped.
    /// </summary>
    Task<IReadOnlyList<string>> GetFilesAsync();
}

/// <summary>Text on the clipboard.</summary>
public interface IClipboardText
{
    Task SetTextAsync(string text);

    /// <summary>The clipboard's text, null when it holds none. What comes back is from anywhere: untrusted.</summary>
    Task<string?> GetTextAsync();
}

/// <summary>No clipboard (tests and the demo library).</summary>
public sealed class NoClipboardText : IClipboardText
{
    public static readonly NoClipboardText Instance = new();

    public Task SetTextAsync(string text) => Task.CompletedTask;

    public Task<string?> GetTextAsync() => Task.FromResult<string?>(null);
}

/// <summary>The window's clipboard; the window is read when asked.</summary>
public sealed class AvaloniaClipboardText(Func<TopLevel?> topLevel) : IClipboardText
{
    public Task SetTextAsync(string text) => topLevel()?.Clipboard is { } clipboard ? clipboard.SetTextAsync(text) : Task.CompletedTask;

    public Task<string?> GetTextAsync() => topLevel()?.Clipboard is { } clipboard ? clipboard.TryGetTextAsync() : Task.FromResult<string?>(null);
}

/// <summary>No clipboard (tests and the demo library).</summary>
public sealed class NoClipboardFiles : IClipboardFiles
{
    public static readonly NoClipboardFiles Instance = new();

    public Task<IReadOnlyList<string>> GetFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>The window's clipboard. The window is read when asked (the shell builds this before the window exists).</summary>
public sealed class AvaloniaClipboardFiles(Func<TopLevel?> topLevel) : IClipboardFiles
{
    public async Task<IReadOnlyList<string>> GetFilesAsync()
    {
        if (topLevel()?.Clipboard is not { } clipboard) return [];
        var items = await clipboard.TryGetFilesAsync();
        return items is null ? [] : [.. items.Select(LocalPath)];
    }

    /// <summary>The item's path on the local file system, or "" when it has none (cloud placeholders, virtual folders).</summary>
    internal static string LocalPath(IStorageItem item)
    {
        try
        {
            return item.TryGetLocalPath() ?? "";
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException)
        {
            Trace.TraceWarning($"The item has no local path: {e.Message}");
            return "";
        }
    }
}
