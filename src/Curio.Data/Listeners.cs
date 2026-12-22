using System.Diagnostics;

namespace Curio.Data;

internal static class Listeners
{
    /// <summary>
    /// Raises an event whose change is committed already: one listener's fault must not lose the caller its undo step, or
    /// the others their news.
    /// </summary>
    public static void Raise<T>(Action<T>? handlers, T change, string what)
    {
        foreach (var listener in handlers?.GetInvocationList() ?? [])
        {
            try
            {
                ((Action<T>)listener)(change);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Trace.TraceError($"A listener of {what} changes failed: {e}");
            }
        }
    }
}
