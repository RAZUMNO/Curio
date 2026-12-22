using Curio.Core.Files;

namespace Curio.Media.Tests;

/// <summary>J-I3: a link is what redirects, not everything with the reparse point attribute.</summary>
public class LinksTests
{
    [Theory]
    [InlineData(0xA000000Cu, true)]    // symbolic link
    [InlineData(0xA0000003u, true)]    // junction, mount point
    [InlineData(0xA000001Du, true)]    // WSL symbolic link
    [InlineData(0x9000001Au, false)]   // Cloud Files (OneDrive)
    [InlineData(0x9000701Au, false)]   // Cloud Files, another provider's variant
    [InlineData(0x80000013u, false)]   // deduplicated file
    [InlineData(0x80000017u, false)]   // compressed by Windows (WOF)
    public void Only_a_name_surrogate_reparse_point_is_a_link(uint tag, bool link) =>
        Assert.Equal(link, Links.IsLink(FileAttributes.Archive | FileAttributes.ReparsePoint, tag));

    [Fact]
    public void A_reparse_point_whose_tag_cannot_be_read_is_treated_as_a_link() =>
        Assert.True(Links.IsLink(FileAttributes.Directory | FileAttributes.ReparsePoint, null));

    [Fact]
    public void Without_the_attribute_nothing_is_a_link() =>
        Assert.False(Links.IsLink(FileAttributes.Directory, 0xA0000003u));
}
