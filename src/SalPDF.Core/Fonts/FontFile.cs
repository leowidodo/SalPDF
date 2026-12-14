// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using System.Text;

namespace SalPDF.Core.Fonts;

/// <summary>A face of a font file (a .ttc holds several).</summary>
/// <param name="Family">Its family as font menus show it (name ID 1: "Arial", "Arial Narrow").</param>
/// <param name="Style">Its style within the family (name ID 2: "Regular", "Bold Italic").</param>
/// <param name="Embeddable">False when its licence forbids embedding it in a document (OS/2 fsType "restricted")
/// or it has no outlines SalPDF can embed (TrueType or CFF).</param>
/// <param name="TrueType">True for TrueType outlines (glyf), false for CFF.</param>
public sealed record FontFace(string Family, string Style, bool Bold, bool Italic, bool Embeddable, bool TrueType, string Path, int Index);

/// <summary>Reads what a font menu needs from TrueType/OpenType files and collections, and cuts one face out of a
/// collection.</summary>
public static class FontFile
{
    private const uint Collection = 0x74746366; // 'ttcf'

    /// <summary>The faces of the font file at <paramref name="path"/>; empty when it is not a font this can read.</summary>
    public static IReadOnlyList<FontFace> ReadFaces(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            using var stream = File.OpenRead(path);
            var header = Read(stream, 0, 12);
            if (header is null) return [];
            if (BinaryPrimitives.ReadUInt32BigEndian(header) != Collection)
                return ReadFace(stream, 0, path, 0) is { } single ? [single] : [];
            var count = (int)Math.Min(BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(8)), 256);
            var offsets = Read(stream, 12, count * 4);
            if (offsets is null) return [];
            var faces = new List<FontFace>(count);
            for (var i = 0; i < count; i++)
                if (ReadFace(stream, BinaryPrimitives.ReadUInt32BigEndian(offsets.AsSpan(i * 4)), path, i) is { } face) faces.Add(face);
            return faces;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return [];
        }
    }

    /// <summary>The face <paramref name="index"/> of a font file as a font file of its own: a collection's tables are
    /// copied into a new file, any other file is returned as it is.</summary>
    public static byte[] ExtractFace(byte[] file, int index)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (file.Length < 12 || BinaryPrimitives.ReadUInt32BigEndian(file) != Collection) return file;
        var count = BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8));
        if ((uint)index >= count) throw new ArgumentOutOfRangeException(nameof(index));
        var start = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(12 + index * 4));
        var tables = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(start + 4));
        var directory = 12 + tables * 16;
        var size = directory;
        for (var t = 0; t < tables; t++)
            size += (int)((BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(start + 12 + t * 16 + 12)) + 3) & ~3u);
        var result = new byte[size];
        file.AsSpan(start, 12).CopyTo(result);
        var at = directory;
        for (var t = 0; t < tables; t++)
        {
            var record = start + 12 + t * 16;
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(record + 8));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(record + 12));
            file.AsSpan(record, 16).CopyTo(result.AsSpan(12 + t * 16));
            BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(12 + t * 16 + 8), (uint)at);
            file.AsSpan(offset, length).CopyTo(result.AsSpan(at));
            at += (length + 3) & ~3;
        }
        return result;
    }

    private static FontFace? ReadFace(Stream stream, long start, string path, int index)
    {
        var header = Read(stream, start, 12);
        if (header is null) return null;
        var version = BinaryPrimitives.ReadUInt32BigEndian(header);
        if (version is not (0x00010000 or 0x4F54544F or 0x74727565)) return null; // 1.0, 'OTTO', 'true'
        var count = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(4));
        var records = Read(stream, start + 12, count * 16);
        if (records is null) return null;
        var tables = new Dictionary<string, (long Offset, int Length)>(StringComparer.Ordinal);
        for (var t = 0; t < count; t++)
        {
            var tag = Encoding.ASCII.GetString(records, t * 16, 4);
            tables[tag] = (BinaryPrimitives.ReadUInt32BigEndian(records.AsSpan(t * 16 + 8)), (int)BinaryPrimitives.ReadUInt32BigEndian(records.AsSpan(t * 16 + 12)));
        }
        if (!tables.TryGetValue("name", out var nameTable) || nameTable.Length > 1 << 20) return null;
        var names = Read(stream, nameTable.Offset, nameTable.Length);
        if (names is null || Name(names, 1) is not { Length: > 0 } family) return null;
        var style = Name(names, 2) ?? "Regular";
        var trueType = tables.ContainsKey("glyf");
        // TrueType and CFF outlines are cut down to the glyphs used when embedded; CFF2 (variable) fonts are not read.
        var outlines = trueType || tables.ContainsKey("CFF ");
        bool bold = false, italic = false, embeddable = outlines;
        if (tables.TryGetValue("OS/2", out var os2) && os2.Length >= 64 && Read(stream, os2.Offset, 64) is { } os)
        {
            var fsType = BinaryPrimitives.ReadUInt16BigEndian(os.AsSpan(8));
            if ((fsType & 0x000F) == 0x0002 || (fsType & 0x0200) != 0) embeddable = false;
            var selection = BinaryPrimitives.ReadUInt16BigEndian(os.AsSpan(62));
            italic = (selection & 0x0001) != 0;
            bold = (selection & 0x0020) != 0;
        }
        else if (tables.TryGetValue("head", out var head) && head.Length >= 46 && Read(stream, head.Offset, 46) is { } h)
        {
            var mac = BinaryPrimitives.ReadUInt16BigEndian(h.AsSpan(44));
            bold = (mac & 1) != 0;
            italic = (mac & 2) != 0;
        }
        return new FontFace(family.Trim(), style.Trim(), bold, italic, embeddable, trueType, path, index);
    }

    /// <summary>A name from the 'name' table: Windows Unicode (US English first), then Unicode, then Macintosh Roman.</summary>
    private static string? Name(byte[] table, int id)
    {
        if (table.Length < 6) return null;
        var count = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(2));
        var strings = BinaryPrimitives.ReadUInt16BigEndian(table.AsSpan(4));
        string? best = null;
        var bestRank = int.MaxValue;
        for (var i = 0; i < count && 6 + i * 12 + 12 <= table.Length; i++)
        {
            var r = table.AsSpan(6 + i * 12);
            if (BinaryPrimitives.ReadUInt16BigEndian(r[6..]) != id) continue;
            var platform = BinaryPrimitives.ReadUInt16BigEndian(r);
            var encoding = BinaryPrimitives.ReadUInt16BigEndian(r[2..]);
            var language = BinaryPrimitives.ReadUInt16BigEndian(r[4..]);
            var length = BinaryPrimitives.ReadUInt16BigEndian(r[8..]);
            var offset = strings + BinaryPrimitives.ReadUInt16BigEndian(r[10..]);
            if (offset + length > table.Length) continue;
            var rank = platform switch
            {
                3 when encoding is 1 or 10 => language == 0x0409 ? 0 : 1,
                0 => 2,
                1 when encoding == 0 => language == 0 ? 3 : 4,
                _ => int.MaxValue,
            };
            if (rank >= bestRank) continue;
            best = platform == 1 ? Encoding.Latin1.GetString(table, offset, length) : Encoding.BigEndianUnicode.GetString(table, offset, length);
            bestRank = rank;
        }
        return best;
    }

    private static byte[]? Read(Stream stream, long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > stream.Length) return null;
        var buffer = new byte[length];
        stream.Position = offset;
        stream.ReadExactly(buffer);
        return buffer;
    }
}
