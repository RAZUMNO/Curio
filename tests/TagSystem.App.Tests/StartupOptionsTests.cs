using Xunit;

namespace TagSystem.App.Tests;

public class StartupOptionsTests
{
    [Theory]
    [InlineData(new string[0], 0)]
    [InlineData(new[] { "--demo-items", "500000" }, 500_000)]
    [InlineData(new[] { "--demo-items", "-5" }, 0)]
    [InlineData(new[] { "--demo-items", "abc" }, 0)]
    [InlineData(new[] { "--demo-items" }, 0)]
    [InlineData(new[] { "--demo-items", "999999999" }, StartupOptions.MaxDemoItems)]
    [InlineData(new[] { "--demo-items", "9999999999" }, StartupOptions.MaxDemoItems)]
    [InlineData(new[] { "--demo-items", "99999999999999999999999" }, StartupOptions.MaxDemoItems)]
    public void Parses_demo_item_count(string[] args, int expected) =>
        Assert.Equal(expected, StartupOptions.Parse(args).DemoItemCount);
}
