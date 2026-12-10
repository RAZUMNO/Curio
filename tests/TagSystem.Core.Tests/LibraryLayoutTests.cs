using TagSystem.Core.Hashing;
using TagSystem.Core.Library;

namespace TagSystem.Core.Tests;

public class LibraryLayoutTests
{
    [Fact]
    public void Stored_path_is_sharded_by_first_byte()
    {
        var root = Path.Combine("L");
        var layout = new LibraryLayout(root, Path.Combine(root, "files"), Path.Combine(root, "backups"));
        Hash256.TryParseHex("ab" + new string('0', 62), out var h);
        Assert.Equal(Path.Combine(root, "files", "ab", "ab" + new string('0', 62) + ".png"), layout.StoredPath(h, "png"));
        Assert.Equal(Path.Combine(root, "files", ".staging"), layout.StagingDir);
        Assert.Equal(Path.Combine(root, "files", ".trash"), layout.TrashDir);
        Assert.Equal(Path.Combine(root, ".decoding"), layout.DecodingDir);
        Assert.Equal(Path.Combine(root, "library.db"), layout.LibraryDb);
    }
}
