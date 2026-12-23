using System.Numerics;
using System.Text;

namespace Curio.TestSupport;

/// <summary>The order tags are listed in, worked out the plain way: by code point, a run of ASCII digits as one number.</summary>
public static class NaturalOrder
{
    public static int Compare(string a, string b)
    {
        var (i, j) = (0, 0);
        while (i < a.Length && j < b.Length)
        {
            if (char.IsAsciiDigit(a[i]) && char.IsAsciiDigit(b[j]))
            {
                var order = Number(a, ref i).CompareTo(Number(b, ref j));
                if (order != 0) return order;
                continue;
            }

            var (x, y) = (Rune.GetRuneAt(a, i), Rune.GetRuneAt(b, j));
            if (x != y) return x.Value.CompareTo(y.Value);
            i += x.Utf16SequenceLength;
            j += y.Utf16SequenceLength;
        }

        return (i < a.Length).CompareTo(j < b.Length);
    }

    private static BigInteger Number(string text, ref int at)
    {
        var number = BigInteger.Zero;
        for (; at < text.Length && char.IsAsciiDigit(text[at]); at++) number = number * 10 + (text[at] - '0');
        return number;
    }
}
