using System.Text;
using Curio.Core.Tags;

namespace Curio.Core.Export;

public enum NamePatternProblem { Empty, UnknownToken, UnclosedToken, UnclosedBracket, StrayBracket, NestedBracket, TooLong }

/// <summary>What is wrong with a pattern and where: <paramref name="Text"/> is the pattern from <paramref name="Start"/>, <paramref name="Length"/> long.</summary>
public sealed record NamePatternError(NamePatternProblem Problem, int Start, int Length, string Text);

/// <summary>
/// What one file puts into the tokens. <paramref name="Tags"/> holds the shown tag names by canonical group name;
/// <paramref name="Number"/> and <paramref name="Date"/> are already written out.
/// </summary>
public sealed record ExportValues(
    string Name,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Tags,
    FileRating? Rating,
    string Number,
    string Date,
    string Sha256,
    string? Md5);

/// <summary>
/// The name pattern of an export (spec §8.1): <c>{token}</c>, <c>[left out when a token inside is empty]</c>, "/" for a
/// subfolder, and <c>{{ }} [[ ]]</c> for the characters themselves. A token that is not built in names a tag group; a built-in
/// one wins over a group of the same name.
/// </summary>
public sealed class NamePattern
{
    private const int MaxLength = 500;
    private const int MaxValues = 3;

    private readonly IReadOnlyList<Piece> _pieces;

    private NamePattern(IReadOnlyList<Piece> pieces, NamePatternError? error, bool usesTags)
    {
        _pieces = pieces;
        Error = error;
        UsesTags = usesTags;
    }

    public NamePatternError? Error { get; }

    /// <summary>Whether <see cref="Fill"/> reads <see cref="ExportValues.Tags"/>.</summary>
    public bool UsesTags { get; }

    /// <summary>Reads <paramref name="text"/>; <paramref name="groups"/> are the canonical names of the tag groups.</summary>
    public static NamePattern Parse(string text, IReadOnlySet<string> groups)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(groups);
        if (text.Length > MaxLength) return Failed(NamePatternProblem.TooLong, text, MaxLength, text.Length - MaxLength);
        if (string.IsNullOrWhiteSpace(text)) return Failed(NamePatternProblem.Empty, text, 0, text.Length);

        var pieces = new List<Piece>();
        var target = pieces; // the pattern itself, or the bracket that is open
        var literal = new StringBuilder();
        var open = -1;
        var usesTags = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '{' or '}' or '[' or ']' && i + 1 < text.Length && text[i + 1] == c)
            {
                literal.Append(c);
                i++;
                continue;
            }

            if (c is not ('{' or '}' or '[' or ']' or '/'))
            {
                literal.Append(c);
                continue;
            }

            if (literal.Length > 0) target.Add(new Literal(literal.ToString()));
            literal.Clear();

            switch (c)
            {
                case '/':
                    target.Add(Slash.Instance);
                    break;
                case '[':
                    if (open >= 0) return Failed(NamePatternProblem.NestedBracket, text, i, 1);
                    open = i;
                    target = [];
                    break;
                case ']':
                    if (open < 0) return Failed(NamePatternProblem.StrayBracket, text, i, 1);
                    pieces.Add(new Optional(target));
                    target = pieces;
                    open = -1;
                    break;
                case '}':
                    return Failed(NamePatternProblem.StrayBracket, text, i, 1);
                default:
                    var end = text.AsSpan(i + 1).IndexOfAny("{}[]");
                    end = end < 0 ? text.Length : i + 1 + end;
                    if (end == text.Length || text[end] != '}') return Failed(NamePatternProblem.UnclosedToken, text, i, end - i);
                    var name = TagName.Canonical(text[(i + 1)..end]);
                    var kind = name switch
                    {
                        "name" => TokenKind.Name,
                        "rating" => TokenKind.Rating,
                        "number" => TokenKind.Number,
                        "date" => TokenKind.Date,
                        "hash" => TokenKind.Sha256,
                        "md5" => TokenKind.Md5,
                        not null when groups.Contains(name) => TokenKind.Group,
                        _ => (TokenKind?)null,
                    };
                    if (kind is null) return Failed(NamePatternProblem.UnknownToken, text, i, end - i + 1);
                    usesTags |= kind == TokenKind.Group;
                    target.Add(new Token(kind.Value, name!));
                    i = end;
                    break;
            }
        }

        if (open >= 0) return Failed(NamePatternProblem.UnclosedBracket, text, open, 1);
        if (literal.Length > 0) pieces.Add(new Literal(literal.ToString()));
        return new NamePattern(pieces, null, usesTags);
    }

    /// <summary>
    /// The raw parts of one file's name, split at the pattern's own "/" and nowhere else: a "/" or "\" in a value becomes "_".
    /// The parts can be empty or hostile; <see cref="ExportNames.Join"/> makes names of them.
    /// </summary>
    public IReadOnlyList<string> Fill(ExportValues values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (Error is not null) throw new InvalidOperationException("A pattern with an error cannot be filled.");

        var parts = new List<string>();
        var part = new StringBuilder();
        Append(_pieces);
        parts.Add(part.ToString());
        return parts;

        void Append(IReadOnlyList<Piece> pieces)
        {
            foreach (var piece in pieces)
            {
                switch (piece)
                {
                    case Literal literal:
                        part.Append(literal.Text);
                        break;
                    case Token token:
                        part.Append(Value(token, values));
                        break;
                    case Optional optional when optional.Pieces.All(p => p is not Token token || Value(token, values).Length > 0):
                        Append(optional.Pieces);
                        break;
                    case Slash:
                        parts.Add(part.ToString());
                        part.Clear();
                        break;
                }
            }
        }
    }

    /// <summary>The rating as names and text files write it; "" when there is none.</summary>
    public static string RatingWord(FileRating? rating) => rating switch
    {
        FileRating.General => "general",
        FileRating.Sensitive => "sensitive",
        FileRating.Questionable => "questionable",
        FileRating.Explicit => "explicit",
        _ => "",
    };

    private static string Value(Token token, ExportValues values)
    {
        var value = token.Kind switch
        {
            TokenKind.Name => values.Name,
            TokenKind.Rating => RatingWord(values.Rating),
            TokenKind.Number => values.Number,
            TokenKind.Date => values.Date,
            TokenKind.Sha256 => values.Sha256,
            TokenKind.Md5 => values.Md5 ?? "",
            _ => values.Tags.TryGetValue(token.Group, out var names) ? Joined(names) : "",
        };
        return value.Replace('/', '_').Replace('\\', '_');
    }

    private static string Joined(IReadOnlyList<string> names)
    {
        var shown = string.Join(", ", names.Order(StringComparer.OrdinalIgnoreCase).Take(MaxValues));
        return names.Count > MaxValues ? FormattableString.Invariant($"{shown} +{names.Count - MaxValues}") : shown;
    }

    private static NamePattern Failed(NamePatternProblem problem, string text, int start, int length) =>
        new([], new NamePatternError(problem, start, length, text.Substring(start, length)), false);

    private enum TokenKind { Name, Rating, Number, Date, Sha256, Md5, Group }

    private abstract record Piece;

    private sealed record Literal(string Text) : Piece;

    private sealed record Token(TokenKind Kind, string Group) : Piece;

    private sealed record Optional(IReadOnlyList<Piece> Pieces) : Piece;

    private sealed record Slash : Piece
    {
        public static readonly Slash Instance = new();
    }
}
