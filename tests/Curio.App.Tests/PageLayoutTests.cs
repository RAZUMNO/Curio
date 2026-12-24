using Curio.App.ViewModels;
using Xunit;

namespace Curio.App.Tests;

public class PageLayoutTests
{
    [Theory]
    // width, height, search width: panel labels, right overlay, place labels, sidebar keys, art
    [InlineData(1440, 900, 420, true, false, true, true, true)]
    [InlineData(1200, 900, 420, true, false, true, true, true)]
    [InlineData(1199, 900, 420, false, false, true, true, true)]
    [InlineData(1040, 900, 420, false, false, true, true, true)]
    [InlineData(1039, 900, 420, false, true, true, true, true)]
    [InlineData(900, 900, 240, false, true, true, true, true)]
    [InlineData(900, 900, 239, false, true, false, true, true)]
    [InlineData(1440, 700, 420, true, false, true, true, true)]
    [InlineData(1440, 699, 420, true, false, true, false, false)]
    public void PageLayout_follows_the_table(double width, double height, double search,
        bool panelLabels, bool overlay, bool placeLabels, bool keys, bool art) =>
        Assert.Equal(new PageLayout(panelLabels, overlay, placeLabels, keys, art), PageLayout.For(width, height, search));
}
