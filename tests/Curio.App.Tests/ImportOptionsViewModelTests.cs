using System.Globalization;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.Core.Files;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ImportOptionsViewModelTests
{
    private static AppSettingsStore Settings(TempDir tmp) => new(Path.Combine(tmp.Path, "settings.json"));

    private static ImportScan Found(int files, RecycleVolumeState[]? states = null, int inside = 0, int unreadable = 0) =>
        new([.. Enumerable.Range(0, files).Select(i => $"/src/{i}.png")], inside, unreadable,
            (states ?? []).ToDictionary(s => s, _ => 1));

    [Fact]
    public void A_scan_failure_that_names_a_file_is_sanitized()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp));

        vm.Fail("cannot read cat\u202Egnp.exe");

        Assert.Contains(vm.ProblemLines, l => l.Contains("catgnp.exe", StringComparison.Ordinal));
        Assert.DoesNotContain(vm.ProblemLines, l => l.Contains('\u202E'));
    }

    [Fact]
    public void Remembers_delete_originals()
    {
        using var tmp = new TempDir();
        var store = Settings(tmp);
        store.Save(new AppSettings { LastLibraryPath = "/lib", DeleteOriginals = true });

        var first = new ImportOptionsViewModel(store);
        Assert.True(first.DeleteOriginals);
        first.DeleteOriginals = false;
        Assert.True(store.Load().DeleteOriginals);   // nothing is saved before the dialog is accepted

        Assert.False(first.Remember());
        Assert.Equal(new AppSettings { LastLibraryPath = "/lib", DeleteOriginals = false }, store.Load());
        Assert.False(new ImportOptionsViewModel(store).DeleteOriginals);
    }

    [Fact]
    public void Notes_only_when_ticked_and_state_not_available()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp));
        vm.Complete(Found(3, [RecycleVolumeState.Available, RecycleVolumeState.Unknown, RecycleVolumeState.NoRecycleBin, RecycleVolumeState.TurnedOff]));

        Assert.Empty(vm.VolumeNotes);
        vm.DeleteOriginals = true;
        Assert.Equal([Strings.ImportNoteNoRecycleBin, Strings.ImportNoteRecycleBinOff, Strings.ImportNoteRecycleUnknown], vm.VolumeNotes);
        vm.DeleteOriginals = false;
        Assert.Empty(vm.VolumeNotes);

        var available = new ImportOptionsViewModel(Settings(tmp)) { DeleteOriginals = true };
        available.Complete(Found(1, [RecycleVolumeState.Available]));
        Assert.Empty(available.VolumeNotes);
    }

    [Fact]
    public void Import_disabled_while_scanning_or_empty()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp));
        Assert.True(vm.Scanning);
        Assert.False(vm.CanImport);
        vm.ReportFound(7);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ImportScanning, 7), vm.CountText);
        Assert.False(vm.CanImport);

        vm.Complete(Found(2));
        vm.ReportFound(1);   // a progress report that arrives late changes nothing
        Assert.False(vm.Scanning);
        Assert.Equal(2, vm.FoundCount);
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.ImportFound, 2), vm.CountText);
        Assert.True(vm.CanImport);

        var empty = new ImportOptionsViewModel(Settings(tmp));
        empty.Complete(Found(0));
        Assert.False(empty.CanImport);
    }

    [Fact]
    public void Says_how_many_links_were_not_followed()
    {
        using var tmp = new TempDir();
        var one = new ImportOptionsViewModel(Settings(tmp));
        var two = new ImportOptionsViewModel(Settings(tmp));

        one.Complete(Found(0) with { SkippedLinks = 1 });
        two.Complete(Found(1) with { SkippedLinks = 2 });

        Assert.Equal(["1 link was not followed"], one.ProblemLines);
        Assert.Equal(["2 links were not followed"], two.ProblemLines);
    }

    [Fact]
    public void Shows_unreadable_folders_and_files_inside_the_library()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp));
        Assert.Empty(vm.ProblemLines);

        vm.Complete(Found(1, inside: 3, unreadable: 2));

        Assert.Equal(["2 items could not be read", "3 files are already inside the library folder"], vm.ProblemLines);
    }

    [Fact]
    public async Task Cancel_cancels_scan()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(Settings(tmp));
        var told = 0;
        vm.Cancelled += () => told++;

        vm.Cancel();
        vm.Cancel();

        Assert.True(vm.CancellationToken.IsCancellationRequested);
        Assert.Equal(1, told);
        Assert.False(vm.CanImport);
        await vm.ScanFinished;
    }
}
