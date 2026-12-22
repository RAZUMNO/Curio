namespace Curio.Data.Maintenance;

/// <summary>
/// The library was restored from a backup and not all of its files could be looked at yet: what stops it is among the
/// findings. Nothing that judges the files can run until then.
/// </summary>
public sealed class RestorePendingException() : Exception("The restored database and the files are not brought together yet.");
