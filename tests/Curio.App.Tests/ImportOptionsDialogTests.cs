using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Data.Tests;
using Xunit;

namespace Curio.App.Tests;

public class ImportOptionsDialogTests
{
    private static async Task<(ImportOptionsViewModel Vm, ImportOptionsDialog Dialog, Task<bool> Result, Window Owner)> ShowAsync(TempDir tmp)
    {
        var vm = new ImportOptionsViewModel(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")));
        var owner = new Window();
        owner.Show();
        var dialog = new ImportOptionsDialog { DataContext = vm };
        var result = dialog.ShowDialog<bool>(owner);
        Dispatcher.UIThread.RunJobs();
        await Task.Yield();
        return (vm, dialog, result, owner);
    }

    private static void Down(Window window, Key key, PhysicalKey physical)
    {
        if (!window.IsVisible) return;
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static void Press(Window window, Key key, PhysicalKey physical)
    {
        Down(window, key, physical);
        if (!window.IsVisible) return;
        window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    private static ImportScan TwoFiles() =>
        new(["/a.png", "/b.png"], 0, 1, new Dictionary<RecycleVolumeState, int> { [RecycleVolumeState.NoRecycleBin] = 1 });

    [AvaloniaFact]
    public async Task Enter_imports_once_the_scan_is_done_and_never_toggles_the_checkbox()
    {
        using var tmp = new TempDir();
        var (vm, dialog, result, owner) = await ShowAsync(tmp);
        var box = dialog.FindControl<CheckBox>("DeleteOriginalsBox")!;
        var import = dialog.FindControl<Button>("ImportButton")!;
        Assert.False(import.IsEffectivelyEnabled);
        box.Focus();
        Press(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.False(result.IsCompleted);
        Assert.False(vm.DeleteOriginals);

        box.IsChecked = true;
        Assert.True(vm.DeleteOriginals);
        vm.Complete(TwoFiles());
        Dispatcher.UIThread.RunJobs();
        Assert.True(import.IsEffectivelyEnabled);
        Snapshots.Capture(dialog, "import-options-dialog");
        Press(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.True(await result);
        Assert.True(vm.DeleteOriginals);
        Assert.False(vm.CancellationToken.IsCancellationRequested);
        owner.Close();
    }

    [AvaloniaTheory]
    [InlineData("escape")]
    [InlineData("button")]
    [InlineData("window")]
    [InlineData("library")]
    public async Task Every_way_of_closing_cancels_the_scan(string way)
    {
        using var tmp = new TempDir();
        var (vm, dialog, result, owner) = await ShowAsync(tmp);

        if (way == "escape") Press(dialog, Key.Escape, PhysicalKey.Escape);
        else if (way == "window") dialog.Close();
        else if (way == "library") vm.Cancel();
        else
        {
            dialog.FindControl<Button>("CancelButton")!.Focus();
            Press(dialog, Key.Enter, PhysicalKey.Enter);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.False(await result);
        Assert.True(vm.CancellationToken.IsCancellationRequested);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task An_Enter_held_from_before_the_dialog_opened_accepts_nothing()
    {
        using var tmp = new TempDir();
        var (vm, dialog, result, owner) = await ShowAsync(tmp);
        var now = 0L;
        dialog.Enter.Now = () => now;
        dialog.Enter.Opened();
        vm.Complete(TwoFiles());
        Dispatcher.UIThread.RunJobs();

        foreach (var at in new long[] { 500, 530, 5_000 })   // the key repeats
        {
            now = at;
            Down(dialog, Key.Enter, PhysicalKey.Enter);
        }

        Assert.False(result.IsCompleted);
        dialog.KeyRelease(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
        Down(dialog, Key.Enter, PhysicalKey.Enter);
        Assert.True(await result);
        owner.Close();
    }

    [AvaloniaFact]
    public async Task An_Enter_first_pressed_long_after_the_dialog_opened_accepts()
    {
        using var tmp = new TempDir();
        var (vm, dialog, result, owner) = await ShowAsync(tmp);
        var now = 0L;
        dialog.Enter.Now = () => now;
        dialog.Enter.Opened();
        vm.Complete(TwoFiles());
        now = 2_000;   // no held key would have been silent for so long

        Down(dialog, Key.Enter, PhysicalKey.Enter);

        Assert.True(await result);
        owner.Close();
    }
}
