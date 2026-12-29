using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Curio.App.Controls;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.App.ViewModels;
using Curio.App.Views;
using Curio.Core.Files;
using Curio.Core.Tags;
using Curio.Data.Library;
using Curio.Data.Maintenance;
using Curio.Data.Tags;
using Curio.Data.Tests;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Curio.App.Tests;

/// <summary>Every dialog: the marked button is the one Enter presses, it fits the smallest window, and the owner dims.</summary>
public sealed partial class DialogLookTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string LongName = "Очень длинное название папки с картинками, которое никуда не помещается целиком";

    public static TheoryData<string> AllDialogs =>
    [
        "confirm", "confirm-delete", "confirm-restore", "import", "export", "folder-picker", "folder-name", "tag-rename",
        "unused-tags", "restore-backup", "restore-empty", "move", "move-ended", "relocate", "settings",
    ];

    /// <summary>A dialog with realistic content, and what Enter did to it when no button was clicked.</summary>
    internal sealed class Subject(Window dialog) : IAsyncDisposable
    {
        public Window Dialog { get; } = dialog;

        /// <summary>The button whose work was done without a click (a dialog's own Enter handler), or null.</summary>
        public Func<string?> Done { get; set; } = () => null;

        /// <summary>Waits for what Enter started.</summary>
        public Func<Task> Settle { get; set; } = () => Task.CompletedTask;

        public Func<ValueTask> Cleanup { get; set; } = () => ValueTask.CompletedTask;

        public async ValueTask DisposeAsync()
        {
            Dialog.Close();
            await Cleanup();
        }
    }

    internal static async Task<Subject> CreateAsync(string name)
    {
        switch (name)
        {
            case "confirm":
                return new Subject(new ConfirmDialog(Strings.SettingsMoveConfirmTitle, Strings.SettingsMoveConfirmMessage,
                    Strings.SettingsMoveConfirmButton));
            case "confirm-delete":
                return new Subject(new ConfirmDialog(Strings.FoldersDeleteTitle,
                    "Delete the folder Japanese prints? Its 2 subfolders are deleted too. 84 files are in it or below it. " +
                    Strings.FoldersDeleteNoFile, Strings.FoldersDeleteConfirm, cancelByDefault: true, danger: true));
            case "confirm-restore":
                return new Subject(new ConfirmDialog(Strings.ConfirmRestoreTitle, Strings.ConfirmRestoreMessage,
                    Strings.ConfirmRestoreButton, cancelByDefault: true, danger: true));
            case "import":
            {
                var tmp = new TempDir();
                var vm = new ImportOptionsViewModel(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")),
                    new Curio.Core.Folders.FolderNode(1, null, "Japanese prints", "japanese prints", 0));
                vm.Complete(new ImportScan(["/a/1.png", "/a/2.png", "/a/b/3.png"], 2, 1,
                    new Dictionary<RecycleVolumeState, int> { [RecycleVolumeState.NoRecycleBin] = 1 }) { HasFolders = true });
                var dialog = new ImportOptionsDialog { DataContext = vm };
                var subject = new Subject(dialog) { Cleanup = () => { tmp.Dispose(); return ValueTask.CompletedTask; } };
                var closed = false;
                dialog.Closed += (_, _) => closed = true;
                subject.Done = () => closed && !vm.IsCancelled ? "ImportButton" : null;
                return subject;
            }

            case "export":
            {
                var f = await FolderFixture.OpenAsync(files: 7);
                await f.Host.Tags.EnsureTagAsync(new TagRequest(new TagRef("artist", "wlop"), "wlop"), Ct);
                var vm = new ExportViewModel(f.Host, f.Page.Ui, new ExportSource(f.Files, null)) { FreeSpace = _ => 120L << 30 };
                vm.Target = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(f.SettingsPath)!, "Pictures for Anna")).FullName;
                vm.Pattern = "[{artist}/]{number} {name}";
                await f.UntilAsync(() => !vm.IsPending, "the preview");
                var subject = new Subject(new ExportDialog { DataContext = vm }) { Cleanup = f.DisposeAsync };
                return subject;
            }

            case "folder-picker":
            {
                var f = await FolderFixture.OpenAsync(0);
                var prints = await f.FolderAsync("Japanese prints");
                await f.FolderAsync("Ukiyo-e", prints);
                await f.FolderAsync(LongName, prints);
                var paintings = await f.FolderAsync("Paintings");
                await f.FolderAsync("Botanical");
                var vm = new FolderPickerViewModel(() => f.Host.Folders.Tree, [paintings], 3);
                var subject = new Subject(new FolderPickerDialog { DataContext = vm }) { Cleanup = f.DisposeAsync };
                subject.Done = () => vm.Chosen is null ? null : "AddButton";
                return subject;
            }

            case "folder-name":
            {
                var vm = new FolderNameViewModel(Strings.FoldersRename, "New name for the folder Paintings.", Strings.CommonSave,
                    "Paintings");
                var done = false;
                vm.Closed += d => done = d;
                return new Subject(new TagNameDialog { DataContext = vm }) { Done = () => done ? "ConfirmButton" : null };
            }

            case "tag-rename":
            {
                var f = await TagsPageFixture.OpenAsync();
                await SearchTestSupport.SeedAsync(f.Host, 4);
                await f.Host.Tags.AddAsync([1, 2], [new TagRequest(new TagRef("character", "saber"), "Saber")], null, Ct);
                await f.Host.Tags.AddAsync([3], [new TagRequest(new TagRef("character", "saber_alter"), "Saber Alter")], null, Ct);
                var id = (await f.Host.Suggest.FindAsync("character", "saber_alter", Ct))!.Id;
                var shown = new TaskCompletionSource<TagNameDialogViewModel>();
                var release = new TaskCompletionSource();
                f.Dialogs.TagNameDialog = vm => { shown.SetResult(vm); return release.Task; };
                var running = f.Tags.Actions.RenameAsync(id);
                await TagsPageFixture.UntilAsync(() => shown.Task.IsCompleted, "the dialog");
                var vm = await shown.Task;
                await TagsPageFixture.UntilAsync(() => vm.Idle.IsCompleted, "the reads");
                var done = false;
                vm.Closed += d => done = d;
                return new Subject(new TagNameDialog { DataContext = vm })
                {
                    Done = () => done ? "ConfirmButton" : null,
                    Settle = async () =>
                    {
                        Dispatcher.UIThread.RunJobs();
                        await TagsPageFixture.UntilAsync(() => !vm.IsBusy && vm.Idle.IsCompleted, "the change");
                        Dispatcher.UIThread.RunJobs();
                    },
                    Cleanup = async () =>
                    {
                        vm.Cancel();
                        release.TrySetResult();
                        await TagsPageFixture.UntilAsync(() => running.IsCompleted, "the action");
                        await f.DisposeAsync();
                    },
                };
            }

            case "unused-tags":
            {
                string[] names = ["lonely", "test", "untitled", "character:old_character", "series:a_very_long_series_name_that_goes_on_and_on_and_cannot_fit"];
                var tags = names.Select((n, i) => new TagInfo(i + 1, Ref(n), Ref(n).Name, 0, null)).ToList();
                for (var i = 0; i < 20; i++) tags.Add(new TagInfo(100 + i, new TagRef("general", $"unused_{i:D2}"), $"unused {i:D2}", 0, null));
                var vm = new UnusedTagsViewModel(tags, canUndo: true);
                bool? delete = null;
                vm.Closed += d => delete = d;
                return new Subject(new UnusedTagsDialog { DataContext = vm })
                {
                    Done = () => delete switch { true => "DeleteButton", false => "CancelButton", _ => null },
                };
            }

            case "restore-backup":
            case "restore-empty":
            {
                BackupFile[] files = name == "restore-empty"
                    ? []
                    : [.. Enumerable.Range(1, 12).Select(i => new BackupFile($"/lib/backups/{i}.db",
                        new DateTimeOffset(2026, 3, 20 - i, 9, 30, 0, TimeSpan.Zero).ToUnixTimeMilliseconds(), 3_500_000 - (i * 1000),
                        i == 3 ? BackupKind.Replaced : BackupKind.Backup))];
                var restore = new RestoreBackupDialog { DataContext = new RestoreBackupViewModel(files, TimeZoneInfo.Utc) };
                var gone = false;
                restore.Closed += (_, _) => gone = true;
                // Closed without a click: its list's Enter, which answers no.
                return new Subject(restore) { Done = () => gone ? "CancelButton" : null };
            }

            case "move":
            case "move-ended":
            {
                var f = await SettingsFixture.CreateAsync();
                var gate = new TaskCompletionSource<MoveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var vm = new MoveFilesRootViewModel(f.Host, Path.Combine(f.Library.Tmp.Path, "Curio files"),
                    (_, _, progress, ct) => { progress.Report(0.4); return gate.Task.WaitAsync(ct); }, ImmediateUiDispatcher.Instance);
                var run = vm.RunAsync(Ct);
                async ValueTask Stop()
                {
                    vm.CancelCommand.Execute(null);
                    await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                    await f.DisposeAsync();
                }

                if (name == "move-ended")
                {
                    vm.CancelCommand.Execute(null);
                    await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);
                }

                return new Subject(new MoveFilesRootDialog { DataContext = vm }) { Cleanup = Stop };
            }

            case "relocate":
            {
                var vm = new RelocateViewModel("/media/usb/Curio files",
                    (_, _, _, _) => Task.FromResult(new RelocateReport(RelocateResult.MissingFiles, 4000, 12, 1)),
                    () => false, ImmediateUiDispatcher.Instance);
                await vm.StartCommand.ExecuteAsync(null);
                return new Subject(new RelocateDialog { DataContext = vm });
            }

            case "settings":
            {
                var f = await SettingsFixture.CreateAsync();
                var vm = await f.OpenAsync();
                var saved = false;
                var dialog = new SettingsWindow { DataContext = vm };
                vm.CloseRequested += () => saved = true;
                return new Subject(dialog)
                {
                    Done = () => saved ? "SaveButton" : null,
                    Settle = async () =>
                    {
                        await vm.SettledAsync();
                        Dispatcher.UIThread.RunJobs();
                    },
                    Cleanup = f.DisposeAsync,
                };
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    private static TagRef Ref(string name) =>
        name.Split(':') is [var group, var rest] ? new TagRef(group, rest) : new TagRef("general", name);

    private static MainWindow Owner(string variant = "dark")
    {
        var owner = new MainWindow
        {
            DataContext = UiTestHarness.DemoShell(0), Width = 900, Height = 560,
            RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light,
        };
        owner.Show();
        Dispatcher.UIThread.RunJobs();
        return owner;
    }

    private static void Open(Window dialog, Window owner, string variant = "dark")
    {
        dialog.RequestedThemeVariant = variant == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
        _ = dialog.ShowDialog(owner);
        Dispatcher.UIThread.RunJobs();
    }

    // Past the time in which a held key from before the dialog would repeat.
    private static void Arm(Window dialog)
    {
        var guard = dialog switch
        {
            ConfirmDialog d => d.Enter, ImportOptionsDialog d => d.Enter, ExportDialog d => d.Enter,
            FolderPickerDialog d => d.Enter, TagNameDialog d => d.Enter, UnusedTagsDialog d => d.Enter,
            RestoreBackupDialog d => d.Enter, SettingsWindow d => d.Enter, _ => null,
        };
        if (guard is not null) guard.Now = () => Environment.TickCount64 + 10_000;
    }

    private static Button[] Marked(Window window) =>
        [.. window.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("enter"))];

    private static void Press(Window window, Key key)
    {
        if (!window.IsVisible) return;
        var physical = key switch { Key.Tab => PhysicalKey.Tab, Key.Down => PhysicalKey.ArrowDown, _ => PhysicalKey.Enter };
        window.KeyPress(key, RawInputModifiers.None, physical, null);
        if (window.IsVisible) window.KeyRelease(key, RawInputModifiers.None, physical, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaTheory]
    [MemberData(nameof(AllDialogs))]
    public async Task The_button_Enter_presses_is_the_marked_one(string name)
    {
        // Every place Tab goes to, from the one the dialog opens on, once round and a few more.
        var failures = new List<string>();
        var seen = new HashSet<string>();
        var places = new HashSet<string>();
        for (var tabs = 0; tabs < 24; tabs++)
        {
            await using var subject = await CreateAsync(name);
            var dialog = subject.Dialog;
            var owner = Owner();
            try
            {
                Open(dialog, owner);
                Arm(dialog);
                for (var i = 0; i < tabs; i++) Press(dialog, Key.Tab);
                var focused = dialog.FocusManager?.GetFocusedElement() as Control;
                var place = $"{tabs}: {focused?.GetType().Name} {focused?.Name}";
                places.Add(Place(focused));
                var marked = Marked(dialog).Select(b => b.Name ?? b.Content?.ToString() ?? "?").ToList();
                string? clicked = null;
                dialog.AddHandler(Button.ClickEvent,
                    (_, e) => clicked ??= e.Source is Button b ? b.Name ?? b.Content?.ToString() ?? "?" : null,
                    handledEventsToo: true);

                Press(dialog, Key.Enter);
                await subject.Settle();

                var pressed = clicked ?? subject.Done();
                // A toggle takes Enter to flip itself: that presses no button of the dialog.
                if (focused is ToggleButton && clicked == focused.Name && marked.Count == 0) pressed = null;
                seen.Add(string.Join(',', marked));
                if (marked.Count > 1 || marked.SingleOrDefault() != pressed)
                    failures.Add($"{place}: marked [{string.Join(',', marked)}], Enter pressed {pressed ?? "nothing"}");
            }
            finally
            {
                owner.Close();
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures.Distinct()));
        // A dialog that Tab does not move in would pass the rest with one place.
        Assert.Equal(Places[name], places.Count);
    }

    // How many different places Tab visits, the one the dialog opens on among them ("nothing" counts where it opens so).
    private static readonly Dictionary<string, int> Places = new()
    {
        ["confirm"] = 3, ["confirm-delete"] = 2, ["confirm-restore"] = 2, ["import"] = 5, ["export"] = 17,
        ["folder-picker"] = 3, ["folder-name"] = 3, ["tag-rename"] = 4, ["unused-tags"] = 3, ["restore-backup"] = 3,
        ["restore-empty"] = 1, ["move"] = 2, ["move-ended"] = 2, ["relocate"] = 4, ["settings"] = 5,
    };

    private static string Place(Control? focused) =>
        focused is null ? "nothing" : $"{focused.GetType().Name} {focused.Name} {(focused as ContentControl)?.Content}";

    // What is in the dialog comes before its buttons, for Tab and for a screen reader.
    [AvaloniaTheory]
    [InlineData("relocate", "VerifyAllBox")]
    [InlineData("import", "RecreateFoldersBox")]
    [InlineData("export", "TargetBox")]
    public async Task Tab_goes_through_the_content_before_the_buttons(string name, string first)
    {
        await using var subject = await CreateAsync(name);
        var dialog = subject.Dialog;
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            dialog.FocusManager!.Focus(null);   // from the start of the dialog

            Press(dialog, Key.Tab);

            Assert.Equal(first, (dialog.FocusManager.GetFocusedElement() as Control)?.Name);
            var parts = dialog.GetVisualDescendants().OfType<Control>().Select(c => c.Name).Where(n => n is "Body" or "Foot");
            Assert.Equal(["Body", "Foot"], parts);
        }
        finally
        {
            owner.Close();
        }
    }

    // The mark says what Enter will do, and after typing that is not known until the new name has been looked up.
    [AvaloniaFact]
    public async Task No_button_is_marked_until_the_typed_tag_name_has_been_read()
    {
        await using var subject = await CreateAsync("tag-rename");
        var dialog = (TagNameDialog)subject.Dialog;
        var vm = (TagNameDialogViewModel)dialog.DataContext!;
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            Assert.Single(Marked(dialog));

            vm.Text = "character:someone_else";
            Assert.Empty(Marked(dialog));

            await TagsPageFixture.UntilAsync(() => vm.Idle.IsCompleted, "the reads");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ConfirmButton", Assert.Single(Marked(dialog)).Name);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_mark_follows_a_check_of_a_located_folder()
    {
        var gate = new TaskCompletionSource<RelocateReport>();
        var vm = new RelocateViewModel("/media/usb/Curio files", (_, _, _, _) => gate.Task, () => false, ImmediateUiDispatcher.Instance);
        var dialog = new RelocateDialog { DataContext = vm };
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            var start = dialog.FindControl<Button>("StartButton")!;
            Assert.Empty(Marked(dialog));   // before the check, Enter presses nothing

            start.Focus(NavigationMethod.Tab);
            Assert.Same(start, Assert.Single(Marked(dialog)));
            Press(dialog, Key.Enter);
            Assert.True(vm.IsRunning);
            Assert.Equal([], Marked(dialog).Where(b => !b.IsFocused || !b.IsVisible).Select(b => b.Name));

            gate.SetResult(new RelocateReport(RelocateResult.MissingFiles, 4000, 12, 1));
            await TagsPageFixture.UntilAsync(() => !vm.IsRunning, "the check");
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(Marked(dialog), b => !b.IsFocused || !b.IsEffectivelyVisible);
        }
        finally
        {
            gate.TrySetCanceled();
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_mark_follows_an_import_scan()
    {
        using var tmp = new TempDir();
        var vm = new ImportOptionsViewModel(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), null);
        var dialog = new ImportOptionsDialog { DataContext = vm };
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            Assert.Empty(Marked(dialog));

            vm.Complete(new ImportScan(["/a/1.png"], 0, 1, new Dictionary<RecycleVolumeState, int>()));
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("ImportButton", Assert.Single(Marked(dialog)).Name);
            await Task.CompletedTask;
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_mark_leaves_Export_while_the_pattern_is_wrong()
    {
        await using var subject = await CreateAsync("export");
        var vm = (ExportViewModel)subject.Dialog.DataContext!;
        var owner = Owner();
        try
        {
            Open(subject.Dialog, owner);
            Assert.Equal("ExportButton", Assert.Single(Marked(subject.Dialog)).Name);
            var pattern = vm.Pattern;

            vm.Pattern = "{nothing}";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasPatternError);
            Assert.Empty(Marked(subject.Dialog));

            vm.Pattern = pattern;
            await TagsPageFixture.UntilAsync(() => vm.CanExport, "the names");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("ExportButton", Assert.Single(Marked(subject.Dialog)).Name);
        }
        finally
        {
            owner.Close();
        }
    }

    // The focus stays on the disabled Delete, and Enter presses the default, Cancel.
    [AvaloniaFact]
    public async Task The_mark_goes_to_Cancel_when_the_focused_Delete_is_disabled()
    {
        await using var subject = await CreateAsync("unused-tags");
        var vm = (UnusedTagsViewModel)subject.Dialog.DataContext!;
        var owner = Owner();
        try
        {
            Open(subject.Dialog, owner);
            Arm(subject.Dialog);
            var delete = subject.Dialog.FindControl<Button>("DeleteButton")!;
            delete.Focus(NavigationMethod.Tab);
            Assert.Same(delete, Assert.Single(Marked(subject.Dialog)));

            foreach (var item in vm.Items) item.IsTicked = false;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("CancelButton", Assert.Single(Marked(subject.Dialog)).Name);
            Press(subject.Dialog, Key.Enter);
            Assert.Equal("CancelButton", subject.Done());
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [InlineData("merge")]
    [InlineData("suggestion")]
    public async Task No_button_is_marked_for_a_merge_or_a_picked_suggestion(string state)
    {
        await using var subject = await CreateAsync("tag-rename");
        var dialog = (TagNameDialog)subject.Dialog;
        var vm = (TagNameDialogViewModel)dialog.DataContext!;
        var owner = Owner();
        try
        {
            Open(dialog, owner);

            vm.Text = state == "merge" ? "character:saber" : "character:sab";
            await TagsPageFixture.UntilAsync(() => vm.Idle.IsCompleted, "the reads");
            Dispatcher.UIThread.RunJobs();
            if (state == "merge")
            {
                Assert.True(vm.IsMerge);
            }
            else
            {
                Assert.Single(Marked(dialog));
                Press(dialog, Key.Down);
                Assert.Equal(0, vm.SelectedIndex);
            }

            Assert.Empty(Marked(dialog));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void A_long_text_scrolls_by_keys_from_the_buttons()
    {
        var dialog = new ConfirmDialog("Restore a backup",
            string.Join(' ', Enumerable.Repeat(Strings.ConfirmRestoreMessage, 12)), "Restore");
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            var scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
            var end = scroll.Extent.Height - scroll.Viewport.Height;
            Assert.True(end > 0);
            dialog.FindControl<Button>("CancelButton")!.Focus(NavigationMethod.Tab);

            double After(PhysicalKey physical, Key key)
            {
                dialog.KeyPress(key, RawInputModifiers.None, physical, null);
                dialog.KeyRelease(key, RawInputModifiers.None, physical, null);
                Dispatcher.UIThread.RunJobs();
                return scroll.Offset.Y;
            }

            var line = After(PhysicalKey.ArrowDown, Key.Down);
            Assert.InRange(line, 1, end);
            Assert.Equal(0, After(PhysicalKey.ArrowUp, Key.Up));
            var page = After(PhysicalKey.PageDown, Key.PageDown);
            Assert.True(page > line || page == end);
            Assert.Equal(0, After(PhysicalKey.PageUp, Key.PageUp));
            Assert.Equal(end, After(PhysicalKey.End, Key.End), 0.5);
            Assert.Equal(0, After(PhysicalKey.Home, Key.Home));
        }
        finally
        {
            owner.Close();
        }
    }

    // What has the mark when the dialog opens.
    [AvaloniaTheory]
    [InlineData("confirm", "ConfirmButton")]
    [InlineData("confirm-delete", "CancelButton")]
    [InlineData("confirm-restore", "CancelButton")]
    [InlineData("import", "ImportButton")]
    [InlineData("export", "ExportButton")]
    [InlineData("settings", "SaveButton")]
    [InlineData("folder-picker", "AddButton")]
    [InlineData("folder-name", "ConfirmButton")]
    [InlineData("tag-rename", "ConfirmButton")]
    [InlineData("unused-tags", "CancelButton")]
    [InlineData("restore-backup", "CancelButton")]
    [InlineData("restore-empty", "CancelButton")]
    [InlineData("move", null)]
    [InlineData("move-ended", null)]
    [InlineData("relocate", null)]
    public async Task The_mark_when_a_dialog_opens(string name, string? marked)
    {
        await using var subject = await CreateAsync(name);
        var owner = Owner();
        try
        {
            Open(subject.Dialog, owner);
            Assert.Equal(marked is null ? [] : new[] { marked }, Marked(subject.Dialog).Select(b => b.Name));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaTheory]
    [MemberData(nameof(AllDialogs))]
    public async Task A_dialog_fits_the_smallest_window(string name)
    {
        foreach (var variant in new[] { "dark", "light" })
        {
            await using var subject = await CreateAsync(name);
            var dialog = subject.Dialog;
            var owner = Owner(variant);
            try
            {
                Open(dialog, owner, variant);
                Dispatcher.UIThread.RunJobs();
                Snapshots.Capture(dialog, $"mda-dialog-{name}-{variant}");

                Assert.InRange(dialog.ClientSize.Width, 1, 900);
                Assert.InRange(dialog.ClientSize.Height, 1, 560);
                var buttons = dialog.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.IsEffectivelyVisible && b.FindAncestorOfType<WindowButtons>() is null && b.Name is "CancelButton" or "ConfirmButton" or "ImportButton"
                        or "ExportButton" or "AddButton" or "DeleteButton" or "RestoreButton" or "CloseButton" or "StartButton" or "SaveButton")
                    .ToList();
                Assert.NotEmpty(buttons);
                foreach (var button in buttons)
                {
                    // With the 6 px of the outline round it.
                    var area = new Rect(button.TranslatePoint(default, dialog)!.Value, button.Bounds.Size).Inflate(6);
                    Assert.True(new Rect(dialog.ClientSize).Contains(area), $"{button.Name} outside: {area}");
                }

                // Nothing runs past the sides.
                foreach (var text in dialog.GetVisualDescendants().OfType<TextBlock>()
                             .Where(t => t.IsEffectivelyVisible && t.Bounds.Width > 0 && t.FindAncestorOfType<TextBox>() is null))
                {
                    var right = text.TranslatePoint(new Point(text.Bounds.Width, 0), dialog)!.Value.X;
                    Assert.True(right <= dialog.ClientSize.Width + 0.5, $"'{text.Text}' ends at {right}");
                }
            }
            finally
            {
                owner.Close();
            }
        }
    }

    [AvaloniaFact]
    public void A_long_text_scrolls_and_the_buttons_stay()
    {
        var dialog = new ConfirmDialog("Restore a backup",
            string.Join(' ', Enumerable.Repeat(Strings.ConfirmRestoreMessage, 5)), "Restore");
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            Assert.InRange(dialog.ClientSize.Height, 1, 560);
            var scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            var confirm = dialog.FindControl<Button>("ConfirmButton")!;
            Assert.True(confirm.TranslatePoint(new Point(0, confirm.Bounds.Height + 6), dialog)!.Value.Y <= dialog.ClientSize.Height);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void The_dialog_draws_its_own_frame()
    {
        var dialog = new ConfirmDialog("Clear unused tags?", "3 tags are on no file.", "Clear");
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            Assert.Equal(WindowDecorations.BorderOnly, dialog.WindowDecorations);
            var buttons = dialog.GetVisualDescendants().OfType<WindowButtons>().Single();
            Assert.False(buttons.CanMinimize);
            Assert.False(buttons.FindControl<Button>("MaximizeButton")!.IsVisible);
            var title = dialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Clear unused tags?");
            Assert.Equal(FontWeight.SemiBold, title.FontWeight);
            var close = buttons.FindControl<Button>("CloseButton")!;
            var closed = false;
            dialog.Closed += (_, _) => closed = true;
            close.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(closed);
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void Where_Cancel_is_the_default_it_stands_at_the_right_end()
    {
        foreach (var cancelByDefault in new[] { false, true })
        {
            var dialog = new ConfirmDialog("Delete folder?", "Delete the folder?", "Delete", cancelByDefault, danger: cancelByDefault);
            var owner = Owner();
            try
            {
                Open(dialog, owner);
                double X(string name) => dialog.FindControl<Button>(name)!.TranslatePoint(default, dialog)!.Value.X;
                Assert.Equal(cancelByDefault, X("CancelButton") > X("ConfirmButton"));
            }
            finally
            {
                owner.Close();
            }
        }
    }

    // Only the marked button is filled: a danger button without the mark is outlined in the danger colour.
    [AvaloniaFact]
    public void A_danger_button_is_filled_only_while_it_has_the_mark()
    {
        var dialog = new ConfirmDialog("Delete folder?", "Delete the folder?", "Delete", cancelByDefault: true, danger: true);
        var owner = Owner();
        try
        {
            Open(dialog, owner);
            var confirm = dialog.FindControl<Button>("ConfirmButton")!;
            Color Fill() => ((ISolidColorBrush?)confirm.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.ContentPresenter>()
                .First().Background)?.Color ?? Colors.Transparent;
            Color Token(string key)
            {
                Assert.True(Application.Current!.TryGetResource(key, ThemeVariant.Dark, out var value));
                return ((ISolidColorBrush)value!).Color;
            }

            Assert.Contains("danger", confirm.Classes);
            Assert.Equal(Colors.Transparent, Fill());
            Assert.Equal(Token("DangerBrush"), ((ISolidColorBrush)confirm.Foreground!).Color);
            confirm.Focus(NavigationMethod.Tab);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal([confirm], Marked(dialog));
            Assert.Equal(Token("DangerBrush"), Fill());
        }
        finally
        {
            owner.Close();
        }
    }

    // ---- the veil

    private static bool Dimmed(Window window)
    {
        var veil = window.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("veil"));
        return veil.IsEffectivelyVisible;
    }

    private static ConfirmDialog Question() => new("Delete folder?", "Delete the folder?", "Delete");

    [AvaloniaFact]
    public void The_owner_dims_until_the_last_dialog_closes()
    {
        var owner = Owner();
        try
        {
            Assert.False(Dimmed(owner));
            var first = Question();
            Open(first, owner);
            Assert.True(Dimmed(owner));
            var veil = owner.GetVisualDescendants().OfType<Border>().Single(b => b.Classes.Contains("veil"));
            Assert.False(veil.IsHitTestVisible);
            Assert.False(veil.Focusable);
            Assert.True(Application.Current!.TryGetResource("ShadeBrush", ThemeVariant.Dark, out var shade));
            Assert.Equal(((ISolidColorBrush)shade!).Color, ((ISolidColorBrush)veil.Background!).Color);
            // The header and the window buttons lie under it too.
            Assert.Equal(owner.ClientSize, veil.Bounds.Size);
            Snapshots.Capture(owner, "mda-dialog-veil-dark");

            // A second one over the first, and one beside it.
            var second = Question();
            Open(second, first);
            var third = Question();
            Open(third, owner);
            Assert.True(Dimmed(owner));
            Assert.True(Dimmed(first));
            second.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Dimmed(first));
            third.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.True(Dimmed(owner));
            first.Close();   // as Alt+F4 does
            Dispatcher.UIThread.RunJobs();
            Assert.False(Dimmed(owner));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void A_dialog_that_fails_or_leaves_while_it_opens_leaves_no_veil()
    {
        var owner = Owner();
        try
        {
            var failing = Question();
            failing.Opened += (_, _) => throw new InvalidOperationException("no");
            Assert.Throws<InvalidOperationException>(() => { _ = failing.ShowDialog(owner); });
            Assert.False(Dimmed(owner));
            failing.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Dimmed(owner));

            var leaving = Question();
            leaving.Opened += (_, _) => leaving.Close();
            Open(leaving, owner);
            Assert.False(Dimmed(owner));
        }
        finally
        {
            owner.Close();
        }
    }

    [AvaloniaFact]
    public void The_veil_goes_when_the_owner_closes()
    {
        var owner = new Window();
        owner.Show();
        Open(Question(), owner);
        Assert.Contains("dimmed", owner.Classes);
        owner.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.DoesNotContain("dimmed", owner.Classes);
    }

    [AvaloniaFact]
    public void Settings_and_the_tool_windows_dim_too()
    {
        foreach (var owner in new Window[] { new SettingsWindow(), new ReviewPeekWindow(), new MakeThumbnailWindow() })
        {
            owner.Show();
            try
            {
                var dialog = Question();
                Open(dialog, owner);
                Assert.True(Dimmed(owner), owner.GetType().Name);
                dialog.Close();
                Dispatcher.UIThread.RunJobs();
                Assert.False(Dimmed(owner), owner.GetType().Name);
            }
            finally
            {
                owner.Close();
            }
        }

        var under = Owner();
        try
        {
            var peek = new ReviewPeekWindow();
            _ = peek.ShowDialog(under);
            Dispatcher.UIThread.RunJobs();
            Assert.True(Dimmed(under));
            peek.Close();
            Dispatcher.UIThread.RunJobs();
            Assert.False(Dimmed(under));
        }
        finally
        {
            under.Close();
        }
    }

    // ---- the two questions that now start on Cancel

    [AvaloniaFact]
    public async Task Restore_and_Abandon_start_on_Cancel()
    {
        using var f = new HostFixture();
        using var tmp = new TempDir();
        var dialogs = new FakeDialogService { ConfirmAnswer = false };
        var shell = UiTestHarness.Shell(new AppSettingsStore(Path.Combine(tmp.Path, "settings.json")), f.Platform(), dialogs);
        shell.OpenForTests = (r, p, ct) => LibraryHost.OpenAsync(r, f.Platform(), p, ct, f.Options());
        await f.CreateAndCloseAsync();
        f.Sql("INSERT INTO settings(key, value) VALUES ('files_root_move_pending', 'not/an/absolute/path')");

        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        await shell.Banners.Single(b => b.Actions.Count == 2).Actions[1].RunCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ConfirmAbandonMoveTitle, Assert.Single(dialogs.Confirms).Title);
        Assert.Equal((true, true), (dialogs.LastCancelByDefault, dialogs.LastDanger));
        await shell.CloseLibraryAsync();

        // From the start page, a library that does not open.
        File.WriteAllBytes(Path.Combine(f.Root, "library.db"), [.. Enumerable.Repeat((byte)0x5A, 8192)]);
        foreach (var suffix in new[] { "-wal", "-shm" }) File.Delete(Path.Combine(f.Root, "library.db" + suffix));
        Directory.CreateDirectory(Path.Combine(f.Root, "backups"));
        File.WriteAllBytes(Path.Combine(f.Root, "backups", "library-20260101-000000.db"), [1]);
        await shell.OpenLibraryAsync(new HostOpenRequest(f.Root, false));
        var page = Assert.IsType<StartPageViewModel>(shell.CurrentPage);
        await page.RestoreCommand.ExecuteAsync(null);
        Assert.Equal(Strings.ConfirmRestoreTitle, dialogs.Confirms[^1].Title);
        Assert.Equal((true, true), (dialogs.LastCancelByDefault, dialogs.LastDanger));
    }
}
