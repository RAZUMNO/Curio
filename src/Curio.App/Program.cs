using System.Diagnostics;
using System.Security;
using Avalonia;
using Avalonia.Media;
using Velopack;

namespace Curio.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // First: the installer and the update program start Curio with arguments of their own, which this handles and then
        // ends the process. A waiting update is not installed here; a start is never slowed by one.
        VelopackApp.Build().SetAutoApplyOnStartup(false).Run();

        if (SelfTests.Handles(args))
        {
            // Before Avalonia starts: no display, no window. There is no synchronisation context to deadlock on.
            return SelfTests.RunAsync(args, Console.Out, Console.Error, CancellationToken.None).GetAwaiter().GetResult();
        }

        // After the self-tests, which take paths as arguments; before anything can start another program.
        LeaveProgramFolder(OperatingSystem.IsWindows(), Environment.SystemDirectory, folder => Environment.CurrentDirectory = folder);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>
    /// The Start menu and the update program start Curio with its program folder as the working folder. A browser or
    /// Explorer that Curio starts would inherit it, and Windows cannot replace a folder that a program works in: the update
    /// would fail for as long as that one runs. Nothing of Curio relies on the working folder. When it cannot be set, Curio
    /// starts anyway.
    /// </summary>
    internal static void LeaveProgramFolder(bool windows, string elsewhere, Action<string> setWorkingFolder)
    {
        if (!windows) return;
        try
        {
            setWorkingFolder(elsewhere);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or SecurityException)
        {
            Trace.TraceWarning($"The working folder could not be changed: {e.Message}");
        }
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(Fonts())
            .LogToTrace();

    /// <summary>The font of any text no theme gave one; the app carries it (<c>Assets/Fonts</c>).</summary>
    internal static FontManagerOptions Fonts() => new() { DefaultFamilyName = "avares://Curio/Assets/Fonts#Golos Text" };
}
