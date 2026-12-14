// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Xml;

namespace SalPDF.Core.Reading;

/// <summary>What SalPDF needs to know about an EPUB file before it opens it.</summary>
public static class EpubFile
{
    /// <summary>File extensions SalPDF reads as books (text that flows into pages).</summary>
    public static IReadOnlyList<string> Extensions { get; } = [".epub"];

    public static bool IsBook(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // Font obfuscation (IDPF, Adobe) only hides embedded fonts; every reader opens such a book.
    private static readonly HashSet<string> FontObfuscation = new(StringComparer.Ordinal)
    {
        "http://www.idpf.org/2008/embedding",
        "http://ns.adobe.com/pdf/enc#RC",
    };

    /// <summary>
    /// True when the book is locked with DRM (Adobe ADEPT, Readium LCP, Apple FairPlay, ...): its text is encrypted for a
    /// licensed reader and SalPDF cannot show it. A file that is not a readable zip is not reported here; opening it says why.
    /// </summary>
    public static bool IsDrmProtected(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        try
        {
            using var zip = ZipFile.OpenRead(path);
            if (zip.GetEntry("META-INF/rights.xml") is not null || zip.GetEntry("META-INF/license.lcpl") is not null
                || zip.GetEntry("META-INF/sinf.xml") is not null)
                return true;
            if (zip.GetEntry("META-INF/encryption.xml") is not { } entry) return false;
            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "EncryptionMethod"
                    && reader.GetAttribute("Algorithm") is { } algorithm && !FontObfuscation.Contains(algorithm))
                    return true;
            }
            return false;
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
