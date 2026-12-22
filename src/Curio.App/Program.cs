using Avalonia;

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
            .WithInterFont()
            .LogToTrace();
}
