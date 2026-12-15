// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Security;
using System.Text;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Corpus;

/// <summary>
/// The synthetic e-books of the public corpus (category <c>ebook</c>, measured as format <c>pdf</c>): chapters with
/// sections, paragraphs with bold and italic words, a nested table of contents and, in the first chapter, a link to a
/// later section and one to the web. Odd books are EPUB 3 (navigation document), even ones EPUB 2 (NCX). Built from the
/// same vocabulary and seeded generator as the PDF corpus; the zip is stored uncompressed with a fixed date, so every run
/// writes the same bytes. The golden is the books' headings and paragraphs in reading order.
/// </summary>
public static class EbookGenerator
{
    public const string Category = "ebook";

    private static readonly DateTimeOffset Stamp = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static IReadOnlyList<CorpusDocument> Generate(string root, int count)
    {
        var written = new List<CorpusDocument>();
        for (var n = 1; n <= count; n++)
        {
            var id = $"{Category}/{Category}-{n:00}";
            var seed = CorpusGenerator.StableHash(id);
            var (epub, golden, language) = Build(n, new Prng(seed));
            var directory = Path.Combine(root, Category, $"{Category}-{n:00}");
            Directory.CreateDirectory(directory);
            File.WriteAllBytes(Path.Combine(directory, "source.epub"), epub);
            CorpusStore.WriteGolden(Path.Combine(directory, "golden"), golden);
            CorpusStore.WriteMeta(directory, new CorpusMeta(id, Category, language, CorpusGenerator.Source, CorpusGenerator.License, false,
                $"Seed {seed}; EPUB {(n % 2 == 1 ? 3 : 2)}; regenerate with: dotnet run --project tests/SalPDF.Benchmark -- generate-corpus"));
            written.Add(new CorpusDocument(id, directory));
        }
        return written;
    }

    private sealed record Section(string Id, string Title, IReadOnlyList<string> Paragraphs);

    private sealed record Chapter(string File, string Title, IReadOnlyList<Section> Sections);

    internal static (byte[] Epub, BenchDocument Golden, string Language) Build(int number, Prng random)
    {
        var language = number % 2 == 1 ? "id" : "en";
        var words = new Words(random, language);
        var title = words.Title();
        var chapters = new List<Chapter>();
        var count = 3 + number % 3;
        for (var c = 1; c <= count; c++)
        {
            var sections = new List<Section>();
            for (var s = 1; s <= 1 + (c + number) % 2; s++)
            {
                var paragraphs = new List<string>();
                for (var p = 0; p < 1 + (c + s) % 2; p++) paragraphs.Add(Html(words.RichParagraph(2)));
                sections.Add(new Section($"s{c}-{s}", words.Title(), paragraphs));
            }
            chapters.Add(new Chapter($"chapter{c}.xhtml", words.Title(), sections));
        }
        var target = chapters[^1].Sections[^1];
        var link = $"{Escape(words.Phrase(3))} <a href=\"{chapters[^1].File}#{target.Id}\">{Escape(words.Phrase(3))}</a> " +
                   $"{Escape(words.Phrase(2).ToLowerInvariant())} <a href=\"https://example.org/salpdf/{number}\">{Escape(words.Phrase(2).ToLowerInvariant())}</a>.";

        var golden = new List<string>();
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "mimetype", "application/epub+zip");
            Add(zip, "META-INF/container.xml", """
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles><rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/></rootfiles>
                </container>
                """);
            foreach (var (chapter, index) in chapters.Select((c, i) => (c, i)))
            {
                var body = new StringBuilder();
                body.Append(CultureInfo.InvariantCulture, $"<h1>{Escape(chapter.Title)}</h1>");
                golden.Add(chapter.Title);
                if (index == 0)
                {
                    body.Append(CultureInfo.InvariantCulture, $"<p>{link}</p>");
                    golden.Add(Text(link));
                }
                foreach (var section in chapter.Sections)
                {
                    body.Append(CultureInfo.InvariantCulture, $"<h2 id=\"{section.Id}\">{Escape(section.Title)}</h2>");
                    golden.Add(section.Title);
                    foreach (var paragraph in section.Paragraphs)
                    {
                        body.Append(CultureInfo.InvariantCulture, $"<p>{paragraph}</p>");
                        golden.Add(Text(paragraph));
                    }
                }
                Add(zip, $"OEBPS/{chapter.File}", Page(chapter.Title, language, body.ToString()));
            }

            var epub3 = number % 2 == 1;
            var manifest = new StringBuilder();
            var spine = new StringBuilder();
            foreach (var (chapter, index) in chapters.Select((c, i) => (c, i)))
            {
                manifest.Append(CultureInfo.InvariantCulture, $"<item id=\"c{index + 1}\" href=\"{chapter.File}\" media-type=\"application/xhtml+xml\"/>");
                spine.Append(CultureInfo.InvariantCulture, $"<itemref idref=\"c{index + 1}\"/>");
            }
            if (epub3)
            {
                var nav = new StringBuilder();
                foreach (var chapter in chapters)
                {
                    nav.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{chapter.File}\">{Escape(chapter.Title)}</a><ol>");
                    foreach (var section in chapter.Sections)
                        nav.Append(CultureInfo.InvariantCulture, $"<li><a href=\"{chapter.File}#{section.Id}\">{Escape(section.Title)}</a></li>");
                    nav.Append("</ol></li>");
                }
                Add(zip, "OEBPS/nav.xhtml", Page(title, language, $"<nav epub:type=\"toc\" id=\"toc\"><ol>{nav}</ol></nav>"));
                manifest.Insert(0, "<item id=\"nav\" href=\"nav.xhtml\" media-type=\"application/xhtml+xml\" properties=\"nav\"/>");
            }
            else
            {
                var points = new StringBuilder();
                var order = 0;
                foreach (var chapter in chapters)
                {
                    points.Append(CultureInfo.InvariantCulture,
                        $"<navPoint id=\"p{++order}\" playOrder=\"{order}\"><navLabel><text>{Escape(chapter.Title)}</text></navLabel><content src=\"{chapter.File}\"/>");
                    foreach (var section in chapter.Sections)
                        points.Append(CultureInfo.InvariantCulture,
                            $"<navPoint id=\"p{++order}\" playOrder=\"{order}\"><navLabel><text>{Escape(section.Title)}</text></navLabel><content src=\"{chapter.File}#{section.Id}\"/></navPoint>");
                    points.Append("</navPoint>");
                }
                Add(zip, "OEBPS/toc.ncx", $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1">
                      <head><meta name="dtb:uid" content="urn:salpdf:ebook-{number:00}"/></head>
                      <docTitle><text>{Escape(title)}</text></docTitle>
                      <navMap>{points}</navMap>
                    </ncx>
                    """);
                manifest.Insert(0, "<item id=\"ncx\" href=\"toc.ncx\" media-type=\"application/x-dtbncx+xml\"/>");
            }
            Add(zip, "OEBPS/content.opf", $"""
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="{(epub3 ? "3.0" : "2.0")}" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="id">urn:salpdf:ebook-{number:00}</dc:identifier>
                    <dc:title>{Escape(title)}</dc:title>
                    <dc:creator>SalPDF</dc:creator>
                    <dc:language>{language}</dc:language>
                  </metadata>
                  <manifest>{manifest}</manifest>
                  <spine{(epub3 ? "" : " toc=\"ncx\"")}>{spine}</spine>
                </package>
                """);
        }
        return (stream.ToArray(), new BenchDocument { Paragraphs = golden }, language);
    }

    /// <summary>Runs as XHTML: bold and italic words in &lt;b&gt; and &lt;i&gt; (colour is left to the book's style).</summary>
    private static string Html(IReadOnlyList<Run> runs) => string.Join(' ', runs.Select(run => run.Font switch
    {
        CorpusFont.HelveticaBold => $"<b>{Escape(run.Text)}</b>",
        CorpusFont.HelveticaOblique => $"<i>{Escape(run.Text)}</i>",
        _ => Escape(run.Text),
    }));

    /// <summary>The text of a piece of XHTML (tags dropped, the few entities <see cref="Escape"/> writes decoded).</summary>
    private static string Text(string html)
    {
        var text = new StringBuilder(html.Length);
        var tag = false;
        foreach (var ch in html)
        {
            if (ch == '<') tag = true;
            else if (ch == '>') tag = false;
            else if (!tag) text.Append(ch);
        }
        return text.ToString().Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal).Replace("&apos;", "'", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
    }

    private static string Escape(string text) => SecurityElement.Escape(text);

    private static string Page(string title, string language, string body) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="{language}" xml:lang="{language}">
        <head><title>{Escape(title)}</title></head>
        <body>{body}</body>
        </html>
        """;

    /// <summary>Stored, not deflated, with a fixed date: the same bytes on every run and platform.</summary>
    private static void Add(ZipArchive zip, string name, string text)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.NoCompression);
        entry.LastWriteTime = Stamp;
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text.ReplaceLineEndings("\n"));
    }
}
