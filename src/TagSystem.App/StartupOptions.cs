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
            if (args[i] != "--demo-items")
            {
                continue;
            }

            var text = args[i + 1];
            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                demo = Math.Clamp(n, 0, MaxDemoItems);
            }
            else if (text.Length > 0 && text.All(char.IsAsciiDigit))
            {
                demo = MaxDemoItems;   // a number too large for int is still a number: clamp
            }
        }

        return new StartupOptions(demo);
    }
}
