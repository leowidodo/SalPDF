// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later
// Ported from SalPDF 0.28.0 (Core/PngEncoder.cs): the "Exact" conversion. Parsing via PdfPig/PDFsharp, rendering via IPdfEngine (ADR-0002).

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SalPDF.Conversion.Exact.Support;

namespace SalPDF.Conversion.Exact.Support;

internal static class PngEncoder
{
    private static readonly uint[] CrcTable = CreateCrcTable();

    public static byte[] Encode(RenderedPage page, int rotation)
        => Encode(page, rotation, false);

    public static byte[] EncodeOpaque(RenderedPage page, int rotation)
        => Encode(page, rotation, true);

    private static byte[] Encode(RenderedPage page, int rotation, bool opaque)
    {
        rotation = (rotation % 360 + 360) % 360;
        var width = rotation is 90 or 270 ? page.Height : page.Width;
        var height = rotation is 90 or 270 ? page.Width : page.Height;
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(header.Slice(4, 4), height);
        header[8] = 8;
        // RGB output is intentionally used for exported images. Some Windows viewers
        // display a transparent PDF canvas over black, even though PDF pages conventionally
        // have a white backdrop. Internal conversion images retain RGBA.
        header[9] = opaque ? (byte)2 : (byte)6;
        WriteChunk(output, "IHDR", header);

        var bytesPerPixel = opaque ? 3 : 4;
        using var raw = new MemoryStream((width * bytesPerPixel + 1) * height);
        for (var y = 0; y < height; y++)
        {
            raw.WriteByte(0);
            for (var x = 0; x < width; x++)
            {
                var (sourceX, sourceY) = MapPixel(x, y, page.Width, page.Height, rotation);
                var offset = sourceY * page.Stride + sourceX * 4;
                var alpha = page.Pixels[offset + 3];
                if (opaque)
                {
                    raw.WriteByte(CompositeOnWhite(page.Pixels[offset + 2], alpha));
                    raw.WriteByte(CompositeOnWhite(page.Pixels[offset + 1], alpha));
                    raw.WriteByte(CompositeOnWhite(page.Pixels[offset], alpha));
                }
                else
                {
                    raw.WriteByte(page.Pixels[offset + 2]);
                    raw.WriteByte(page.Pixels[offset + 1]);
                    raw.WriteByte(page.Pixels[offset]);
                    raw.WriteByte(alpha);
                }
            }
        }

        raw.Position = 0;
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true)) raw.CopyTo(zlib);
        WriteChunk(output, "IDAT", compressed.ToArray());
        WriteChunk(output, "IEND", []);
        return output.ToArray();
    }

    private static byte CompositeOnWhite(byte channel, byte alpha) =>
        (byte)((channel * alpha + 255 * (255 - alpha) + 127) / 255);

    private static (int X, int Y) MapPixel(int x, int y, int width, int height, int rotation) => rotation switch
    {
        90 => (y, height - 1 - x),
        180 => (width - 1 - x, height - 1 - y),
        270 => (width - 1 - y, x),
        _ => (x, y)
    };

    private static void WriteChunk(Stream output, string name, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        var type = Encoding.ASCII.GetBytes(name);
        output.Write(type); output.Write(data);
        Span<byte> checksum = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(checksum, ComputeCrc(type, data));
        output.Write(checksum);
    }

    private static uint ComputeCrc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in type) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        foreach (var value in data) crc = CrcTable[(crc ^ value) & 0xff] ^ (crc >> 8);
        return crc ^ uint.MaxValue;
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            var value = i;
            for (var bit = 0; bit < 8; bit++) value = (value & 1) == 1 ? 0xedb88320U ^ (value >> 1) : value >> 1;
            table[i] = value;
        }
        return table;
    }
}
