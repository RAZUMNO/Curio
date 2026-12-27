namespace Curio.App.ViewModels;

/// <summary>
/// Drops a press while an earlier one still runs. For commands that open a picker or a dialog: a command that is
/// disabled while it runs takes the focus from its button, and Enter's mark jumps to the default button.
/// </summary>
internal sealed class OneAtATime
{
    private bool _busy;

    public async Task RunAsync(Func<Task> run)
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await run();
        }
        finally
        {
            _busy = false;
        }
    }
}
