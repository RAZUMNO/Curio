namespace Curio.Data.Export;

/// <summary>
/// The export cannot go on until the user has done something about its target. The job ends Failed with
/// <paramref name="reason"/> as its error, keeps its rows and can be queued again; no other export waits for it.
/// </summary>
public sealed class ExportSetAsideException(string reason, Exception? innerException = null) : Exception(reason, innerException);
