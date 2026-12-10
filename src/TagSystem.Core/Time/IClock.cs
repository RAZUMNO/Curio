namespace TagSystem.Core.Time;

public interface IClock { long NowMs { get; } }

public sealed class SystemClock : IClock
{
    public static readonly SystemClock Instance = new();
    public long NowMs => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
