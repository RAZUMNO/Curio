using Curio.Online.Updates;

namespace Curio.App.Services;

/// <summary>
/// The end of one close of the window: the library is let go, and only the update program is left to start. A disk that
/// stalls or a virus scanner must not keep the window open for that, so it takes at most 15 seconds, and it can be given
/// up (MU spec §7.3). From the UI thread.
/// </summary>
internal sealed class UpdateOnClose(UpdateService updates)
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(14);

    // After the limit: how long a cancelled install has to say that it started nothing.
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource _cancel = new();   // never disposed: a late install still reads it
    private readonly TaskCompletionSource _givenUp = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The user closes once more, or Windows shuts down: nothing is waited for, and nothing opened again.</summary>
    public void GiveUp()
    {
        _givenUp.TrySetResult();
        _cancel.Cancel();
    }

    /// <summary>
    /// Starts the update program. Returns why it was not started, when it is certain that it will not be either and the
    /// window may stay. Null when the window has to close: it was started, it cannot be ruled out that it still is, or
    /// the install was given up.
    /// </summary>
    public async Task<UpdateProblem?> RunAsync(bool restart)
    {
        var install = InstallAsync(restart);
        if (!await EndsWithinAsync(install, Limit))
        {
            _cancel.Cancel();
            if (!await EndsWithinAsync(install, Grace)) return null;
        }

        return _givenUp.Task.IsCompleted ? null : await install;
    }

    private async Task<UpdateProblem?> InstallAsync(bool restart)
    {
        // Asked here and not at the click: the question about unsaved settings can wait for minutes.
        if (await Task.Run(updates.OtherCopyRuns)) return UpdateProblem.InUse;
        return await updates.InstallAsync(restart, _cancel.Token);
    }

    // False when the time passed first, or the install was given up and has not come back yet.
    private async Task<bool> EndsWithinAsync(Task install, TimeSpan span)
    {
        using var timer = new CancellationTokenSource();
        await Task.WhenAny(install, updates.Delay(span, timer.Token), _givenUp.Task);
        await timer.CancelAsync();
        return install.IsCompleted;
    }
}
