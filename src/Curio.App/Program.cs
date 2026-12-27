using Avalonia;
using Avalonia.Media;

namespace Curio.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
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
    internal static FontManagerOptions Fonts() => new() { DefaultFamilyName = "avares://Curio.App/Assets/Fonts#Golos Text" };
}
