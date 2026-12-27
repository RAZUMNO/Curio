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

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .With(Fonts())
            .LogToTrace();

    /// <summary>The font of any text no theme gave one; the app carries it (<c>Assets/Fonts</c>).</summary>
    internal static FontManagerOptions Fonts() => new() { DefaultFamilyName = "avares://Curio/Assets/Fonts#Golos Text" };
}
