namespace Curio.App.Services;

/// <summary>Progress nobody shows.</summary>
internal sealed class NoProgress : IProgress<double>
{
    public static readonly NoProgress Instance = new();

    public void Report(double value)
    {
    }
}
