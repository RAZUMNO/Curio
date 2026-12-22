using System.Diagnostics;
using System.Globalization;
using Curio.App.Resources;

namespace Curio.App.ViewModels;

/// <summary>
/// The body of a button's command: what it throws is told, never passed on. A command awaits its task on the UI thread, where
/// an exception ends the app.
/// </summary>
internal static class Guarded
{
    public static async Task RunAsync(Func<Task> run, Action<string> tell)
    {
        try
        {
            await run();
        }
        catch (OperationCanceledException)
        {
            // closing
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Trace.TraceWarning($"A command failed: {e}");
            tell(string.Format(CultureInfo.CurrentCulture, Strings.ToastActionFailed, e.Message));
        }
    }
}
