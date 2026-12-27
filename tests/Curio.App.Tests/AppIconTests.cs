using System.Buffers.Binary;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Curio.App.Views;
using Xunit;

namespace Curio.App.Tests;

public class AppIconTests
{
    private static string App => Path.Combine(RepoPaths.Root, "src", "Curio.App");

    [Fact]
    public void The_icon_has_every_size()
    {
        var ico = File.ReadAllBytes(Path.Combine(App, "Assets", "curio.ico"));
        Assert.Equal(1, BinaryPrimitives.ReadInt16LittleEndian(ico.AsSpan(2)));
        var sizes = new List<int>();
        for (var i = 0; i < BinaryPrimitives.ReadInt16LittleEndian(ico.AsSpan(4)); i++)
        {
            var entry = ico.AsSpan(6 + (i * 16), 16);
            var size = entry[0] == 0 ? 256 : entry[0];
            sizes.Add(size);
            var data = ico.AsSpan(BinaryPrimitives.ReadInt32LittleEndian(entry[12..]), BinaryPrimitives.ReadInt32LittleEndian(entry[8..]));
            if (size >= 128)
            {
                Assert.Equal(0x89, data[0]);   // PNG
                Assert.Equal(size, BinaryPrimitives.ReadInt32BigEndian(data[16..]));
            }
            else
            {
                // The classic bitmap: header, colours with alpha, then the AND mask; the header's height counts both.
                Assert.Equal(40, BinaryPrimitives.ReadInt32LittleEndian(data));
                Assert.Equal(size, BinaryPrimitives.ReadInt32LittleEndian(data[4..]));
                Assert.Equal(size * 2, BinaryPrimitives.ReadInt32LittleEndian(data[8..]));
                Assert.Equal(32, BinaryPrimitives.ReadInt16LittleEndian(data[14..]));
                Assert.Equal(40 + (size * size * 4) + ((size + 31) / 32 * 4 * size), data.Length);
                Assert.Equal(0x80, data[40 + (size * size * 4)] & 0x80);   // a corner is cut away
            }
        }

        Assert.Equal([16, 20, 24, 32, 40, 48, 64, 128, 256], sizes.Order());
    }

    [Fact]
    public void The_exe_has_the_icon() => Assert.Contains("<ApplicationIcon>Assets\\curio.ico</ApplicationIcon>",
        File.ReadAllText(Path.Combine(App, "Curio.App.csproj")));

    [AvaloniaFact]
    public void Every_window_has_the_icon()
    {
        Window[] windows = [new Window(), new MainWindow(), new ReviewPeekWindow(), new MakeThumbnailWindow(), new ConfirmDialog(),
            new SettingsWindow()];
        foreach (var window in windows)
        {
            window.Show();
            Assert.True(window.Icon is not null, window.GetType().Name);
            window.Close();
        }
    }
}
