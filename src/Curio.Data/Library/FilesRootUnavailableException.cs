namespace Curio.Data.Library;

/// <summary>
/// The library is open without its files folder (<see cref="LibrarySession.FilesRootAvailable"/> is false), and what was
/// asked needs the files. Nothing was changed.
/// </summary>
public sealed class FilesRootUnavailableException() : Exception("The files folder is not available.");
