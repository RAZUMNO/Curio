namespace Curio.Core.Tags;

/// <summary>A file's content rating, stored as its number in <c>files.rating</c> (NULL: none).</summary>
public enum FileRating
{
    General = 0,
    Sensitive = 1,
    Questionable = 2,
    Explicit = 3,
}
