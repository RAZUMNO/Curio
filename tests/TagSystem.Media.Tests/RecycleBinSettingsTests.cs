using TagSystem.Media.Platform;
using static TagSystem.Media.Platform.RecycleBinSettingsVerdict;

namespace TagSystem.Media.Tests;

/// <summary>
/// The decision behind <see cref="WindowsRecycleBin"/>'s check of this user's Recycle Bin settings (ST-M1-3), with values as
/// <c>RegistryKey.GetValue</c> returns them: a DWORD is an <see cref="int"/>, an absent value is null.
/// </summary>
public sealed class RecycleBinSettingsTests
{
    private const long Mb = 1024 * 1024;

    [Fact]
    public void A_volume_whose_bin_is_turned_off_keeps_every_file()
    {
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: null, fileSize: 5));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: 100, fileSize: 5));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: null, fileSize: null));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 2, maxCapacityMb: null, fileSize: 5));   // any non-zero DWORD
    }

    [Fact]
    public void A_file_larger_than_the_bins_maximum_size_is_kept()
    {
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: 3 * Mb));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: 1, fileSize: Mb + 1));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 0, fileSize: 1));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 4096, fileSize: (4096 * Mb) + 1));
    }

    [Fact]
    public void A_file_that_fits_the_bin_may_be_recycled()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: Mb));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 4096, fileSize: 4096 * Mb));   // MB × 2^20 without a 32-bit overflow
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: -1, fileSize: 5_000_000 * Mb));   // DWORD 0xFFFFFFFF MB
    }

    [Fact]
    public void Absent_values_are_the_defaults_so_the_shell_decides()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: 3 * Mb));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: long.MaxValue));
    }

    [Fact]
    public void Values_that_cannot_be_read_leave_the_decision_to_the_shell()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: "1", maxCapacityMb: null, fileSize: 5));   // REG_SZ, not a DWORD
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 1L, maxCapacityMb: null, fileSize: 5));    // REG_QWORD
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: "1", fileSize: 3 * Mb));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: null));    // size unknown
    }

    [Fact]
    public void The_settings_key_of_a_volume_is_named_after_its_guid()
    {
        Assert.Equal("{a1b2c3d4-0000-1111-2222-333344445555}",
            RecycleBinSettings.VolumeKeyName(@"\\?\Volume{a1b2c3d4-0000-1111-2222-333344445555}\"));
        Assert.Equal("{A1B2C3D4-0000-1111-2222-333344445555}",
            RecycleBinSettings.VolumeKeyName(@"\\?\Volume{A1B2C3D4-0000-1111-2222-333344445555}"));
    }

    [Fact]
    public void Anything_but_a_volume_guid_path_names_no_settings_key()
    {
        Assert.Null(RecycleBinSettings.VolumeKeyName(""));
        Assert.Null(RecycleBinSettings.VolumeKeyName(@"C:\"));
        Assert.Null(RecycleBinSettings.VolumeKeyName(@"\\?\Volume{not-a-guid}\"));
        Assert.Null(RecycleBinSettings.VolumeKeyName(@"\\?\Volume{a1b2c3d4-0000-1111-2222-333344445555}\folder\"));
        Assert.Null(RecycleBinSettings.VolumeKeyName(@"\\?\Volume\"));
        Assert.Null(RecycleBinSettings.VolumeKeyName(@"\\server\share\Volume{a1b2c3d4-0000-1111-2222-333344445555}\"));
    }
}
