using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace Sheaf.Core.Scanning;

/// <summary>
/// Black-and-white pictures as one-bit PNGs, which Skia doesn't write: a page of text takes a few kilobytes, and the
/// PDF library stores it as a one-bit image too.
/// </summary>
internal static class OneBitPng
{
    /// <summary>Each pixel lighter than half grey becomes white, the rest black.</summary>
    public static byte[] Encode(Pixels image)
    {
        int width = image.Width, height = image.Height, stride = (width + 7) / 8;
        // Each row starts with its filter type, 0 for none; a set bit is the palette's second colour, white.
        var rows = new byte[(stride + 1) * height];
        for (int y = 0; y < height; y++)
        {
            int start = y * (stride + 1) + 1;
            for (int x = 0; x < width; x++)
                if (Pixels.Luma(image.Data[y * width + x]) >= 128) rows[start + x / 8] |= (byte)(0x80 >> (x % 8));
        }

        using var output = new MemoryStream();
        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
        var header = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, width);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), height);
        header[8] = 1; // bits per pixel
        header[9] = 3; // colours from a palette
        Chunk(output, "IHDR", header);
        Chunk(output, "PLTE", [0, 0, 0, 255, 255, 255]);
        using (var packed = new MemoryStream())
        {
            using (var zlib = new ZLibStream(packed, System.IO.Compression.CompressionLevel.SmallestSize, leaveOpen: true)) zlib.Write(rows);
            Chunk(output, "IDAT", packed.ToArray());
        }
        Chunk(output, "IEND", []);
        return output.ToArray();
    }

    static void Chunk(Stream output, string type, byte[] data)
    {
        Span<byte> number = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
        output.Write(number);
        byte[] typed = [.. Encoding.ASCII.GetBytes(type), .. data];
        output.Write(typed);
        BinaryPrimitives.WriteUInt32BigEndian(number, Crc(typed));
        output.Write(number);
    }

    static readonly uint[] CrcTable = [.. Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    })];

    static uint Crc(byte[] data)
    {
        uint c = 0xFFFFFFFF;
        foreach (byte b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFF;
    }
}
