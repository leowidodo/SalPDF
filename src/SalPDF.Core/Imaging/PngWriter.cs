// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SalPDF.Engine;

namespace SalPDF.Core.Imaging;

/// <summary>
/// Writes a <see cref="ScanImage"/> as PNG: 1-bit for black and white, 8-bit grey or 24-bit RGB otherwise. The
/// resolution goes into the pHYs chunk, so a PDF engine that opens the file sizes the page as the original page.
/// </summary>
public static class PngWriter
{
    private static readonly byte[] Signature = [137, 80, 78, 71, 13, 10, 26, 10];

    public static void Write(ScanImage image, double dpi, Stream output)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(dpi);
        output.Write(Signature);

        var bilevel = image.IsBilevel && image.Channels == 1;
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], image.Height);
        header[8] = bilevel ? (byte)1 : (byte)8; // bit depth
        header[9] = image.Channels == 3 ? (byte)2 : (byte)0; // colour type: truecolour or greyscale
        Chunk(output, "IHDR", header);

        Span<byte> physical = stackalloc byte[9];
        var perMetre = (int)Math.Round(dpi / 0.0254);
        BinaryPrimitives.WriteInt32BigEndian(physical, perMetre);
        BinaryPrimitives.WriteInt32BigEndian(physical[4..], perMetre);
        physical[8] = 1; // unit: metre
        Chunk(output, "pHYs", physical);

        using (var data = new MemoryStream())
        {
            using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            {
                var rowBytes = bilevel ? (image.Width + 7) / 8 : image.Width * image.Channels;
                var row = new byte[rowBytes + 1];
                var previous = new byte[rowBytes + 1];
                var filtered = new byte[rowBytes + 1];
                for (var y = 0; y < image.Height; y++)
                {
                    Array.Clear(row);
                    if (bilevel)
                    {
                        var offset = y * image.Width;
                        for (var x = 0; x < image.Width; x++)
                            if (image.Pixels[offset + x] >= 128) row[1 + (x >> 3)] |= (byte)(0x80 >> (x & 7));
                        zlib.Write(row); // filter 0: bit-packed rows compress well as they are
                    }
                    else
                    {
                        Buffer.BlockCopy(image.Pixels, y * rowBytes, row, 1, rowBytes);
                        // Filter 2 (up): neighbouring scan lines are alike, so the differences compress better.
                        filtered[0] = 2;
                        for (var i = 1; i <= rowBytes; i++) filtered[i] = (byte)(row[i] - previous[i]);
                        zlib.Write(filtered);
                        (previous, row) = (row, previous);
                    }
                }
            }
            Chunk(output, "IDAT", data.GetBuffer().AsSpan(0, (int)data.Length));
        }
        Chunk(output, "IEND", []);
    }

    /// <summary>Writes BGRA pixels (alpha not premultiplied) as a 32-bit RGBA PNG, keeping their transparency.</summary>
    public static void WriteRgba(PdfBitmap image, Stream output)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(output);
        output.Write(Signature);
        Span<byte> header = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(header, image.Width);
        BinaryPrimitives.WriteInt32BigEndian(header[4..], image.Height);
        header[8] = 8;
        header[9] = 6; // truecolour with alpha
        Chunk(output, "IHDR", header);
        using (var data = new MemoryStream())
        {
            using (var zlib = new ZLibStream(data, CompressionLevel.Optimal, leaveOpen: true))
            {
                var rowBytes = image.Width * 4;
                var row = new byte[rowBytes + 1];
                var previous = new byte[rowBytes + 1];
                var filtered = new byte[rowBytes + 1];
                for (var y = 0; y < image.Height; y++)
                {
                    var source = image.Pixels.AsSpan(y * image.Stride, rowBytes);
                    for (var x = 0; x < rowBytes; x += 4)
                    {
                        row[1 + x] = source[x + 2];
                        row[2 + x] = source[x + 1];
                        row[3 + x] = source[x];
                        row[4 + x] = source[x + 3];
                    }
                    filtered[0] = 2;
                    for (var i = 1; i <= rowBytes; i++) filtered[i] = (byte)(row[i] - previous[i]);
                    zlib.Write(filtered);
                    (previous, row) = (row, previous);
                }
            }
            Chunk(output, "IDAT", data.GetBuffer().AsSpan(0, (int)data.Length));
        }
        Chunk(output, "IEND", []);
    }

    /// <inheritdoc cref="WriteRgba(PdfBitmap, Stream)"/>
    public static byte[] EncodeRgba(PdfBitmap image)
    {
        using var output = new MemoryStream();
        WriteRgba(image, output);
        return output.ToArray();
    }

    private static void Chunk(Stream output, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        output.Write(length);
        Span<byte> name = stackalloc byte[4];
        Encoding.ASCII.GetBytes(type, name);
        output.Write(name);
        output.Write(data);
        var crc = Crc32.Update(Crc32.Update(0xFFFFFFFFu, name), data) ^ 0xFFFFFFFFu;
        Span<byte> check = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(check, crc);
        output.Write(check);
    }

    private static class Crc32
    {
        private static readonly uint[] Table = Build();

        private static uint[] Build()
        {
            var table = new uint[256];
            for (uint n = 0; n < 256; n++)
            {
                var c = n;
                for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[n] = c;
            }
            return table;
        }

        public static uint Update(uint crc, ReadOnlySpan<byte> data)
        {
            foreach (var b in data) crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return crc;
        }
    }
}
