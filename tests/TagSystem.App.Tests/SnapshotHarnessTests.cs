using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Xunit;

namespace TagSystem.App.Tests;

public class SnapshotHarnessTests
{
    [AvaloniaFact]
    public void Capture_writes_a_non_blank_png()
    {
        var window = new Window
        {
            Width = 320,
            Height = 200,
            Content = new Border { Background = Brushes.SteelBlue, Margin = new Avalonia.Thickness(40), Child = new TextBlock { Text = "Aa" } },
        };
        window.Show();
        Dispatcher.UIThread.RunJobs();

        var frame = Snapshots.Capture(window, "harness-selftest");

        Assert.True(File.Exists(Path.Combine(RepoPaths.Snapshots, "harness-selftest.png")));
        Assert.True(Snapshots.DistinctColors(frame) >= 3);
        window.Close();
    }
}
