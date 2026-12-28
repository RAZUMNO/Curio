using System.Globalization;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Curio.App.Resources;
using Curio.App.Services;
using Curio.Core.Updates;
using Xunit;

namespace Curio.App.Tests;

/// <summary>The message "Curio 0.2.0 is ready" (MU spec §7.2).</summary>
public class UpdateMessageTests
{
    private static readonly Version Next = UpdateRig.Next;

    private static string Ready(Version version) =>
        string.Format(CultureInfo.CurrentCulture, Strings.UpdateReady, ReleaseVersion.Text(version));

    private static ToastMessage Message(UpdateRig rig)
    {
        var message = Assert.IsType<ToastMessage>(rig.Toasts.Current);
        Assert.Equal(Ready(Next), message.Text);
        Assert.True(message.IsNews);
        Assert.Equal([Strings.UpdateRestart, Strings.UpdateNews], message.Actions.Select(a => a.Label));
        return message;
    }

    [AvaloniaFact]
    public async Task The_message_comes_once_per_version_and_run()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);

        rig.Toasts.Close(Message(rig));
        await rig.CheckAsync();

        Assert.Null(rig.Toasts.Current);
        var later = new Version(Next.Major, Next.Minor + 1, 0);
        await rig.FindAsync(later);
        Assert.Equal(Ready(later), rig.Toasts.Current?.Text);
    }

    [AvaloniaFact]
    public async Task A_version_still_ready_at_the_start_is_told()
    {
        await using var rig = new UpdateRig(u => u.OnDisk = FakeUpdater.Ready(Next));

        rig.Service.Start();
        await rig.ServiceDelay.NextAsync();
        Dispatcher.UIThread.RunJobs();

        Message(rig);
    }

    [AvaloniaFact]
    public async Task With_automatic_updates_off_a_leftover_download_is_not_told_but_one_asked_for_is()
    {
        await using var rig = new UpdateRig(u => u.OnDisk = FakeUpdater.Ready(Next), s => s with { GetUpdates = false });
        rig.Service.Start();
        await rig.ServiceDelay.NextAsync();
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Next, rig.Service.Ready?.Version);
        Assert.Null(rig.Toasts.Current);

        rig.Updater.Offered = FakeUpdater.Offer(Next);
        await rig.Updates.CheckCommand.ExecuteAsync(null);

        Message(rig);
    }

    [AvaloniaFact]
    public async Task A_version_that_could_not_be_installed_is_not_told_as_ready()
    {
        await using var rig = new UpdateRig(u => u.OnDisk = FakeUpdater.Ready(Next),
            s => s with { UpdateTried = ReleaseVersion.Text(Next) });

        rig.Service.Start();
        await rig.ServiceDelay.NextAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Null(rig.Toasts.Current);
        Assert.True(rig.Updates.ShowRestart);
    }

    [AvaloniaFact]
    public async Task The_message_waits_behind_an_undo_and_an_error_and_comes_back()
    {
        await using var rig = new UpdateRig();
        var undo = new ToastMessage("moved", [new ToastAction("Undo", () => Task.CompletedTask)]);
        rig.Toasts.Show(undo);
        await rig.FindAsync(Next);
        Assert.Same(undo, rig.Toasts.Current);

        rig.Toasts.Close(undo);
        var message = Message(rig);
        var error = new ToastMessage("failed", []);
        rig.Toasts.Show(error);
        Assert.Same(error, rig.Toasts.Current);
        Assert.True(rig.Toasts.IsPending(message));

        // The error's six seconds end.
        var back = new TaskCompletionSource();
        rig.Toasts.Changed += t =>
        {
            if (ReferenceEquals(t, message)) back.TrySetResult();
        };
        (await rig.ToastDelay.NextAsync()).End.SetResult();
        await back.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);

        Assert.Same(message, rig.Toasts.Current);
        // It never hides by itself.
        Assert.False(rig.ToastDelay.AskedAgain);
    }

    [AvaloniaFact]
    public async Task An_import_report_does_not_replace_the_message()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var message = Message(rig);
        var report = new ToastMessage("12 files imported", [new ToastAction("Show", () => Task.CompletedTask)]) { IsReport = true };

        rig.Toasts.Show(report);
        Assert.Same(report, rig.Toasts.Current);
        rig.Toasts.Close(report);

        Assert.Same(message, rig.Toasts.Current);
    }

    [AvaloniaFact]
    public async Task Closing_the_library_keeps_the_message()
    {
        await using var rig = new UpdateRig();
        await rig.Shell.OpenLibraryAsync(new HostOpenRequest(rig.Library.Root, true));
        await rig.FindAsync(Next);
        var message = Message(rig);

        await rig.Shell.CloseLibraryAsync();

        Assert.False(rig.Shell.HasLibrary);
        Assert.Same(message, rig.Toasts.Current);
    }

    [AvaloniaFact]
    public async Task A_withdrawn_version_takes_its_message_away()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var message = Message(rig);
        var error = new ToastMessage("failed", []);
        rig.Toasts.Show(error);

        rig.Updater.Offered = null;
        await rig.CheckAsync();

        Assert.False(rig.Toasts.IsPending(message));
        Assert.Same(error, rig.Toasts.Current);
    }

    [AvaloniaFact]
    public async Task A_withdrawn_version_that_comes_back_is_told_again()
    {
        await using var rig = new UpdateRig(stored: s => s with { GetTestVersions = true });
        rig.Updater.OfferedToTesters = FakeUpdater.Offer(Next, test: true);
        await rig.CheckAsync();
        var message = Message(rig);
        // Behind an error: still in the line, not closed.
        var error = new ToastMessage("failed", []);
        rig.Toasts.Show(error);

        await Switch(rig, tests: false);
        Assert.False(rig.Toasts.IsPending(message));
        rig.Toasts.Close(error);
        Assert.Null(rig.Toasts.Current);

        await Switch(rig, tests: true);

        Message(rig);
    }

    [AvaloniaFact]
    public async Task A_message_that_was_closed_stays_closed_when_its_version_comes_back()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        rig.Toasts.Close(Message(rig));

        rig.Updater.Offered = null;
        await rig.CheckAsync();
        await rig.FindAsync(Next);

        Assert.Equal(Next, rig.Service.Ready?.Version);
        Assert.Null(rig.Toasts.Current);
    }

    private static async Task Switch(UpdateRig rig, bool tests)
    {
        rig.Updates.Tests = tests;
        await rig.Updates.Saving;
        await rig.Service.WhenIdle;
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task What_is_new_opens_the_release_page_and_keeps_the_message()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(new Version(AppVersion.Current.Major + 1, 2, 0));
        var message = rig.Toasts.Current!;

        await rig.Toasts.RunAsync(message, message.Actions[1]);

        var version = $"{AppVersion.Current.Major + 1}.2.0";
        Assert.Equal([new Uri($"https://github.com/RAZUMNO/Curio/releases/tag/v{version}")], rig.Pages.Opened);
        Assert.Same(message, rig.Toasts.Current);
    }

    [AvaloniaFact]
    public async Task What_is_new_with_no_browser_says_the_address()
    {
        await using var rig = new UpdateRig();
        rig.Pages.Fails = true;
        await rig.FindAsync(Next);
        var message = Message(rig);

        await rig.Toasts.RunAsync(message, message.Actions[1]);

        var address = $"https://github.com/RAZUMNO/Curio/releases/tag/v{ReleaseVersion.Text(Next)}";
        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateNewsFailed, address), rig.Toasts.Current?.Text);
        Assert.Empty(rig.Toasts.Current!.Actions);
        Assert.True(rig.Toasts.IsPending(message));
    }

    [AvaloniaFact]
    public async Task The_sentence_that_the_download_is_gone_ends_when_a_version_is_ready_again()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var message = Message(rig);
        rig.Updater.OnDisk = null;
        await rig.Toasts.RunAsync(message, message.Actions[0]);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Strings.UpdateGone, rig.Updates.StateText);

        // Another window has downloaded it, and this one asks the disk: no look finishes.
        rig.Updater.OnDisk = FakeUpdater.Ready(Next);
        Assert.Null(await rig.Service.CheckReadyAsync());
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(string.Format(CultureInfo.CurrentCulture, Strings.UpdateReady, ReleaseVersion.Text(Next)), rig.Updates.StateText);
        Assert.NotEqual(Strings.UpdateGone, rig.Toasts.Current?.Text);
    }

    [AvaloniaFact]
    public async Task Restart_now_with_the_download_gone_says_so_in_a_message_too()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var message = Message(rig);
        rig.Updater.OnDisk = null;

        await rig.Toasts.RunAsync(message, message.Actions[0]);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(Strings.UpdateGone, rig.Toasts.Current?.Text);
        Assert.Equal(Strings.UpdateGone, rig.Updates.StateText);
    }

    [AvaloniaFact]
    public async Task Restart_now_keeps_the_message_and_says_why_not()
    {
        await using var rig = new UpdateRig();
        await rig.FindAsync(Next);
        var message = Message(rig);
        rig.Updater.OtherCopy = true;

        await rig.Toasts.RunAsync(message, message.Actions[0]);

        Assert.Equal(Strings.UpdateOtherCopy, rig.Toasts.Current?.Text);
        Assert.True(rig.Toasts.IsPending(message));
    }
}
