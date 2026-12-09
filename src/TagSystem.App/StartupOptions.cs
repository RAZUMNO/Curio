using System.Globalization;

namespace TagSystem.App;

/// <summary>Command-line options. <c>--demo-items N</c> fills the grid with N placeholder tiles.</summary>
public sealed record StartupOptions(int DemoItemCount)
{
    public const int MaxDemoItems = 5_000_000;

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        var demo = 0;
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i] == "--demo-items"
                && int.TryParse(args[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                demo = Math.Clamp(n, 0, MaxDemoItems);
            }
        }

        return new StartupOptions(demo);
    }
}
