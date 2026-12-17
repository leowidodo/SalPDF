// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;

namespace SalPDF.Benchmark.Readers;

/// <summary>What Word shows around and in front of the text of the body: headers, footers, page numbers, list markers and
/// footnotes. It keeps count while the body is read from start to end.</summary>
internal sealed class DocxFurniture
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    private readonly ZipArchive _zip;
    private readonly IReadOnlyList<XElement> _sections;
    private readonly Dictionary<string, string> _parts;
    private readonly Dictionary<string, XElement> _notes;
    private readonly Dictionary<string, XElement> _lists = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _counts = new(StringComparer.Ordinal);
    private readonly List<(string Id, int Number)> _pageNotes = [];
    private int _section;
    private int _number = 1;
    private int _noteCount;
    private int _own;
    private bool _first = true;

    public DocxFurniture(ZipArchive zip, IReadOnlyList<XElement> sections)
    {
        (_zip, _sections) = (zip, sections);
        _parts = OfficeReader.Relationships(zip, "word/document.xml");
        _notes = OfficeReader.OptionalPart(zip, "word/footnotes.xml")?.Root?.Elements(W + "footnote")
            .Where(note => note.Attribute(W + "type") is null).ToDictionary(note => (string)note.Attribute(W + "id")!, StringComparer.Ordinal) ?? [];
        if (OfficeReader.OptionalPart(zip, "word/numbering.xml")?.Root is { } numbering)
            foreach (var list in numbering.Elements(W + "num"))
                if (numbering.Elements(W + "abstractNum").FirstOrDefault(kind => (string?)kind.Attribute(W + "abstractNumId") == (string?)list.Element(W + "abstractNumId")?.Attribute(W + "val")) is { } found)
                    _lists[(string)list.Attribute(W + "numId")!] = found;
        HasBands = _notes.Count > 0 || sections.Any(section => section.Elements().Any(element => element.Name == W + "headerReference" || element.Name == W + "footerReference"));
        Start();
    }

    /// <summary>The document has a header, a footer or footnotes: what stands on which page matters to the reading order.</summary>
    public bool HasBands { get; }

    /// <summary>A continuous section starts on the same page.</summary>
    public void Continue() => _section++;

    public void Next(bool section)
    {
        _number++;
        _first = section;
        if (!section) return;
        _section++;
        Start();
    }

    private void Start()
    {
        if (_section < _sections.Count && _sections[_section].Element(W + "pgNumType")?.Attribute(W + "start") is { } start)
            _number = (int)OfficeReader.Number(start.Value);
    }

    public void Begin(Action<XElement> read)
    {
        if (Part("headerReference") is { } header) read(header);
    }

    public void End(Action<XElement> read)
    {
        foreach (var (id, number) in _pageNotes.ToList())
            if (_notes.TryGetValue(id, out var note))
            {
                _own = number;
                read(note);
            }
        _pageNotes.Clear();
        if (Part("footerReference") is { } footer) read(footer);
    }

    /// <summary>The header or footer of the page; a section without one has that of the section before it.</summary>
    private XElement? Part(string reference)
    {
        if (_sections.Count == 0) return null;
        var own = _sections[Math.Min(_section, _sections.Count - 1)];
        var type = _first && own.Element(W + "titlePg") is not null ? "first" : "default";
        for (var at = Math.Min(_section, _sections.Count - 1); at >= 0; at--)
            if (_sections[at].Elements(W + reference).FirstOrDefault(element => (string?)element.Attribute(W + "type") == type) is { } found)
                return OfficeReader.OptionalPart(_zip, _parts[(string)found.Attribute(R + "id")!])?.Root;
        return null;
    }

    /// <summary>The runs of a paragraph as Word shows them: with its list marker, page numbers and the numbers of footnotes.</summary>
    /// <param name="nested">Also those of text boxes in it.</param>
    public List<XElement> Runs(XElement paragraph, bool nested = false)
    {
        var runs = new List<XElement>();
        if (Marker(paragraph) is { } marker) runs.Add(marker);
        foreach (var element in nested ? paragraph.Descendants(W + "r") : paragraph.Elements().SelectMany(element =>
                     element.Name == W + "r" ? [element] : element.Name == W + "hyperlink" || element.Name == W + "fldSimple" ? element.Elements(W + "r") : []))
            runs.Add(Shown(element));
        return runs;
    }

    private XElement Shown(XElement run)
    {
        var field = run.Parent is { } parent && parent.Name == W + "fldSimple" ? ((string?)parent.Attribute(W + "instr"))?.Trim().Split(' ')[0] : null;
        var reference = run.Element(W + "footnoteReference");
        var own = run.Element(W + "footnoteRef");
        if (field != "PAGE" && reference is null && own is null) return run;
        var shown = new XElement(run);
        if (field == "PAGE") shown.Elements(W + "t").First().Value = Format(_number, (string?)_sections[Math.Min(_section, _sections.Count - 1)].Element(W + "pgNumType")?.Attribute(W + "fmt"));
        if (reference is not null)
        {
            _noteCount++;
            _pageNotes.Add(((string)reference.Attribute(W + "id")!, _noteCount));
            if (reference.Attribute(W + "customMarkFollows") is null) shown.Element(W + "footnoteReference")!.ReplaceWith(Written(_noteCount));
        }
        if (own is not null) shown.Element(W + "footnoteRef")!.ReplaceWith(Written(_own));
        return shown;

        static XElement Written(int number) => new(W + "t", number.ToString(CultureInfo.InvariantCulture));
    }

    private XElement? Marker(XElement paragraph)
    {
        var properties = paragraph.Element(W + "pPr")?.Element(W + "numPr");
        var id = (string?)properties?.Element(W + "numId")?.Attribute(W + "val");
        if (id is null || !_lists.TryGetValue(id, out var list)) return null;
        var depth = (string?)properties!.Element(W + "ilvl")?.Attribute(W + "val") ?? "0";
        if (list.Elements(W + "lvl").FirstOrDefault(level => (string?)level.Attribute(W + "ilvl") == depth) is not { } level) return null;
        var key = id + "/" + depth;
        var number = _counts[key] = _counts.TryGetValue(key, out var last) ? last + 1 : (int)OfficeReader.Number((string?)level.Element(W + "start")?.Attribute(W + "val") ?? "1");
        var format = (string?)level.Element(W + "numFmt")?.Attribute(W + "val");
        var text = (string?)level.Element(W + "lvlText")?.Attribute(W + "val") ?? "";
        if (format != "bullet") text = text.Replace("%" + (int.Parse(depth, CultureInfo.InvariantCulture) + 1).ToString(CultureInfo.InvariantCulture), Format(number, format), StringComparison.Ordinal);
        return text.Length == 0 ? null : new XElement(W + "r", level.Element(W + "rPr"), new XElement(W + "t", text), new XElement(W + "tab"));
    }

    private static string Format(int number, string? format) => format switch
    {
        "lowerLetter" when number is > 0 and <= 26 => ((char)('a' + number - 1)).ToString(),
        "lowerRoman" => Roman(number),
        _ => number.ToString(CultureInfo.InvariantCulture),
    };

    private static string Roman(int number)
    {
        var result = "";
        foreach (var (value, sign) in new[] { (100, "c"), (90, "xc"), (50, "l"), (40, "xl"), (10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i") })
            for (; number >= value; number -= value) result += sign;
        return result;
    }
}
