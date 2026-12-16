// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using SalPDF.Benchmark.Corpus;
using SalPDF.Benchmark.Scoring;

namespace SalPDF.Benchmark.Readers;

/// <summary>
/// Reads an EPUB as a reading program would, and checks on the way what EPUBCheck checks first: the mimetype entry, the
/// package, that every file is listed and well formed, names that are unique and links that lead somewhere. A fault
/// throws <see cref="FormatException"/>.
/// </summary>
public sealed class EpubReader
{
    private static readonly XNamespace Opf = "http://www.idpf.org/2007/opf";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Html = "http://www.w3.org/1999/xhtml";
    private static readonly XNamespace Ops = "http://www.idpf.org/2007/ops";
    private static readonly XNamespace Ncx = "http://www.daisy.org/z3986/2005/ncx/";
    private static readonly HashSet<string> TextBlocks = ["h1", "h2", "h3", "h4", "h5", "h6", "p", "li", "figcaption", "td", "th"];
    private static readonly HashSet<string> OtherBlocks = ["ul", "ol", "table", "figure", "div", "hr", "section", "aside"];

    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XDocument> _pages = new(StringComparer.Ordinal);

    public string Title { get; }
    public string? Author { get; }
    public string Language { get; }
    public string? CoverFile { get; }

    /// <summary>The chapters in reading order, without the cover.</summary>
    public IReadOnlyList<string> Spine { get; }

    public IReadOnlyList<string> Paragraphs { get; }
    public IReadOnlyList<BenchTable> Tables { get; }
    public IReadOnlyList<BookContents> Contents { get; }

    /// <summary>The text each entry of <see cref="Contents"/> leads to.</summary>
    public IReadOnlyList<string> ContentsTargets { get; }

    public IReadOnlyList<BookLinkGolden> Links { get; }
    public int Pictures { get; }
    public int Notes { get; }

    public static EpubReader Open(string path) => new(path);

    /// <summary>The text of a chapter's file as it stands.</summary>
    public string Source(string file) => Encoding.UTF8.GetString(_files[file]);

    private EpubReader(string path)
    {
        using (var zip = ZipFile.OpenRead(path))
        {
            Require(zip.Entries.Count > 0 && zip.Entries[0].FullName == "mimetype" && zip.Entries[0].CompressedLength == zip.Entries[0].Length,
                "mimetype is not the first, stored entry");
            foreach (var entry in zip.Entries)
            {
                using var stream = entry.Open();
                using var data = new MemoryStream();
                stream.CopyTo(data);
                Require(_files.TryAdd(entry.FullName, data.ToArray()), $"{entry.FullName} is in the file twice");
            }
        }
        Require(Encoding.ASCII.GetString(_files["mimetype"]) == "application/epub+zip", "wrong mimetype");
        var container = Parse("META-INF/container.xml");
        var package = container.Descendants().Single(e => e.Name.LocalName == "rootfile").Attribute("full-path")!.Value;
        var opf = Parse(package);
        var root = package[..(package.LastIndexOf('/') + 1)];
        Title = opf.Descendants(Dc + "title").Single().Value;
        Author = opf.Descendants(Dc + "creator").SingleOrDefault()?.Value;
        Language = opf.Descendants(Dc + "language").Single().Value;
        Require(Title.Length > 0 && Language.Length > 0, "no title or language");
        Require(opf.Root!.Attribute("unique-identifier")!.Value == opf.Descendants(Dc + "identifier").Single().Attribute("id")!.Value, "no identifier");
        Require(opf.Descendants(Opf + "meta").Count(e => (string?)e.Attribute("property") == "dcterms:modified") == 1, "no modification date");

        var items = opf.Descendants(Opf + "item").ToDictionary(e => e.Attribute("id")!.Value, e => e, StringComparer.Ordinal);
        var listed = items.Values.Select(e => root + e.Attribute("href")!.Value).ToList();
        Require(listed.Distinct(StringComparer.Ordinal).Count() == listed.Count, "a file is listed twice");
        foreach (var file in listed) Require(_files.ContainsKey(file), $"{file} is listed but missing");
        foreach (var file in _files.Keys.Where(f => f.StartsWith(root, StringComparison.Ordinal) && f != package)) Require(listed.Contains(file), $"{file} is not listed");
        foreach (var item in items.Values) CheckType(root + item.Attribute("href")!.Value, item.Attribute("media-type")!.Value);
        CoverFile = items.Values.SingleOrDefault(e => (string?)e.Attribute("properties") == "cover-image")?.Attribute("href")!.Value;

        var order = opf.Descendants(Opf + "itemref").Select(e => root + items[e.Attribute("idref")!.Value].Attribute("href")!.Value).ToList();
        Require(order.Count > 0 && order.Distinct().Count() == order.Count, "the reading order is empty or repeats a file");
        foreach (var item in items.Values.Where(e => e.Attribute("media-type")!.Value == "application/xhtml+xml"))
        {
            var file = root + item.Attribute("href")!.Value;
            _pages[file] = Parse(file);
            CheckPage(file, _pages[file]);
        }
        var navigation = root + items.Values.Single(e => (string?)e.Attribute("properties") == "nav").Attribute("href")!.Value;
        Spine = [.. order.Where(file => Path.GetFileName(file) != "cover.xhtml")];
        foreach (var (file, page) in _pages)
        {
            foreach (var a in page.Descendants(Html + "a")) Target(file, a.Attribute("href")!.Value);
            foreach (var image in page.Descendants(Html + "img"))
            {
                Require(listed.Contains(Resolve(file, image.Attribute("src")!.Value)), $"{file}: picture {image.Attribute("src")!.Value} is missing");
                Require(image.Attribute("alt") is not null, $"{file}: a picture without alt");
            }
        }

        var nav = _pages[navigation].Descendants(Html + "nav").Single(e => (string?)e.Attribute(Ops + "type") == "toc");
        var contents = new List<BookContents>();
        var targets = new List<string>();
        Walk(nav.Element(Html + "ol")!, 0);
        Contents = contents;
        ContentsTargets = targets;
        // Readers of EPUB 2 see the same list.
        var ncx = Parse(root + "toc.ncx");
        var points = ncx.Descendants(Ncx + "navPoint").Select(e => e.Element(Ncx + "navLabel")!.Element(Ncx + "text")!.Value).ToList();
        Require(points.SequenceEqual(contents.Select(entry => entry.Title)), "toc.ncx and nav.xhtml differ");
        foreach (var point in ncx.Descendants(Ncx + "content")) Target(root + "toc.ncx", point.Attribute("src")!.Value);

        var paragraphs = new List<string>();
        var tables = new List<BenchTable>();
        var links = new List<BookLinkGolden>();
        foreach (var file in Spine)
        {
            var body = Body(file);
            foreach (var block in body.Descendants().Where(e => TextBlocks.Contains(e.Name.LocalName)))
                if (Own(block) is { Length: > 0 } text) paragraphs.Add(text);
            foreach (var table in body.Descendants(Html + "table"))
                tables.Add(new BenchTable(0, [.. table.Elements(Html + "tr").Select(row => (IReadOnlyList<BenchCell>)[.. row.Elements()
                    .Select(cell => new BenchCell(Normal(cell.Value), Span(cell, "rowspan"), Span(cell, "colspan")))])]));
            foreach (var a in body.Descendants(Html + "a").Where(a => a.Attribute(Ops + "type") is null && !IsBackLink(a)))
            {
                var href = a.Attribute("href")!.Value;
                links.Add(href.Contains(':', StringComparison.Ordinal) ? new BookLinkGolden(Normal(a.Value), href, true)
                    : new BookLinkGolden(Normal(a.Value), Target(file, href) is { } target ? Own(target) : "", false));
            }
        }
        Paragraphs = paragraphs;
        Tables = tables;
        Links = links;
        Pictures = Spine.Sum(file => _pages[file].Descendants(Html + "img").Count());
        Notes = Spine.Sum(file => _pages[file].Descendants(Html + "aside").Count());

        void Walk(XElement list, int level)
        {
            foreach (var item in list.Elements(Html + "li"))
            {
                var a = item.Element(Html + "a")!;
                contents.Add(new BookContents(Normal(a.Value), level));
                targets.Add(Target(navigation, a.Attribute("href")!.Value) is { } target ? Own(target) : "");
                if (item.Element(Html + "ol") is { } nested) Walk(nested, level + 1);
            }
        }
    }

    private static void CheckPage(string file, XDocument page)
    {
        Require(page.Root!.Name == Html + "html", $"{file} is not XHTML");
        var ids = page.Descendants().Attributes("id").Select(a => a.Value).ToList();
        Require(ids.Distinct(StringComparer.Ordinal).Count() == ids.Count, $"{file}: an id is used twice");
        Require(!string.IsNullOrWhiteSpace(page.Descendants(Html + "title").Single().Value), $"{file} has no title");
        Require(page.Descendants(Html + "a").All(a => !a.Ancestors(Html + "a").Any()), $"{file}: a link in a link");
        Require(page.Descendants().Where(e => e.Name.LocalName is "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
            .All(p => !p.Descendants().Any(e => TextBlocks.Contains(e.Name.LocalName) || OtherBlocks.Contains(e.Name.LocalName))), $"{file}: a block in a paragraph");
        foreach (var list in page.Descendants().Where(e => e.Name.LocalName is "ul" or "ol"))
            Require(list.Elements().Any() && list.Elements().All(e => e.Name.LocalName == "li"), $"{file}: a list without items");
    }

    private XElement Body(string file) => _pages[file].Descendants(Html + "body").Single();

    private static int Span(XElement cell, string name) => (int?)cell.Attribute(name) ?? 1;

    private static bool IsBackLink(XElement a) => a.Ancestors(Html + "aside").Any() && a.Attribute("href")!.Value.StartsWith("#fr", StringComparison.Ordinal);

    /// <summary>The text of a block without the blocks inside it, and without note numbers.</summary>
    private static string Own(XElement block)
    {
        var text = new StringBuilder();
        Add(block);
        var value = Normal(text.ToString());
        return block.Parent?.Name.LocalName == "aside" ? value.TrimStart('.', ' ') : value;

        void Add(XElement element)
        {
            foreach (var node in element.Nodes())
                switch (node)
                {
                    case XText value:
                        text.Append(value.Value);
                        break;
                    case XElement { Name.LocalName: "br" }:
                        text.Append(' ');
                        break;
                    case XElement child when !TextBlocks.Contains(child.Name.LocalName) && !OtherBlocks.Contains(child.Name.LocalName):
                        if (child.Name.LocalName == "a" && ((string?)child.Attribute(Ops + "type") == "noteref" || IsBackLink(child))) break;
                        Add(child);
                        break;
                }
        }
    }

    private static string Normal(string text) => TextMetric.Normalize(text);

    /// <summary>What a link leads to: the named element, the first block of a file, or null for an address outside the book.</summary>
    private XElement? Target(string from, string href)
    {
        if (href.Contains(':', StringComparison.Ordinal))
        {
            Require(Uri.TryCreate(href, UriKind.Absolute, out _), $"{from}: {href} is not an address");
            return null;
        }
        var hash = href.IndexOf('#', StringComparison.Ordinal);
        var file = hash == 0 ? from : Resolve(from, hash < 0 ? href : href[..hash]);
        Require(_pages.ContainsKey(file), $"{from}: {href} leads to no file");
        if (hash < 0) return Body(file).Elements().FirstOrDefault();
        return _pages[file].Descendants().SingleOrDefault(e => (string?)e.Attribute("id") == href[(hash + 1)..])
               ?? throw new FormatException($"EPUB: {from}: {href} leads nowhere.");
    }

    private static string Resolve(string from, string href) => from[..(from.LastIndexOf('/') + 1)] + Uri.UnescapeDataString(href);

    private void CheckType(string file, string type)
    {
        var data = _files[file].AsSpan();
        ReadOnlySpan<byte> png = [0x89, (byte)'P', (byte)'N', (byte)'G'], jpeg = [0xFF, 0xD8, 0xFF];
        var right = type switch
        {
            "image/png" => data.StartsWith(png),
            "image/jpeg" => data.StartsWith(jpeg),
            "application/xhtml+xml" => file.EndsWith(".xhtml", StringComparison.Ordinal),
            "application/x-dtbncx+xml" => file.EndsWith(".ncx", StringComparison.Ordinal),
            "text/css" => file.EndsWith(".css", StringComparison.Ordinal),
            _ => false,
        };
        Require(right, $"{file} is not {type}");
    }

    private XDocument Parse(string name)
    {
        Require(_files.TryGetValue(name, out var data), $"{name} is missing");
        using var stream = new MemoryStream(data!);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
        try { return XDocument.Load(reader, LoadOptions.PreserveWhitespace); }
        catch (XmlException e) { throw new FormatException($"EPUB: {name} is not well formed: {e.Message}", e); }
    }

    private static void Require(bool condition, string fault)
    {
        if (!condition) throw new FormatException("EPUB: " + fault + ".");
    }
}
