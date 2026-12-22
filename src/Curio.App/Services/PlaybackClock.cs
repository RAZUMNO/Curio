using Avalonia.Threading;

namespace Curio.App.Services;

/// <summary>The time the grid's playback runs on.</summary>
public interface IPlaybackClock
{
    /// <summary>Calls <paramref name="tick"/> on the UI thread every <paramref name="period"/> until disposed.</summary>
    IDisposable Every(TimeSpan period, Action tick);

    DateTime UtcNow { get; }
}

/// <summary>A dispatcher timer, below input: playback gives way to the user.</summary>
public sealed class DispatcherPlaybackClock : IPlaybackClock
{
    public DateTime UtcNow => DateTime.UtcNow;

    public IDisposable Every(TimeSpan period, Action tick)
    {
        ArgumentNullException.ThrowIfNull(tick);
        var timer = new DispatcherTimer(period, DispatcherPriority.Background, (_, _) => tick());
        timer.Start();
        return new Stop(timer);
    }

    private sealed class Stop(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}

/// <summary>Never ticks: nothing plays unless the app (or a test) gives a clock.</summary>
public sealed class StoppedPlaybackClock : IPlaybackClock
{
    public static readonly StoppedPlaybackClock Instance = new();

    public DateTime UtcNow => DateTime.UnixEpoch;

    public IDisposable Every(TimeSpan period, Action tick) => new Nothing();

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
