using System.Diagnostics;
using Avalonia.Controls;

namespace Curio.App.Services;

/// <summary>Opens a page in the user's browser.</summary>
public interface IWebPages
{
    /// <summary>False when nothing was opened. Only https.</summary>
    Task<bool> OpenAsync(Uri page);
}

/// <summary>For tests and tools: opens nothing.</summary>
public sealed class NoWebPages : IWebPages
{
    public static readonly NoWebPages Instance = new();

    public Task<bool> OpenAsync(Uri page) => Task.FromResult(false);
}

/// <summary>Avalonia's launcher of the window's platform.</summary>
public sealed class AvaloniaWebPages(Func<TopLevel?> window) : IWebPages
{
    public async Task<bool> OpenAsync(Uri page)
    {
        ArgumentNullException.ThrowIfNull(page);
        // Anything else could start a program.
        if (!page.IsAbsoluteUri || page.Scheme != Uri.UriSchemeHttps || window() is not { } top) return false;
        var opened = await top.Launcher.LaunchUriAsync(page);
        if (!opened) Trace.TraceWarning("The page could not be opened.");
        return opened;
    }
}
