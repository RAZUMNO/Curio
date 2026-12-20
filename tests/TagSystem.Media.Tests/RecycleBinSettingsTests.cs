using TagSystem.Core.Files;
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
    private const long Gb = 1024 * Mb;
    private const long Volume = 100 * Gb;   // 5% of it is exactly 5 GB

    [Fact]
    public void A_volume_whose_bin_is_turned_off_keeps_every_file()
    {
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: null, fileSize: 5, volumeSize: Volume));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: 100, fileSize: 5, volumeSize: Volume));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 1, maxCapacityMb: null, fileSize: null, volumeSize: null));
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(nukeOnDelete: 2, maxCapacityMb: null, fileSize: 5, volumeSize: Volume));   // any non-zero DWORD
    }

    [Fact]
    public void A_file_larger_than_the_bins_maximum_size_is_kept()
    {
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: 3 * Mb, volumeSize: Volume));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: 1, fileSize: Mb + 1, volumeSize: null));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 0, fileSize: 1, volumeSize: Volume));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 4096, fileSize: (4096 * Mb) + 1, volumeSize: Volume));
    }

    [Fact]
    public void A_file_that_fits_the_bin_may_be_recycled()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: Mb, volumeSize: Volume));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 4096, fileSize: 4096 * Mb, volumeSize: Volume));   // MB × 2^20 without a 32-bit overflow
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: -1, fileSize: 5_000_000 * Mb, volumeSize: Volume));   // DWORD 0xFFFFFFFF MB
    }

    [Fact]
    public void An_explicit_maximum_size_counts_instead_of_the_default_share_of_the_volume()
    {
        // 8 GB is more than 5% of the volume, but this bin may hold 10 GB.
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 10_240, fileSize: 8 * Gb, volumeSize: Volume));
    }

    [Fact]
    public void Without_a_maximum_size_a_file_larger_than_5_percent_of_its_volume_is_kept()
    {
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: (5 * Gb) + 1, volumeSize: Volume));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 3 * Mb, volumeSize: 40 * Mb));   // 5% is 2 MB
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 51, volumeSize: 1001));   // 5% is 50.05 bytes
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: long.MaxValue, volumeSize: Volume));
    }

    [Fact]
    public void Without_a_maximum_size_a_file_within_5_percent_of_its_volume_may_be_recycled()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: 5 * Gb, volumeSize: Volume));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: (5 * Gb) - 1, volumeSize: Volume));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 50, volumeSize: 1001));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 5 * Gb, volumeSize: long.MaxValue));
    }

    [Fact]
    public void A_maximum_size_that_is_not_a_dword_counts_as_absent()
    {
        // REG_SZ "1" and REG_QWORD 1 are not read as 1 MB: the default share of the volume applies.
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: "1", fileSize: 3 * Mb, volumeSize: Volume));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1L, fileSize: 3 * Mb, volumeSize: Volume));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: "1", fileSize: (5 * Gb) + 1, volumeSize: Volume));
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1L, fileSize: (5 * Gb) + 1, volumeSize: Volume));
    }

    [Fact]
    public void Without_a_maximum_size_on_a_volume_of_unknown_size_the_file_is_kept()
    {
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: 3 * Mb, volumeSize: null));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: long.MaxValue, volumeSize: null));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: "1", fileSize: 3 * Mb, volumeSize: null));
        // A maximum size settles the capacity without the volume's size.
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: 3 * Mb, volumeSize: null));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 4, fileSize: 3 * Mb, volumeSize: null));
    }

    [Fact]
    public void Values_that_are_not_dwords_leave_the_bin_on_and_a_file_of_unknown_size_is_kept()
    {
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: "1", maxCapacityMb: null, fileSize: 5, volumeSize: Volume));   // REG_SZ, not a DWORD
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 1L, maxCapacityMb: null, fileSize: 5, volumeSize: Volume));    // REG_QWORD
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: null, volumeSize: Volume));     // size unknown
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: null, volumeSize: 40 * Mb));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: null, volumeSize: null));
    }

    [Fact]
    public void A_settings_key_that_cannot_be_read_keeps_the_file_but_not_before_the_bin_off_question()
    {
        // The maximum size may be hidden in the unreadable key: nothing says the file fits.
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: null, maxCapacityMb: null, fileSize: 3 * Mb, volumeSize: Volume, default, settingsUnreadable: true));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: 4096, fileSize: 3 * Mb, volumeSize: Volume, default, settingsUnreadable: true));
        // A policy that turns the bin off still says so; the sink would stop that delete.
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: 3 * Mb, volumeSize: Volume, new() { MachineNoRecycleFiles = 1 }, settingsUnreadable: true));
    }

    [Fact]
    public void A_policy_that_turns_the_bin_off_keeps_every_file()
    {
        Assert.Equal(BinTurnedOff, JudgeSmallFile(new() { UserNoRecycleFiles = 1 }));
        Assert.Equal(BinTurnedOff, JudgeSmallFile(new() { MachineNoRecycleFiles = 1 }));
        Assert.Equal(BinTurnedOff, JudgeSmallFile(new() { UserNoRecycleFiles = 2 }));   // any non-zero DWORD
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: null, volumeSize: null, new() { UserNoRecycleFiles = 1 }));
    }

    [Fact]
    public void A_policy_of_zero_leaves_the_volumes_own_setting_to_turn_the_bin_off()
    {
        // As the shell reads a policy, 0 restricts nothing: it does not turn the bin back on.
        Assert.Equal(BinTurnedOff, RecycleBinSettings.Judge(
            nukeOnDelete: 1, maxCapacityMb: null, fileSize: 5, volumeSize: Volume, new() { MachineNoRecycleFiles = 0, UserNoRecycleFiles = 0 }));
        Assert.Equal(MayRecycle, JudgeSmallFile(new() { MachineNoRecycleFiles = 0, UserNoRecycleFiles = 0 }));
    }

    [Fact]
    public void The_machine_policy_counts_before_the_users()
    {
        Assert.Equal(MayRecycle, JudgeSmallFile(new() { MachineNoRecycleFiles = 0, UserNoRecycleFiles = 1 }));
        Assert.Equal(BinTurnedOff, JudgeSmallFile(new() { MachineNoRecycleFiles = 1, UserNoRecycleFiles = 0 }));

        // 1% of the volume is 1 GB, 10% is 10 GB.
        Assert.Equal(MayRecycle, Judge2GbFile(new() { MachineRecycleBinSize = 10, UserRecycleBinSize = 1 }));
        Assert.Equal(FileTooBig, Judge2GbFile(new() { MachineRecycleBinSize = 1, UserRecycleBinSize = 10 }));
    }

    [Fact]
    public void A_size_policy_sets_the_bins_size_as_a_share_of_the_volume()
    {
        var tenPercent = new RecycleBinPolicies { UserRecycleBinSize = 10 };
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: (10 * Gb) + 1, volumeSize: Volume, tenPercent));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 10 * Gb, volumeSize: Volume, tenPercent));

        // Below and above the 5% that counts without a policy.
        Assert.Equal(FileTooBig, Judge2GbFile(new() { MachineRecycleBinSize = 1 }));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: 8 * Gb, volumeSize: Volume, new() { UserRecycleBinSize = 50 }));

        var zeroPercent = new RecycleBinPolicies { UserRecycleBinSize = 0 };
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 1, volumeSize: Volume, zeroPercent));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 0, volumeSize: Volume, zeroPercent));
    }

    [Fact]
    public void A_size_policy_counts_instead_of_the_bins_maximum_size()
    {
        var tenPercent = new RecycleBinPolicies { UserRecycleBinSize = 10 };
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 20_480, fileSize: 15 * Gb, volumeSize: Volume, tenPercent));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: 1, fileSize: 3 * Mb, volumeSize: Volume, tenPercent));
    }

    [Fact]
    public void A_size_policy_counts_whole_megabytes_rounded_down()
    {
        // 10% of 1005 MB is 100.5 MB: the bin holds 100 MB.
        var tenPercent = new RecycleBinPolicies { UserRecycleBinSize = 10 };
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: (100 * Mb) + 1, volumeSize: 1005 * Mb, tenPercent));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 100 * Mb, volumeSize: 1005 * Mb, tenPercent));

        // 30% of 1003.75 MB is 301.125 MB, but of the volume's 1003 whole MB it is 300.9 MB: the bin holds 300 MB.
        var thirtyPercent = new RecycleBinPolicies { UserRecycleBinSize = 30 };
        Assert.Equal(FileTooBig, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: (300 * Mb) + 1, volumeSize: (1003 * Mb) + (768 * 1024), thirtyPercent));
    }

    [Fact]
    public void A_size_policy_over_100_percent_is_the_whole_volume()
    {
        var allOfIt = new RecycleBinPolicies { UserRecycleBinSize = -1 };   // DWORD 0xFFFFFFFF %
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: Volume, volumeSize: Volume, allOfIt));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: long.MaxValue / 2, volumeSize: long.MaxValue, allOfIt));
        Assert.Equal(MayRecycle, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: long.MaxValue / 2, volumeSize: long.MaxValue, new() { UserRecycleBinSize = 200 }));
    }

    [Fact]
    public void A_size_policy_on_a_volume_of_unknown_size_keeps_the_original()
    {
        // The policy replaces MaxCapacity, so the bin's real size is unknown: never fall back to MaxCapacity.
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: 1, fileSize: 3 * Mb, volumeSize: null, new() { UserRecycleBinSize = 50 }));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: null, fileSize: 3 * Mb, volumeSize: null, new() { UserRecycleBinSize = 50 }));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: 4, fileSize: 3 * Mb, volumeSize: null, new() { UserRecycleBinSize = 0 }));
        Assert.Equal(SizeUnknown, RecycleBinSettings.Judge(
            nukeOnDelete: 0, maxCapacityMb: 10_240, fileSize: 2 * Gb, volumeSize: null, new() { MachineRecycleBinSize = 1 }));
    }

    [Fact]
    public void Policy_values_that_are_not_dwords_count_as_absent()
    {
        Assert.Equal(MayRecycle, JudgeSmallFile(new() { UserNoRecycleFiles = "1" }));    // REG_SZ
        Assert.Equal(MayRecycle, JudgeSmallFile(new() { MachineNoRecycleFiles = 1L }));  // REG_QWORD
        Assert.Equal(BinTurnedOff, JudgeSmallFile(new() { MachineNoRecycleFiles = "0", UserNoRecycleFiles = 1 }));

        Assert.Equal(MayRecycle, Judge2GbFile(new() { UserRecycleBinSize = "1" }));   // the default 5% applies
        Assert.Equal(FileTooBig, Judge2GbFile(new() { MachineRecycleBinSize = 10L, UserRecycleBinSize = 1 }));
    }

    private static RecycleBinSettingsVerdict JudgeSmallFile(RecycleBinPolicies policies) =>
        RecycleBinSettings.Judge(nukeOnDelete: 0, maxCapacityMb: null, fileSize: 5, volumeSize: Volume, policies);

    private static RecycleBinSettingsVerdict Judge2GbFile(RecycleBinPolicies policies) =>
        RecycleBinSettings.Judge(nukeOnDelete: null, maxCapacityMb: null, fileSize: 2 * Gb, volumeSize: Volume, policies);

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

    [Fact]
    public void Each_verdict_that_keeps_a_file_names_its_own_result()
    {
        Assert.Null(RecycleBinSettings.KeptFor(MayRecycle));
        Assert.Equal(RecycleResult.RecycleBinOff, RecycleBinSettings.KeptFor(BinTurnedOff));
        Assert.Equal(RecycleResult.TooBigForRecycleBin, RecycleBinSettings.KeptFor(FileTooBig));
        Assert.Equal(RecycleResult.SizeUnknown, RecycleBinSettings.KeptFor(SizeUnknown));
    }

    [Fact]
    public void Only_may_recycle_lets_a_file_reach_the_bin()
    {
        // Fail safe (ST-M1-3): a verdict KeptFor does not name, such as one added later, keeps the file rather than let
        // IFileOperation delete a file too big for the bin permanently.
        foreach (var verdict in Enum.GetValues<RecycleBinSettingsVerdict>().Where(v => v != MayRecycle))
            Assert.NotNull(RecycleBinSettings.KeptFor(verdict));
        Assert.Equal(RecycleResult.SizeUnknown, RecycleBinSettings.KeptFor((RecycleBinSettingsVerdict)99));
    }

    [Fact]
    public void A_volume_whose_bin_is_turned_off_is_turned_off()
    {
        Assert.Equal(RecycleVolumeState.TurnedOff, RecycleBinSettings.JudgeVolume(nukeOnDelete: 1));
        Assert.Equal(RecycleVolumeState.TurnedOff, RecycleBinSettings.JudgeVolume(nukeOnDelete: 2));
        Assert.Equal(RecycleVolumeState.TurnedOff, RecycleBinSettings.JudgeVolume(nukeOnDelete: 0, new RecycleBinPolicies { UserNoRecycleFiles = 1 }));
        Assert.Equal(RecycleVolumeState.TurnedOff, RecycleBinSettings.JudgeVolume(nukeOnDelete: null, new RecycleBinPolicies { MachineNoRecycleFiles = 1, UserNoRecycleFiles = 0 }));
        Assert.Equal(RecycleVolumeState.TurnedOff, RecycleBinSettings.JudgeVolume(nukeOnDelete: 1, settingsUnreadable: true));   // what was read says off
    }

    [Fact]
    public void A_volume_whose_bin_is_on_is_available()
    {
        Assert.Equal(RecycleVolumeState.Available, RecycleBinSettings.JudgeVolume(nukeOnDelete: null));
        Assert.Equal(RecycleVolumeState.Available, RecycleBinSettings.JudgeVolume(nukeOnDelete: 0));
        Assert.Equal(RecycleVolumeState.Available, RecycleBinSettings.JudgeVolume(nukeOnDelete: "1"));   // not a DWORD: absent
        Assert.Equal(RecycleVolumeState.Available, RecycleBinSettings.JudgeVolume(nukeOnDelete: 0, new RecycleBinPolicies { MachineNoRecycleFiles = 0, UserNoRecycleFiles = 1 }));   // HKLM counts first
        Assert.Equal(RecycleVolumeState.Available, RecycleBinSettings.JudgeVolume(nukeOnDelete: 0, new RecycleBinPolicies { UserRecycleBinSize = 0 }));   // size is not this question
    }

    [Fact]
    public void A_volume_whose_settings_cannot_be_read_is_unknown() =>
        Assert.Equal(RecycleVolumeState.Unknown, RecycleBinSettings.JudgeVolume(nukeOnDelete: null, settingsUnreadable: true));

    [Theory]
    [InlineData(RecycleVolumeState.TurnedOff, RecycleResult.RecycleBinOff)]
    [InlineData(RecycleVolumeState.Available, RecycleResult.NoRecycleBin)]
    [InlineData(RecycleVolumeState.NoRecycleBin, RecycleResult.NoRecycleBin)]
    [InlineData(RecycleVolumeState.Unknown, RecycleResult.NoRecycleBin)]
    public void A_delete_the_guard_refused_is_named_by_the_volume_now(RecycleVolumeState now, RecycleResult expected) =>
        Assert.Equal(expected, RecycleBinSettings.RefusedResult(now));
}
