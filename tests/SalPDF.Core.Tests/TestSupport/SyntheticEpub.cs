// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;

namespace SalPDF.Core.Tests;

#pragma warning disable CA1812

/// <summary>
/// Writes a small EPUB 3 book by hand (our own text, no third-party content): a stored <c>mimetype</c>, the container,
/// the package, a navigation document (the table of contents) and one XHTML file per chapter.
/// </summary>
internal static class SyntheticEpub
{
    /// <summary>A book of <paramref name="chapters"/> chapters of <paramref name="paragraphs"/> paragraphs each.
    /// Every chapter starts with a heading "Chapter n" and a paragraph that holds the word "Marker{n}". With
    /// <paramref name="links"/>, chapter 1 also links to the last chapter and to a web address.</summary>
    public static byte[] Build(int chapters = 3, int paragraphs = 30, bool drm = false, bool links = false)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "mimetype", "application/epub+zip", CompressionLevel.NoCompression);
            Add(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            if (drm)
            {
                // What a DRM-locked book carries: encrypted chapters (not the font obfuscation every EPUB may use).
                Add(zip, "META-INF/encryption.xml", """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <encryption xmlns="urn:oasis:names:tc:opendocument:xmlns:container" xmlns:enc="http://www.w3.org/2001/04/xmlenc#">
                      <enc:EncryptedData>
                        <enc:EncryptionMethod Algorithm="http://www.w3.org/2001/04/xmlenc#aes128-cbc"/>
                        <enc:CipherData><enc:CipherReference URI="OEBPS/chapter1.xhtml"/></enc:CipherData>
                      </enc:EncryptedData>
                    </encryption>
                    """);
            }

            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            var nav = new StringBuilder();
            for (var c = 1; c <= chapters; c++)
            {
                manifest.Append(CultureInfo.InvariantCulture, $"""<item id="c{c}" href="chapter{c}.xhtml" media-type="application/xhtml+xml"/>""");
                spine.Append(CultureInfo.InvariantCulture, $"""<itemref idref="c{c}"/>""");
                nav.Append(CultureInfo.InvariantCulture, $"""<li><a href="chapter{c}.xhtml">Chapter {c}</a></li>""");
                var body = new StringBuilder();
                body.Append(CultureInfo.InvariantCulture, $"<h1>Chapter {c}</h1><p>Marker{c} begins this chapter.</p>");
                if (links && c == 1)
                    body.Append(CultureInfo.InvariantCulture,
                        $"""<p>Read <a href="chapter{chapters}.xhtml">the last chapter</a> or <a href="https://example.org/salpdf">the web page</a>.</p>""");
                for (var p = 1; p <= paragraphs; p++)
                    body.Append(CultureInfo.InvariantCulture, $"<p>Paragraph {p} of chapter {c}. SalPDF lays this text out again whenever the size of the letters changes, so a reader keeps the same place in the book.</p>");
                Add(zip, $"OEBPS/chapter{c}.xhtml", Page($"Chapter {c}", body.ToString()));
            }
            Add(zip, "OEBPS/nav.xhtml", Page("Contents", $"""<nav epub:type="toc" id="toc"><ol>{nav}</ol></nav>"""));
            Add(zip, "OEBPS/content.opf", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="id">urn:uuid:5a1bdf00-0000-4000-8000-000000000001</dc:identifier>
                    <dc:title>SalPDF Test Book</dc:title>
                    <dc:creator>SalPDF Tests</dc:creator>
                    <dc:language>en</dc:language>
                    <meta property="dcterms:modified">2026-12-14T00:00:00Z</meta>
                  </metadata>
                  <manifest><item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>{manifest}</manifest>
                  <spine>{spine}</spine>
                </package>
                """);
        }
        return stream.ToArray();
    }

    public static string Write(string directory, string name = "book.epub", int chapters = 3, int paragraphs = 30, bool drm = false,
        bool links = false)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllBytes(path, Build(chapters, paragraphs, drm, links));
        return path;
    }

    private static string Page(string title, string body) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
        <head><title>{SecurityElement.Escape(title)}</title></head>
        <body>{body}</body>
        </html>
        """;

    private static void Add(ZipArchive zip, string name, string text, CompressionLevel level = CompressionLevel.Optimal)
    {
        var entry = zip.CreateEntry(name, level);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text);
    }
}
