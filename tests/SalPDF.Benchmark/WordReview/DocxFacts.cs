// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Xml.Linq;
using SalPDF.Benchmark.Readers;

namespace SalPDF.Benchmark.WordReview;

/// <summary>How a Word document is built: what somebody who edits it meets.</summary>
internal sealed record DocxFacts
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private static readonly XNamespace Mc = "http://schemas.openxmlformats.org/markup-compatibility/2006";

    /// <summary>Body paragraphs with text outside tables and text boxes, in order.</summary>
    public required IReadOnlyList<string> Paragraphs { get; init; }

    /// <summary>All text of the body in document order, text boxes and tables too.</summary>
    public required string Text { get; init; }

    public int Letters { get; init; }

    /// <summary>Letters in text boxes or frames, which do not flow.</summary>
    public int BoxedLetters { get; init; }

    public int TextBoxes { get; init; }
    public int Tables { get; init; }
    public int Headings { get; init; }
    public int ListItems { get; init; }
    public int Links { get; init; }
    public int Notes { get; init; }
    public int Pictures { get; init; }

    /// <summary>Headers and footers with text.</summary>
    public int RunningParts { get; init; }

    /// <summary>Paragraphs laid out with tab stops where a table would be.</summary>
    public int TabbedRows { get; init; }

    /// <summary>Paragraphs that end in the middle of a sentence which goes on in the next one.</summary>
    public int BrokenParagraphs { get; init; }

    public static DocxFacts Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var body = Load(zip, "word/document.xml")!.Root!.Element(W + "body")!;
        var all = body.Descendants().Where(element => !element.Ancestors(Mc + "Fallback").Any()).ToList();
        var texts = all.Where(element => element.Name == W + "t").ToList();
        var paragraphs = all.Where(element => element.Name == W + "p").ToList();
        var free = paragraphs.Where(p => !p.Ancestors().Any(a => a.Name == W + "txbxContent" || a.Name == W + "tbl") && !Framed(p)).ToList();
        var flowing = free.Select(Plain).Where(text => text.Trim().Length > 0).ToList();
        // What Word writes around the text counts where it shows: header, footer, list markers and footnotes.
        var around = zip.Entries.Any(entry => entry.FullName.StartsWith("word/header", StringComparison.Ordinal) || entry.FullName.StartsWith("word/footer", StringComparison.Ordinal) ||
            entry.FullName is "word/footnotes.xml" or "word/numbering.xml");
        return new DocxFacts
        {
            Paragraphs = flowing,
            Text = string.Join('\n', around ? DocxReader.Read(path).Paragraphs : paragraphs.Select(Plain)),
            Letters = texts.Sum(Count),
            BoxedLetters = texts.Where(t => t.Ancestors(W + "txbxContent").Any() || Framed(t.Ancestors(W + "p").First())).Sum(Count),
            TextBoxes = all.Count(element => element.Name == W + "txbxContent") + paragraphs.Count(Framed),
            Tables = all.Count(element => element.Name == W + "tbl"),
            Headings = paragraphs.Count(p => ((string?)p.Element(W + "pPr")?.Element(W + "pStyle")?.Attribute(W + "val"))?.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) == true),
            ListItems = paragraphs.Count(p => p.Element(W + "pPr")?.Element(W + "numPr") is not null),
            Links = all.Count(element => element.Name == W + "hyperlink"),
            Notes = all.Count(element => element.Name == W + "footnoteReference" || element.Name == W + "endnoteReference"),
            Pictures = all.Count(element => element.Name == Wp + "inline" || element.Name == Wp + "anchor"),
            RunningParts = zip.Entries.Count(entry => entry.FullName.StartsWith("word/header", StringComparison.Ordinal) || entry.FullName.StartsWith("word/footer", StringComparison.Ordinal)
                ? Load(zip, entry.FullName)!.Descendants(W + "t").Any(t => t.Value.Trim().Length > 0) : false),
            TabbedRows = free.Count(p => p.Descendants(W + "r").Elements(W + "tab").Any() && Plain(p).Trim().Contains('\t', StringComparison.Ordinal)),
            BrokenParagraphs = flowing.Zip(flowing.Skip(1)).Count(pair => Breaks(pair.First.TrimEnd(), pair.Second.TrimStart())),
        };

        static bool Framed(XElement paragraph) => paragraph.Element(W + "pPr")?.Element(W + "framePr") is not null;
        static int Count(XElement text) => text.Value.Count(char.IsLetterOrDigit);
    }

    internal static bool Breaks(string first, string second) =>
        first.Length >= 30 && second.Length > 0 && char.IsLower(second[0]) && (char.IsLetterOrDigit(first[^1]) || first[^1] is ',' or '-');

    private static string Plain(XElement paragraph) => string.Concat(paragraph.Descendants()
        .Where(element => element.Ancestors(W + "p").First() == paragraph && !element.Ancestors(Mc + "Fallback").Any())
        .Select(element => element.Name == W + "t" ? element.Value : element.Name == W + "tab" && element.Parent?.Name == W + "r" ? "\t" : element.Name == W + "br" ? "\n" : ""));

    private static XDocument? Load(ZipArchive zip, string name)
    {
        if (zip.GetEntry(name) is not { } entry) return null;
        using var stream = entry.Open();
        return XDocument.Load(stream);
    }
}
