using System.Buffers.Binary;

namespace Wheelhouse.Editor;

/// Writes the resolution into exported PNG and JPEG files, like the Mac version does, so print
/// software, cutters and engravers (LightBurn) import them at the right physical size.
public static class ImageDpi
{
    static ReadOnlySpan<byte> PngSignature => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    /// Returns <paramref name="png"/> with a pHYs chunk for <paramref name="dpi"/> (replacing any
    /// existing one). Data that isn't a PNG is returned unchanged.
    public static byte[] SetPngDpi(byte[] png, double dpi)
    {
        if (png.Length < 33 || !png.AsSpan(0, 8).SequenceEqual(PngSignature)) return png;
        uint pixelsPerMetre = (uint)Math.Round(dpi / 0.0254, MidpointRounding.AwayFromZero);
        using var output = new MemoryStream(png.Length + 21);
        output.Write(png, 0, 8);
        int offset = 8;
        bool inserted = false;
        Span<byte> phys = stackalloc byte[9];
        BinaryPrimitives.WriteUInt32BigEndian(phys, pixelsPerMetre);
        BinaryPrimitives.WriteUInt32BigEndian(phys[4..], pixelsPerMetre);
        phys[8] = 1; // unit: metre
        while (offset + 12 <= png.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
            if (length < 0 || offset + 12 + length > png.Length) return png;
            var type = png.AsSpan(offset + 4, 4);
            bool isPhys = type.SequenceEqual("pHYs"u8);
            if (!isPhys) output.Write(png, offset, 12 + length);
            if (!inserted && type.SequenceEqual("IHDR"u8))
            {
                WriteChunk(output, "pHYs"u8, phys);
                inserted = true;
            }
            offset += 12 + length;
        }
        return inserted ? output.ToArray() : png;
    }

    /// Returns <paramref name="jpeg"/> with its JFIF header set to <paramref name="dpi"/> (adding the
    /// header if there is none). Data that isn't a JPEG is returned unchanged.
    public static byte[] SetJpegDpi(byte[] jpeg, double dpi)
    {
        if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) return jpeg;
        ushort density = (ushort)Math.Clamp(Math.Round(dpi, MidpointRounding.AwayFromZero), 1, ushort.MaxValue);
        bool hasJfif = jpeg.Length >= 18 && jpeg[2] == 0xFF && jpeg[3] == 0xE0 && jpeg.AsSpan(6, 5).SequenceEqual("JFIF\0"u8);
        if (hasJfif)
        {
            var copy = (byte[])jpeg.Clone();
            copy[13] = 1; // unit: dots per inch
            BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(14), density);
            BinaryPrimitives.WriteUInt16BigEndian(copy.AsSpan(16), density);
            return copy;
        }
        var segment = new byte[18];
        segment[0] = 0xFF;
        segment[1] = 0xE0;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(2), 16);
        "JFIF\0"u8.CopyTo(segment.AsSpan(4));
        segment[9] = 1; // version 1.01
        segment[10] = 1;
        segment[11] = 1;
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(12), density);
        BinaryPrimitives.WriteUInt16BigEndian(segment.AsSpan(14), density);
        return [.. jpeg.AsSpan(0, 2), .. segment, .. jpeg.AsSpan(2)];
    }

    /// Reads the resolution of a PNG (from pHYs) or JPEG (from JFIF), or null if none is recorded.
    public static double? ReadDpi(byte[] data)
    {
        if (data.Length >= 33 && data.AsSpan(0, 8).SequenceEqual(PngSignature))
        {
            int offset = 8;
            while (offset + 12 <= data.Length)
            {
                int length = BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(offset));
                if (length < 0 || offset + 12 + length > data.Length) return null;
                if (data.AsSpan(offset + 4, 4).SequenceEqual("pHYs"u8) && length == 9 && data[offset + 16] == 1)
                {
                    return BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset + 8)) * 0.0254;
                }
                offset += 12 + length;
            }
            return null;
        }
        if (data.Length >= 18 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF && data[3] == 0xE0 &&
            data.AsSpan(6, 5).SequenceEqual("JFIF\0"u8) && data[13] == 1)
        {
            return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(14));
        }
        return null;
    }

    static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        type.CopyTo(header[4..]);
        output.Write(header);
        output.Write(data);
        uint crc = Crc32(type, 0xFFFFFFFF);
        crc = Crc32(data, crc) ^ 0xFFFFFFFF;
        Span<byte> trailer = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(trailer, crc);
        output.Write(trailer);
    }

    static readonly uint[] CrcTable = BuildCrcTable();

    static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }

    static uint Crc32(ReadOnlySpan<byte> data, uint crc)
    {
        foreach (var b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
