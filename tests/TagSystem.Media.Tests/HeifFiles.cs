using System.Buffers.Binary;
using System.Text;

namespace TagSystem.Media.Tests;

/// <summary>
/// Builds HEIC files from the one coded HEVC picture in <c>fixtures/formats/sample.heic</c> (64x64, the 16x16 sample in its
/// top-left corner): a single image or a tile grid of that picture, with an optional crop (<c>clap</c>), quarter turns
/// (<c>irot</c>) and ICC profile (<c>colr prof</c>), so tests can exercise what libvips and ffmpeg make of each. No HEVC
/// encoder is needed: the boxes are written by hand (ISO/IEC 23008-12), deterministically.
/// </summary>
internal static class HeifFiles
{
    private const int TileSide = 64;

    private static readonly Lazy<(byte[] HvcC, byte[] Tile)> Sample = new(() =>
    {
        var file = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "fixtures", "formats", "sample.heic"));
        // sample.heic (heif-enc): hvcC box at 172 (110 bytes of payload), the picture at 417 (104 bytes; its iloc extent).
        if (Encoding.ASCII.GetString(file, 176, 4) != "hvcC" || BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(172)) != 118)
        {
            throw new InvalidDataException("sample.heic changed: update HeifFiles' offsets.");
        }

        return (file[180..290], file[417..521]);
    });

    /// <param name="columns">Tiles across; 1 with <paramref name="rows"/> 1 writes a single image item.</param>
    /// <param name="output">A grid's output size (it may crop the tiles' right and bottom edges).</param>
    /// <param name="crop">A single image's clean aperture, at the picture's top-left corner (as heif-enc writes it).</param>
    /// <param name="quarterTurns">irot angle: counter-clockwise quarter turns.</param>
    public static byte[] Build(int columns = 1, int rows = 1, (int W, int H)? output = null, (int W, int H)? crop = null,
        int? quarterTurns = null, byte[]? icc = null)
    {
        var (hvcC, tile) = Sample.Value;
        var grid = columns * rows > 1;
        var tiles = grid ? Enumerable.Range(2, columns * rows).ToArray() : [1];
        int[] items = grid ? [1, .. tiles] : tiles;

        var infe = items.SelectMany(i => Full("infe", 2, grid && i != 1 ? 1 : 0,
            [.. U16(i), .. U16(0), .. Encoding.ASCII.GetBytes(grid && i == 1 ? "grid" : "hvc1"), 0])).ToArray();
        var iinf = Full("iinf", 0, 0, [.. U16(items.Length), .. infe]);

        List<byte[]> props = [Box("hvcC", hvcC), Full("ispe", 0, 0, [.. U32(TileSide), .. U32(TileSide)])];
        List<int> primary = [];
        void Add(byte[] prop)
        {
            props.Add(prop);
            primary.Add(props.Count);
        }

        if (grid)
        {
            var (w, h) = output ?? (columns * TileSide, rows * TileSide);
            Add(Full("ispe", 0, 0, [.. U32(w), .. U32(h)]));
        }

        if (crop is var (cw, ch))
        {
            // Width and height as fractions, then the centre offsets (signed) from the picture's centre, in halves.
            Add(Box("clap", [.. U32(cw), .. U32(1), .. U32(ch), .. U32(1), .. U32(cw - TileSide), .. U32(2), .. U32(ch - TileSide), .. U32(2)]));
        }

        if (quarterTurns is { } turns) Add(Box("irot", [(byte)turns]));
        if (icc is not null) Add(Box("colr", [.. "prof"u8, .. icc]));

        var ipco = Box("ipco", [.. props.SelectMany(p => p)]);
        var entries = new List<byte>();
        foreach (var item in items)
        {
            (int Prop, bool Essential)[] assoc = grid && item == 1 ? [.. primary.Select(p => (p, false))]
                : grid ? [(1, true), (2, false)]
                : [(1, true), (2, false), .. primary.Select(p => (p, false))];
            entries.AddRange([.. U16(item), (byte)assoc.Length, .. assoc.Select(a => (byte)((a.Essential ? 0x80 : 0) | a.Prop))]);
        }

        var iprp = Box("iprp", [.. ipco, .. Full("ipma", 0, 0, [.. U32(items.Length), .. entries])]);
        byte[] iref = grid ? Full("iref", 0, 0, Box("dimg", [.. U16(1), .. U16(tiles.Length), .. tiles.SelectMany(U16)])) : [];
        var (ow, oh) = output ?? (columns * TileSide, rows * TileSide);
        byte[] descriptor = grid ? [0, 0, (byte)(rows - 1), (byte)(columns - 1), .. U16(ow), .. U16(oh)] : [];
        byte[] idat = grid ? Box("idat", descriptor) : [];
        var hdlr = Full("hdlr", 0, 0, [0, 0, 0, 0, .. "pict"u8, .. new byte[13]]);
        var pitm = Full("pitm", 0, 0, U16(1));
        var ftyp = Box("ftyp", [.. "heic"u8, 0, 0, 0, 0, .. "mif1heic"u8]);

        byte[] Head(int mdatAt)
        {
            var locs = new List<byte>();
            if (grid)
            {
                // construction_method 1: the grid descriptor lives in idat.
                locs.AddRange([.. U16(1), .. U16(1), .. U16(0), .. U16(1), .. U32(0), .. U32(descriptor.Length)]);
            }

            for (var k = 0; k < tiles.Length; k++)
            {
                locs.AddRange([.. U16(tiles[k]), .. U16(0), .. U16(0), .. U16(1), .. U32(mdatAt + 8 + k * tile.Length), .. U32(tile.Length)]);
            }

            var iloc = Full("iloc", 1, 0, [0x44, 0x00, .. U16(items.Length), .. locs]);
            return [.. ftyp, .. Full("meta", 0, 0, [.. hdlr, .. pitm, .. iloc, .. iinf, .. iref, .. iprp, .. idat])];
        }

        var head = Head(Head(0).Length);
        return [.. head, .. Box("mdat", [.. Enumerable.Repeat(tile, tiles.Length).SelectMany(t => t)])];
    }

    private static byte[] Box(string type, byte[] body) => [.. U32(8 + body.Length), .. Encoding.ASCII.GetBytes(type), .. body];

    private static byte[] Full(string type, int version, int flags, byte[] body) => Box(type, [.. U32((version << 24) | flags), .. body]);

    private static byte[] U16(int v)
    {
        var b = new byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(b, (ushort)v);
        return b;
    }

    private static byte[] U32(int v)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b, v);
        return b;
    }
}
