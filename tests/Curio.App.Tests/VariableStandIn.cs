using System.Buffers.Binary;
using System.Text;

namespace Curio.App.Tests;

/// <summary>
/// A variable font for tests, made from one of Curio's own static files: a weight axis from 400 to 900, along which only
/// the width of the capital H grows. The game's font is in no test.
/// </summary>
internal static class VariableStandIn
{
    public static byte[] Make()
    {
        var source = File.ReadAllBytes(Path.Combine(RepoPaths.Src, "Curio.App", "Assets", "Fonts", "GolosText-400.ttf"));
        var tables = Tables(source);
        var glyphs = U16(tables["maxp"], 4);
        tables["fvar"] = Fvar();
        tables["gvar"] = Gvar(glyphs, GlyphOf(tables["cmap"], 'H'), tables);
        return Font(source.AsSpan(0, 4), tables);
    }

    private static SortedDictionary<string, byte[]> Tables(byte[] font)
    {
        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < U16(font, 4); i++)
        {
            var record = 12 + (i * 16);
            var (at, length) = ((int)U32(font, record + 8), (int)U32(font, record + 12));
            tables[Encoding.ASCII.GetString(font, record, 4)] = font[at..(at + length)];
        }

        return tables;
    }

    private static byte[] Font(ReadOnlySpan<byte> version, SortedDictionary<string, byte[]> tables)
    {
        var font = new MemoryStream();
        font.Write(version);
        W16(font, tables.Count);
        W16(font, 0);
        W16(font, 0);
        W16(font, 0);
        var at = 12 + (tables.Count * 16);
        foreach (var (tag, data) in tables)
        {
            font.Write(Encoding.ASCII.GetBytes(tag));
            W32(font, 0);
            W32(font, at);
            W32(font, data.Length);
            at += (data.Length + 3) & ~3;
        }

        foreach (var data in tables.Values)
        {
            font.Write(data);
            font.Write(new byte[((data.Length + 3) & ~3) - data.Length]);
        }

        return font.ToArray();
    }

    private static byte[] Fvar()
    {
        var table = new MemoryStream();
        foreach (var word in new[] { 1, 0, 16, 2, 1, 20, 0, 8 }) W16(table, word);
        table.Write("wght"u8);
        foreach (var value in new[] { 400, 400, 900 }) W32(table, value << 16);
        W16(table, 0);
        W16(table, 256);   // the axis' name: any entry of the name table will do
        return table.ToArray();
    }

    // One tuple for one glyph: at the heaviest weight its advance is 200 units wider, its outline as it was.
    private static byte[] Gvar(int glyphs, int glyph, SortedDictionary<string, byte[]> tables)
    {
        var longOffsets = U16(tables["head"], 50) == 1;
        int Offset(int i) => longOffsets ? (int)U32(tables["loca"], i * 4) : U16(tables["loca"], i * 2) * 2;
        var outline = tables["glyf"].AsSpan(Offset(glyph), Offset(glyph + 1) - Offset(glyph));
        var contours = BinaryPrimitives.ReadInt16BigEndian(outline);
        Assert.True(contours > 0, "A simple glyph is wanted.");
        var points = BinaryPrimitives.ReadUInt16BigEndian(outline[(10 + ((contours - 1) * 2))..]) + 1;

        var deltas = new MemoryStream();
        void Zeros(int count)
        {
            for (; count > 0; count -= 64) deltas.WriteByte((byte)(0x80 | (Math.Min(count, 64) - 1)));
        }

        // x: the outline's points stay; of the four points behind them the second is the advance.
        Zeros(points + 1);
        deltas.WriteByte(0x40);   // one word
        W16(deltas, 200);
        Zeros(2);
        Zeros(points + 4);   // y

        var data = new MemoryStream();
        W16(data, 1);              // one tuple
        W16(data, 10);             // where its data begins
        W16(data, (int)deltas.Length);
        W16(data, 0x8000);         // its peak follows; all points
        W16(data, 0x4000);         // the peak: the end of the axis
        data.Write(deltas.ToArray());
        if (data.Length % 2 != 0) data.WriteByte(0);

        var table = new MemoryStream();
        W16(table, 1);
        W16(table, 0);
        W16(table, 1);             // axes
        W16(table, 0);             // shared tuples
        var start = 20 + ((glyphs + 1) * 4);
        W32(table, start);
        W16(table, glyphs);
        W16(table, 1);             // long offsets
        W32(table, start);
        for (var i = 0; i <= glyphs; i++) W32(table, i <= glyph ? 0 : (int)data.Length);
        table.Write(data.ToArray());
        return table.ToArray();
    }

    // The Unicode table of the basic plane (format 4).
    private static int GlyphOf(byte[] cmap, char letter)
    {
        for (var i = 0; i < U16(cmap, 2); i++)
        {
            var at = (int)U32(cmap, 8 + (i * 8));
            if (U16(cmap, at) != 4) continue;
            var segments = U16(cmap, at + 6) / 2;
            for (var s = 0; s < segments; s++)
            {
                var end = U16(cmap, at + 14 + (s * 2));
                var start = U16(cmap, at + 16 + (segments * 2) + (s * 2));
                if (letter < start || letter > end) continue;
                var delta = U16(cmap, at + 16 + (segments * 4) + (s * 2));
                var rangeAt = at + 16 + (segments * 6) + (s * 2);
                var range = U16(cmap, rangeAt);
                if (range == 0) return (letter + delta) & 0xFFFF;
                return (U16(cmap, rangeAt + range + ((letter - start) * 2)) + delta) & 0xFFFF;
            }
        }

        throw new InvalidOperationException("The font has no such letter.");
    }

    private static int U16(byte[] from, int at) => BinaryPrimitives.ReadUInt16BigEndian(from.AsSpan(at));

    private static uint U32(byte[] from, int at) => BinaryPrimitives.ReadUInt32BigEndian(from.AsSpan(at));

    private static void W16(Stream to, int value)
    {
        to.WriteByte((byte)(value >> 8));
        to.WriteByte((byte)value);
    }

    private static void W32(Stream to, int value)
    {
        W16(to, value >> 16);
        W16(to, value & 0xFFFF);
    }
}
