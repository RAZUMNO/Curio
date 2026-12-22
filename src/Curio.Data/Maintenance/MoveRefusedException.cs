namespace Curio.Data.Maintenance;

/// <summary>
/// A files-root move (or its abandon) is refused as things are now: <see cref="Exception.Message"/> is one of
/// <see cref="MoveFilesRoot"/>'s message keys. Nothing that the move had not already done was done, and a pending move
/// stays pending. Every refusal has this type (a refused target argument is an <see cref="ArgumentException"/>), so that
/// the open can turn any of them into a notice and go on.
/// </summary>
public sealed class MoveRefusedException : InvalidOperationException
{
    public MoveRefusedException()
    {
    }

    public MoveRefusedException(string message)
        : base(message)
    {
    }

    public MoveRefusedException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
