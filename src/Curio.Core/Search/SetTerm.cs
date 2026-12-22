namespace Curio.Core.Search;

/// <summary>The files a part of a query matches: those in <paramref name="Set"/>, or with <paramref name="Not"/> all others.</summary>
public readonly record struct SetTerm(FileSet Set, bool Not)
{
    public SetTerm Negate() => this with { Not = !Not };

    public static SetTerm And(SetTerm a, SetTerm b) => (a.Not, b.Not) switch
    {
        (false, false) => new(a.Set.And(b.Set), false),
        (false, true) => new(a.Set.AndNot(b.Set), false),
        (true, false) => new(b.Set.AndNot(a.Set), false),
        (true, true) => new(a.Set.Or(b.Set), true),
    };

    public static SetTerm Or(SetTerm a, SetTerm b) => And(a.Negate(), b.Negate()).Negate();
}
