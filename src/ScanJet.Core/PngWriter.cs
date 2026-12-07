using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ScanJet.Core;

/// <summary>Minimal PNG encoder for 1-bit gray, 8-bit gray and 24-bit RGB scans.</summary>
public static class PngWriter
{
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static void Write(Stream output, ScanImage image)
    {
        (byte colorType, byte bitDepth) = image.BitsPerPixel switch
        {
            1 => ((byte)0, (byte)1),
            8 => ((byte)0, (byte)8),
            24 => ((byte)2, (byte)8),
            _ => throw new NotSupportedException($"{image.BitsPerPixel} bits per pixel is not supported."),
        };

        output.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr[4..], image.Height);
        ihdr[8] = bitDepth;
        ihdr[9] = colorType;
        ihdr[10] = 0; ihdr[11] = 0; ihdr[12] = 0;
        WriteChunk(output, "IHDR", ihdr);

        // pHYs: pixels per metre.
        Span<byte> phys = stackalloc byte[9];
        int ppm = (int)Math.Round(image.Dpi / 0.0254);
        BinaryPrimitives.WriteInt32BigEndian(phys, ppm);
        BinaryPrimitives.WriteInt32BigEndian(phys[4..], ppm);
        phys[8] = 1;
        WriteChunk(output, "pHYs", phys);

        int rowBytes = (image.Width * image.BitsPerPixel + 7) / 8;
        bool invert = image.BitsPerPixel == 1 && image.OneIsBlack; // PNG 1-bit gray: 1 = white
        using (var idat = new MemoryStream())
        {
            using (var z = new ZLibStream(idat, CompressionLevel.Optimal, leaveOpen: true))
            {
                var row = new byte[rowBytes + 1];
                for (int y = 0; y < image.Height; y++)
                {
                    row[0] = 0; // filter: none
                    int offset = y * image.BytesPerLine;
                    int available = Math.Clamp(image.Data.Length - offset, 0, rowBytes);
                    image.Data.AsSpan(offset, available).CopyTo(row.AsSpan(1));
                    row.AsSpan(1 + available).Clear();
                    if (invert)
                        for (int i = 1; i < row.Length; i++) row[i] = (byte)~row[i];
                    z.Write(row);
                }
            }
            WriteChunk(output, "IDAT", idat.GetBuffer().AsSpan(0, (int)idat.Length));
        }
        WriteChunk(output, "IEND", []);
    }

    private static void WriteChunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header, data.Length);
        Encoding.ASCII.GetBytes(type, header[4..]);
        output.Write(header);
        output.Write(data);

        uint crc = 0xFFFFFFFF;
        crc = Update(crc, header[4..]);
        crc = Update(crc, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc ^ 0xFFFFFFFF);
        output.Write(crcBytes);
    }

    private static uint Update(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (byte b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            uint c = n;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
            table[n] = c;
        }
        return table;
    }
}
