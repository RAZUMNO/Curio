using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Curio.App.Services;

/// <summary>
/// The static faces of a variable font, made in memory by the instancer of HarfBuzz, whose library Curio carries for
/// text shaping anyway. Avalonia 12.2.2 cannot do it: Skia draws such a font at its default weight only, and the weights
/// asked for come out regular or thickened by the renderer.
/// </summary>
internal static partial class FontWeights
{
    private const string Library = "libHarfBuzzSharp";
    private const uint Weight = 0x77676874;   // the axis "wght"
    private const int Duplicate = 0;          // HB_MEMORY_MODE_DUPLICATE: HarfBuzz keeps its own copy

    /// <summary>
    /// <paramref name="font"/> pinned at <paramref name="weight"/> on its weight axis; null for a font without that axis.
    /// </summary>
    /// <exception cref="InvalidDataException">HarfBuzz could not make the face.</exception>
    public static byte[]? Pin(byte[] font, int weight)
    {
        ArgumentNullException.ThrowIfNull(font);
        nint blob = 0, face = 0, input = 0, made = 0, result = 0;
        try
        {
            blob = BlobCreate(font, (uint)font.Length, Duplicate, 0, 0);
            face = FaceCreate(blob, 0);
            input = InputCreate();
            if (input == 0) throw new InvalidDataException("HarfBuzz could not start.");
            KeepEverything(input);
            if (PinAxis(input, face, Weight, weight) == 0) return null;
            made = Subset(face, input);
            if (made == 0) throw new InvalidDataException("HarfBuzz could not make a face of this font.");
            result = FaceBlob(made);
            var data = BlobData(result, out var length);
            if (data == 0 || length == 0) throw new InvalidDataException("HarfBuzz made an empty face.");
            var bytes = new byte[length];
            Marshal.Copy(data, bytes, 0, bytes.Length);
            return bytes;
        }
        finally
        {
            // Each takes null.
            BlobDestroy(result);
            FaceDestroy(made);
            InputDestroy(input);
            FaceDestroy(face);
            BlobDestroy(blob);
        }
    }

    /// <summary>
    /// Writes into <paramref name="font"/>, a face of its own in memory, how far a line reaches above and below the
    /// baseline (both positive, in font units): in the table hhea and, where there is one, the typographic pair of OS/2.
    /// </summary>
    public static void SetLineBox(Span<byte> font, short ascent, short descent)
    {
        for (var i = 0; i < BinaryPrimitives.ReadUInt16BigEndian(font[4..]); i++)
        {
            var record = font.Slice(12 + (i * 16), 16);
            var table = font[(int)BinaryPrimitives.ReadUInt32BigEndian(record[8..])..];
            var at = record[..4].SequenceEqual("hhea"u8) ? 4 : record[..4].SequenceEqual("OS/2"u8) ? 68 : 0;
            if (at == 0) continue;
            BinaryPrimitives.WriteInt16BigEndian(table[at..], ascent);
            BinaryPrimitives.WriteInt16BigEndian(table[(at + 2)..], (short)-descent);
        }
    }

    [LibraryImport(Library, EntryPoint = "hb_blob_create")]
    private static partial nint BlobCreate(byte[] data, uint length, int mode, nint user, nint destroy);

    [LibraryImport(Library, EntryPoint = "hb_blob_get_data")]
    private static partial nint BlobData(nint blob, out uint length);

    [LibraryImport(Library, EntryPoint = "hb_blob_destroy")]
    private static partial void BlobDestroy(nint blob);

    [LibraryImport(Library, EntryPoint = "hb_face_create")]
    private static partial nint FaceCreate(nint blob, uint index);

    [LibraryImport(Library, EntryPoint = "hb_face_reference_blob")]
    private static partial nint FaceBlob(nint face);

    [LibraryImport(Library, EntryPoint = "hb_face_destroy")]
    private static partial void FaceDestroy(nint face);

    [LibraryImport(Library, EntryPoint = "hb_subset_input_create_or_fail")]
    private static partial nint InputCreate();

    [LibraryImport(Library, EntryPoint = "hb_subset_input_keep_everything")]
    private static partial void KeepEverything(nint input);

    [LibraryImport(Library, EntryPoint = "hb_subset_input_pin_axis_location")]
    private static partial int PinAxis(nint input, nint face, uint tag, float value);

    [LibraryImport(Library, EntryPoint = "hb_subset_input_destroy")]
    private static partial void InputDestroy(nint input);

    [LibraryImport(Library, EntryPoint = "hb_subset_or_fail")]
    private static partial nint Subset(nint face, nint input);
}
