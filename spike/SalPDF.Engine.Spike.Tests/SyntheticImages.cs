// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.IO.Compression;

namespace SalPDF.Engine.Spike.Tests;

/// <summary>Minimal deterministic PNG (grayscale) and multi-page TIFF (uncompressed grayscale) writers.</summary>
internal static class SyntheticImages
{
    public static byte[] Png(int width, int height)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 0; // grayscale
        Chunk(ms, "IHDR", ihdr);
        var raw = new byte[(width + 1) * height];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
            raw[y * (width + 1) + 1 + x] = (byte)((x + y) % 256);
        using var z = new MemoryStream();
        using (var zs = new ZLibStream(z, CompressionLevel.Optimal, leaveOpen: true)) zs.Write(raw);
        Chunk(ms, "IDAT", z.ToArray());
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    public static byte[] Tiff(int width, int height, int pages)
    {
        // Little-endian baseline TIFF: header, then per page [pixels][IFD].
        using var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write((byte)'I'); w.Write((byte)'I'); w.Write((ushort)42);
        var firstIfdPointer = ms.Position;
        w.Write(0u);
        var previousNextPointer = firstIfdPointer;
        for (var page = 0; page < pages; page++)
        {
            var pixelOffset = (uint)ms.Position;
            for (var i = 0; i < width * height; i++) w.Write((byte)((i + page * 64) % 256));
            if (ms.Position % 2 == 1) w.Write((byte)0);
            var ifdOffset = (uint)ms.Position;
            ms.Position = previousNextPointer; w.Write(ifdOffset); ms.Position = ifdOffset;
            (ushort Tag, ushort Type, uint Value)[] entries =
            [
                (256, 4, (uint)width), (257, 4, (uint)height), (258, 3, 8), (259, 3, 1), (262, 3, 1),
                (273, 4, pixelOffset), (277, 3, 1), (278, 4, (uint)height), (279, 4, (uint)(width * height)),
            ];
            w.Write((ushort)entries.Length);
            foreach (var (tag, type, value) in entries)
            {
                w.Write(tag); w.Write(type); w.Write(1u);
                if (type == 3) { w.Write((ushort)value); w.Write((ushort)0); } else w.Write(value);
            }
            previousNextPointer = ms.Position;
            w.Write(0u);
        }
        w.Flush();
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        s.Write(len);
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
        s.Write(typeBytes);
        s.Write(data);
        var crc = Crc32(typeBytes, data);
        BinaryPrimitives.WriteUInt32BigEndian(len, crc);
        s.Write(len);
    }

    private static uint Crc32(byte[] a, byte[] b)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var part in new[] { a, b })
        foreach (var value in part)
        {
            crc ^= value;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return ~crc;
    }
}
