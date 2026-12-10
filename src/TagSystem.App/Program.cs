using Avalonia;

namespace TagSystem.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--self-test-media")
        {
            try
            {
                Console.WriteLine(TagSystem.Media.Imaging.SelfTest.Run(args[1]));
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }

        if (args.Length == 2 && args[0] == "--self-test-formats")
        {
            foreach (var r in TagSystem.Media.Imaging.SelfTest.Formats(args[1]))
            {
                Console.WriteLine($"{r.File}: {(r.Decodes ? "ok " + r.Loader : "unsupported " + r.Error)}");
            }

            return 0;
        }

        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
