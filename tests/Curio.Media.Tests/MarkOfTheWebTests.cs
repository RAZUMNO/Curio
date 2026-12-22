using Curio.Media.Files;

namespace Curio.Media.Tests;

public sealed class MarkOfTheWebTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ts-motw-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Theory]
    [InlineData("[ZoneTransfer]\r\nZoneId=3\r\n", 3)]
    [InlineData("[ZoneTransfer]\nZoneId=3", 3)]
    [InlineData("[ZoneTransfer]\r\nZoneId = 3\r\n", 3)]
    [InlineData("  [ZoneTransfer]  \r\n  zoneid\t=\t 4  \r\n", 4)]
    [InlineData("[ZoneTransfer]\r\nZONEID=0\r\n", 0)]
    [InlineData("[ZoneTransfer]\r\nReferrerUrl=http://a/?ZoneId=1\r\nZoneId=3\r\n", 3)]
    [InlineData("ZoneId=2\r\n", 2)]
    [InlineData("[ZoneTransfer]\r\nZoneId=abc\r\n", null)]
    [InlineData("[ZoneTransfer]\r\nZoneId=99999999999\r\n", null)]
    [InlineData("[ZoneTransfer]\r\nZoneId=\r\n", null)]
    [InlineData("[ZoneTransfer]\r\nHostUrl=about:internet\r\n", null)]
    [InlineData("[Other]\r\nZoneId=3\r\n", null)]
    [InlineData("[Other]\r\nZoneId=3\r\n[ZoneTransfer]\r\nZoneId=1\r\n", 1)]
    [InlineData("", null)]
    public void ParseZone_reads_ini_style_zone_ids(string content, int? expected)
    {
        Assert.Equal(expected, MarkOfTheWeb.ParseZone(content.Split('\n')));
    }

    [Fact]
    public void ParseZone_ignores_the_current_culture()
    {
        var old = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo("ar-SA");
            Assert.Equal(3, MarkOfTheWeb.ParseZone(["[ZoneTransfer]", "ZoneId=3"]));
        }
        finally { Thread.CurrentThread.CurrentCulture = old; }
    }

    [Fact]
    public void ReadZone_is_null_off_windows_and_reads_the_stream_on_windows()
    {
        var file = Path.Combine(_dir, "dl.bin");
        File.WriteAllText(file, "x");
        var motw = new MarkOfTheWeb();
        if (!OperatingSystem.IsWindows())
        {
            Assert.Null(motw.ReadZone(file));
            return;
        }

        File.WriteAllText(file + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n");
        Assert.Equal(3, motw.ReadZone(file));
        Assert.Null(motw.ReadZone(Path.Combine(_dir, "none.bin")));
    }

    [Fact]
    public void WriteZone_writes_the_stream_on_windows_and_nothing_elsewhere()
    {
        var file = Path.Combine(_dir, "copy.bin");
        File.WriteAllText(file, "x");
        var motw = new MarkOfTheWeb();

        motw.WriteZone(file, 3);

        Assert.Equal("x", File.ReadAllText(file));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("[ZoneTransfer]\r\nZoneId=3\r\n", File.ReadAllText(file + ":Zone.Identifier"));
            Assert.Equal(3, motw.ReadZone(file));
        }
        else
        {
            Assert.Equal(["copy.bin"], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));
        }
    }

    [Fact]
    public void The_stream_that_is_written_is_read_back()
    {
        Assert.Equal("[ZoneTransfer]\r\nZoneId=4\r\n", MarkOfTheWeb.ZoneText(4));
        Assert.Equal(4, MarkOfTheWeb.ParseZone(MarkOfTheWeb.ZoneText(4).Split('\n')));
    }
}
