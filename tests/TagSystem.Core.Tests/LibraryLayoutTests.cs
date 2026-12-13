using TagSystem.Core.Hashing;
using TagSystem.Core.Library;

namespace TagSystem.Core.Tests;

public class LibraryLayoutTests
{
    private static readonly string Root = Path.Combine("L");
    private static readonly string Zeros62 = new('0', 62);

    private static LibraryLayout Layout() => new(Root, Path.Combine(Root, "files"), Path.Combine(Root, "backups"));

    private static Hash256 Ab()
    {
        Assert.True(Hash256.TryParseHex("ab" + Zeros62, out var h));
        return h;
    }

    [Fact]
    public void Stored_path_is_sharded_by_first_byte()
    {
        var layout = Layout();
        Assert.Equal(Path.Combine(Root, "files", "ab", "ab" + Zeros62 + ".png"), layout.StoredPath(Ab(), "png"));
        Assert.Equal(Path.Combine(Root, "files", ".staging"), layout.StagingDir);
        Assert.Equal(Path.Combine(Root, "files", ".trash"), layout.TrashDir);
        Assert.Equal(Path.Combine(Root, ".decoding"), layout.DecodingDir);
        Assert.Equal(Path.Combine(Root, "library.db"), layout.LibraryDb);
        Assert.Equal(Path.Combine(Root, "thumbs.db"), layout.ThumbsDb);
        Assert.Equal(Path.Combine(Root, "library.lock"), layout.LockFile);
        Assert.Equal("ab", LibraryLayout.Shard(Ab()));
    }

    [Fact]
    public void Staged_trash_and_temp_paths_live_in_the_files_root()
    {
        var layout = Layout();
        var id = Guid.Parse("00112233-4455-6677-8899-aabbccddeeff");
        Assert.Equal(Path.Combine(Root, "files", ".staging", "ab" + Zeros62 + ".png"), layout.StagedPath(Ab(), "png"));
        Assert.Equal(Path.Combine(Root, "files", ".trash", "ab" + Zeros62 + ".png"), layout.TrashPath(Ab(), "png"));
        Assert.Equal(Path.Combine(Root, "files", ".staging", "00112233445566778899aabbccddeeff.part"), layout.StagingTempPath(id));
    }

    [Fact]
    public void With_methods_replace_one_root()
    {
        var moved = Layout().WithFilesRoot("F");
        Assert.Equal(Root, moved.LibraryRoot);
        Assert.Equal("F", moved.FilesRoot);
        Assert.Equal(Path.Combine(Root, "backups"), moved.BackupFolder);
        Assert.Equal(Path.Combine("F", ".staging"), moved.StagingDir);

        var backups = Layout().WithBackupFolder("B");
        Assert.Equal("B", backups.BackupFolder);
        Assert.Equal(Path.Combine(Root, "files"), backups.FilesRoot);
    }

    [Fact]
    public void Store_names_are_lowercase_sha256_hex_a_dot_and_a_valid_extension()
    {
        var x = Hash256.FromBytes(System.Security.Cryptography.SHA256.HashData("x"u8));
        var hex = x.ToHex();
        Assert.True(LibraryLayout.TryParseStoreName(hex + ".png", out var sha, out var ext));
        Assert.Equal((x, "png"), (sha, ext));
        Assert.False(LibraryLayout.TryParseStoreName(hex.ToUpperInvariant() + ".png", out _, out _));
        Assert.False(LibraryLayout.TryParseStoreName(hex + ".PNG", out _, out _));
        Assert.False(LibraryLayout.TryParseStoreName(hex + ".", out _, out _));
        Assert.False(LibraryLayout.TryParseStoreName(hex, out _, out _));
        Assert.False(LibraryLayout.TryParseStoreName(hex + ".abcdefghijk", out _, out _));   // 11 characters
        Assert.False(LibraryLayout.TryParseStoreName(hex[1..] + "g.png", out _, out _));
        Assert.False(LibraryLayout.TryParseStoreName(hex + ".tar.gz", out _, out _));
    }

    /// <summary>Final review M3: only the shape <see cref="LibraryLayout.StagingTempPath"/> gives is a temp file; a store name may end in .part.</summary>
    [Fact]
    public void Staging_temp_names_are_32_lowercase_hex_digits_and_part()
    {
        var temp = Path.GetFileName(Layout().StagingTempPath(Guid.NewGuid()));
        Assert.True(LibraryLayout.IsStagingTempName(temp));
        Assert.False(LibraryLayout.IsStagingTempName(Path.GetFileName(Layout().StagedPath(Ab(), "part"))));   // a staged copy stored as part
        Assert.False(LibraryLayout.IsStagingTempName("backup.part"));
        Assert.False(LibraryLayout.IsStagingTempName(temp.ToUpperInvariant()));
        Assert.False(LibraryLayout.IsStagingTempName(temp[1..]));
        Assert.False(LibraryLayout.IsStagingTempName(temp + "x"));
        Assert.False(LibraryLayout.IsStagingTempName(temp[..31] + "g.part"));
        Assert.False(LibraryLayout.IsStagingTempName(temp[..32] + ".partial"));
    }

    [Theory]
    [InlineData("../../evil")]
    [InlineData("..")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("PNG")]
    [InlineData("")]
    [InlineData("abcdefghijk")]
    public void Path_methods_reject_unsafe_extensions(string ext)
    {
        var layout = Layout();
        Assert.Throws<ArgumentException>(() => layout.StoredPath(Ab(), ext));
        Assert.Throws<ArgumentException>(() => layout.StagedPath(Ab(), ext));
        Assert.Throws<ArgumentException>(() => layout.TrashPath(Ab(), ext));
    }
}
