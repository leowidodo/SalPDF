// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Security;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using SalPDF.Conversion.Epub;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace SalPDF.Conversion.Exact.Flow;

/// <summary>
/// Writes flowing Word (<see cref="FlowLayout"/>): each PDF page is a section of its own size whose margins are the
/// page's content edges; paragraphs, tables and pictures follow each other in reading order with the gaps of the PDF
/// as space before; text in columns is a continuous section with Word columns. Nothing is positioned absolutely, so
/// the text reflows when it is edited.
/// </summary>
internal static class FlowWordWriter
{
    public static void Write(IReadOnlyList<FlowPage> pages, string path)
    {
        ArgumentNullException.ThrowIfNull(pages);
        FlowLayout.MarkHeadings(pages);
        using var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document);
        var main = document.AddMainDocumentPart();
        var body = new Body();
        main.Document = new Document(body);
        Feed(main.AddNewPart<StyleDefinitionsPart>(), Styles(pages));
        Feed(main.AddNewPart<DocumentSettingsPart>(), Settings);
        var state = new State(main);
        WriteLists(pages, state);
        WriteNotes(pages, state);
        if (pages.Count == 0) body.Append(new Paragraph(), new SectionProperties());
        for (var index = 0; index < pages.Count; index++)
        {
            var page = pages[index];
            var segments = Segments(page.Blocks);
            for (var s = 0; s < segments.Count; s++)
            {
                var (columns, blocks) = segments[s];
                var elements = new List<OpenXmlElement>();
                state.KeepGaps = page.KeepGaps;
                state.Notes = page.Notes;
                if (columns is null)
                    elements.AddRange(Elements(blocks, page.Left, page.Right, state));
                else
                    for (var c = 0; c < columns.Columns.Count; c++)
                    {
                        var column = columns.Columns[c];
                        var content = Elements(column.Blocks, column.Left, column.Right, state);
                        if (c < columns.Columns.Count - 1)
                        {
                            if (content.LastOrDefault() is not Paragraph last) content.Add(last = Spacer());
                            last.Append(new Run(new Break { Type = BreakValues.Column }));
                        }
                        elements.AddRange(content);
                    }
                if (page.KeepGaps && s + 1 < segments.Count && segments[s + 1].Columns is { SpaceBefore: > 0 } next) Gap(elements, next.SpaceBefore);
                var section = Section(page, columns, s == 0 ? SectionMarkValues.NextPage : SectionMarkValues.Continuous);
                if (s == 0) WriteBands(section, pages, index, state);
                if (PageNumberType(pages, index, s == 0) is { } numbering)
                    section.InsertAfter(numbering, section.GetFirstChild<PageMargin>());
                if (s == 0 && page.First is not null) section.Append(new TitlePage());
                if (index == pages.Count - 1 && s == segments.Count - 1)
                {
                    if (elements.Count == 0 || elements[^1] is Table) elements.Add(Spacer());
                    body.Append(elements);
                    body.Append(section);
                }
                else
                {
                    // The paragraph that ends a section shows no line of its own.
                    if (elements.LastOrDefault() is not Paragraph last || state.Part is MainDocumentPart && blocks.LastOrDefault() is FlowRule) elements.Add(last = Spacer());
                    (last.ParagraphProperties ??= new ParagraphProperties()).Append(section);
                    body.Append(elements);
                }
            }
        }
        main.Document.Save();
    }

    /// <summary>The lists of the document, each with a marker that looks as in the PDF.</summary>
    private static void WriteLists(IReadOnlyList<FlowPage> pages, State state)
    {
        var lists = pages.SelectMany(page => page.Blocks).SelectMany(Items).Select(paragraph => paragraph.Item).OfType<FlowList>()
            .Distinct(ReferenceEqualityComparer.Instance).Cast<FlowList>().ToList();
        if (lists.Count == 0) return;
        var numbering = new Numbering();
        for (var index = 0; index < lists.Count; index++)
        {
            var list = lists[index];
            state.Lists[list] = index + 1;
            var look = new NumberingSymbolRunProperties(Properties(list.Look, null).ChildElements.Select(child => child.CloneNode(true)));
            numbering.Append(new AbstractNum(
                new MultiLevelType { Val = MultiLevelValues.SingleLevel },
                new Level(
                    new StartNumberingValue { Val = Math.Max(1, list.Start) },
                    new NumberingFormat
                    {
                        Val = list.Kind switch
                        {
                            MarkerKind.Bullet => NumberFormatValues.Bullet,
                            MarkerKind.Letter => NumberFormatValues.LowerLetter,
                            MarkerKind.Roman => NumberFormatValues.LowerRoman,
                            _ => NumberFormatValues.Decimal,
                        },
                    },
                    new LevelText { Val = list.Kind == MarkerKind.Bullet ? list.Before : $"{list.Before}%1{list.After}" },
                    new LevelJustification { Val = LevelJustificationValues.Left },
                    look) { LevelIndex = 0 }) { AbstractNumberId = index });
        }
        for (var index = 0; index < lists.Count; index++) numbering.Append(new NumberingInstance(new AbstractNumId { Val = index }) { NumberID = index + 1 });
        var part = state.Main.AddNewPart<NumberingDefinitionsPart>();
        part.Numbering = numbering;

        static IEnumerable<FlowParagraph> Items(FlowBlock block) => block switch
        {
            FlowParagraph paragraph => [paragraph],
            FlowColumns columns => columns.Columns.SelectMany(column => column.Blocks).SelectMany(Items),
            FlowTable table => table.Cells.SelectMany(cell => cell.Content).SelectMany(Items),
            _ => [],
        };
    }

    private static void WriteNotes(IReadOnlyList<FlowPage> pages, State state)
    {
        var written = pages.Where(page => page.Notes is { Count: > 0 }).ToList();
        if (written.Count == 0) return;
        var notes = written.SelectMany(page => page.Notes!.Values.Select(note => (Page: page, Note: note))).ToList();
        state.CountedNotes = notes.Select((entry, index) => entry.Note.Mark == (index + 1).ToString(CultureInfo.InvariantCulture)).All(counted => counted);
        var part = state.Main.AddNewPart<FootnotesPart>();
        part.Footnotes = new Footnotes();
        state.Part = part;
        var sample = written.FirstOrDefault(page => page.NoteRule is not null) ?? written[0];
        // The line above the notes as the PDF has it, with the room between it and the first note.
        var separator = sample.NoteRule is { } rule
            ? WriteRule(new FlowRule(rule.Left, rule.Right, rule.Y), sample.Left, sample.Right) : Spacer();
        if (sample.NoteRule is { } line && separator.ParagraphProperties?.SpacingBetweenLines is { } spacing)
        {
            // The text keeps as far from the line as it does on the fullest page.
            spacing.Before = Twips(Math.Clamp(line.Y - (sample.JoinedBottom ?? sample.Bottom) - 6, 0, 30)).ToString(CultureInfo.InvariantCulture);
            spacing.After = Twips(Math.Clamp(sample.NoteTop - line.Y, 0, 20)).ToString(CultureInfo.InvariantCulture);
        }
        part.Footnotes.Append(new Footnote(separator) { Type = FootnoteEndnoteValues.Separator, Id = -1 },
            new Footnote(Spacer()) { Type = FootnoteEndnoteValues.ContinuationSeparator, Id = 0 });
        for (var index = 0; index < notes.Count; index++)
        {
            var (page, note) = notes[index];
            state.NoteIds[note] = index + 1;
            state.Own = note.Own;
            part.Footnotes.Append(new Footnote(note.Content.Select(paragraph => WriteParagraph(paragraph, page.Left, page.Right, state))) { Id = index + 1 });
        }
        (state.Part, state.Own) = (state.Main, null);
        var settings = state.Main.DocumentSettingsPart!;
        Feed(settings, Settings.Replace("<w:compat>", "<w:footnotePr><w:footnote w:id=\"-1\"/><w:footnote w:id=\"0\"/></w:footnotePr><w:compat>", StringComparison.Ordinal));
    }

    /// <summary>The header and footer of the page; a page with those of the page before it inherits them.</summary>
    private static void WriteBands(SectionProperties section, IReadOnlyList<FlowPage> pages, int index, State state)
    {
        var page = pages[index];
        var before = index == 0 ? null : pages[index - 1];
        if (page.First is not null)
        {
            // Nothing is taken over from the section before.
            foreach (var reference in References(page.First.Value.Header, page.First.Value.Footer, true, true, HeaderFooterValues.First)
                         .Concat(References(page.Header, page.Footer, true, true, HeaderFooterValues.Default)).Reverse()) section.PrependChild(reference);
            return;
        }
        if (before is null ? page.Header is null && page.Footer is null
            : before.Header is null && before.Footer is null && page.Header is null && page.Footer is null ||
              FlowDocument.SameBands(before, page) && Math.Abs(before.Left - page.Left) < 0.5 && Math.Abs(before.Right - page.Right) < 0.5) return;
        foreach (var reference in References(page.Header, page.Footer, page.Header is not null || before?.Header is not null,
                     page.Footer is not null || before?.Footer is not null, HeaderFooterValues.Default).Reverse()) section.PrependChild(reference);

        IEnumerable<OpenXmlElement> References(FlowBand? header, FlowBand? footer, bool top, bool bottom, HeaderFooterValues type)
        {
            var references = new List<OpenXmlElement>();
            if (top)
            {
                var part = state.Main.AddNewPart<HeaderPart>();
                part.Header = new Header(Content(header, part));
                references.Add(new HeaderReference { Type = type, Id = state.Main.GetIdOfPart(part) });
            }
            if (bottom)
            {
                var part = state.Main.AddNewPart<FooterPart>();
                part.Footer = new Footer(Content(footer, part));
                references.Add(new FooterReference { Type = type, Id = state.Main.GetIdOfPart(part) });
            }
            return references;
        }

        List<OpenXmlElement> Content(FlowBand? band, OpenXmlPart part)
        {
            if (band is null) return [Spacer()];
            (state.Part, state.Numbers) = (part, band.Numbers);
            var elements = Elements(band.Blocks, page.Left, page.Right, state);
            (state.Part, state.Numbers) = (state.Main, null);
            if (elements.Count == 0 || elements[^1] is Table) elements.Add(Spacer());
            return elements;
        }
    }

    /// <summary>Where the numbers on the pages do not simply count on from the page before, the section says so.</summary>
    private static PageNumberType? PageNumberType(IReadOnlyList<FlowPage> pages, int index, bool first)
    {
        var page = pages[index];
        if (page.Number is not { } number) return null;
        var expected = 1;
        for (var at = 0; at < index; at++) expected = (pages[at].Number ?? expected) + pages[at].Pages;
        var numbering = new PageNumberType();
        if (first && number != expected) numbering.Start = number;
        if (page.RomanNumber) numbering.Format = NumberFormatValues.LowerRoman;
        return numbering.HasAttributes ? numbering : null;
    }

    /// <summary>The blocks of a page in sections: runs of ordinary blocks, and each set of columns on its own.</summary>
    private static List<(FlowColumns? Columns, List<FlowBlock> Blocks)> Segments(IReadOnlyList<FlowBlock> blocks)
    {
        var segments = new List<(FlowColumns?, List<FlowBlock>)>();
        foreach (var block in blocks)
        {
            if (block is FlowColumns columns) segments.Add((columns, [block]));
            else if (segments.Count > 0 && segments[^1].Item1 is null) segments[^1].Item2.Add(block);
            else segments.Add((null, [block]));
        }
        if (segments.Count == 0) segments.Add((null, []));
        return segments;
    }

    private static SectionProperties Section(FlowPage page, FlowColumns? columns, SectionMarkValues start)
    {
        var empty = page.Blocks.Count == 0;
        var gap = Math.Max(0, page.Height - page.Bottom);
        // Leave some room below the content, so text that sets a little longer in Word stays on its page.
        var bottom = empty ? 72 : gap - Math.Min(24, gap / 2);
        // Where a paragraph goes on over the page, the page must end after the same line.
        if (page.NoteBottom is { } notes) bottom = Math.Max(0, page.Height - notes - 2);
        else if (page.JoinedBottom is { } joined) bottom = Math.Max(0, page.Height - Math.Max(joined, page.Bottom) - 3);
        else if (page.Footer is { } footer) bottom = Math.Max(bottom, Math.Min(gap, page.Height - footer.Top) - 2);
        var section = new SectionProperties(
            new SectionType { Val = start },
            new PageSize
            {
                Width = (UInt32Value)(uint)Twips(page.Width), Height = (UInt32Value)(uint)Twips(page.Height),
                Orient = page.Width > page.Height ? PageOrientationValues.Landscape : null,
            },
            new PageMargin
            {
                Top = Twips(empty ? 72 : Math.Max(0, page.Top)), Bottom = Twips(bottom),
                Left = (UInt32Value)(uint)Twips(empty ? 72 : Math.Max(0, page.Left)),
                Right = (UInt32Value)(uint)Twips(empty ? 72 : Math.Max(0, page.Width - page.Right)),
                Header = (UInt32Value)(uint)Twips(Math.Max(0, page.Header?.Top ?? page.First?.Header?.Top ?? 0)),
                Footer = (UInt32Value)(uint)Twips(Math.Max(0, (page.Footer ?? page.First?.Footer) is { } band ? page.Height - band.Bottom - 1 : 0)), Gutter = 0U,
            });
        if (columns is not null)
        {
            var element = new Columns { EqualWidth = false, ColumnCount = (Int16Value)(short)columns.Columns.Count };
            for (var index = 0; index < columns.Columns.Count; index++)
            {
                var column = columns.Columns[index];
                var space = index + 1 < columns.Columns.Count ? columns.Columns[index + 1].Left - column.Right : 0;
                element.Append(new Column { Width = Twips(column.Right - column.Left).ToString(CultureInfo.InvariantCulture),
                    Space = Twips(Math.Max(0, space)).ToString(CultureInfo.InvariantCulture) });
            }
            section.Append(element);
        }
        return section;
    }

    /// <param name="left">Left edge of the area the blocks are written in (margin, column or cell text).</param>
    private static List<OpenXmlElement> Elements(IEnumerable<FlowBlock> blocks, double left, double right, State state)
    {
        var elements = new List<OpenXmlElement>();
        foreach (var block in blocks)
        {
            OpenXmlElement element = block switch
            {
                FlowParagraph paragraph => WriteParagraph(paragraph, left, right, state),
                FlowPicture picture => WritePicture(picture, left, right, state),
                FlowRule rule => WriteRule(rule, left, right),
                FlowTable table => WriteTable(table, left, state),
                _ => throw new ArgumentOutOfRangeException(nameof(blocks)),
            };
            // Word joins two tables that touch into one.
            if (element is Table && elements.LastOrDefault() is Table) elements.Add(Spacer());
            if (element is Table && state.KeepGaps) Gap(elements, block.SpaceBefore);
            if (block.Floating.Count > 0)
            {
                var holder = element as Paragraph;
                if (holder is null) elements.Add(holder = Spacer());
                var first = holder.ParagraphProperties;
                foreach (var picture in block.Floating)
                {
                    var run = new Run(new RunProperties(new FontSize { Val = "2" }), Floating(picture, block, state));
                    if (first is null) holder.PrependChild(run);
                    else first.InsertAfterSelf(run);
                }
            }
            elements.Add(element);
        }
        return elements;
    }

    private static Paragraph WriteParagraph(FlowParagraph paragraph, double left, double right, State state)
    {
        var properties = new ParagraphProperties();
        if (paragraph.HeadingLevel > 0)
            properties.Append(new ParagraphStyleId { Val = "Heading" + paragraph.HeadingLevel.ToString(CultureInfo.InvariantCulture) });
        if (paragraph.OverPages) properties.Append(new KeepNext { Val = false }, new KeepLines { Val = false }, new WidowControl { Val = false });
        if (paragraph.Item is not null)
            properties.Append(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = state.Lists[paragraph.Item] }));
        if (paragraph.Fill is { } fill)
            properties.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = fill });
        var tabs = new Tabs();
        // Word writes the marker of a list item and the tab behind it.
        var marked = paragraph.Item is null ? 0 : 1;
        var apart = marked == 1 && paragraph.Lines[0].Fragments[0].Count == 1;
        foreach (var fragment in paragraph.Lines[0].Fragments.Skip(apart ? 2 : 1))
        {
            var text = FlowLayout.Join(fragment);
            var end = Math.Abs(paragraph.ColumnRight - fragment[^1].Right) <= 2 || IsNumber(text);
            tabs.Append(new TabStop
            {
                Val = end ? TabStopValues.Right : TabStopValues.Left,
                Position = Math.Max(1, Twips((end ? fragment[^1].Right : fragment[0].X) - left)),
            });
        }
        if (tabs.HasChildren) properties.Append(tabs);
        properties.Append(new SpacingBetweenLines
        {
            Before = Twips(paragraph.SpaceBefore).ToString(CultureInfo.InvariantCulture), After = Twips(paragraph.SpaceAfter).ToString(CultureInfo.InvariantCulture),
            Line = ((int)Math.Round(240 * paragraph.LineSpacing * paragraph.Squeezed)).ToString(CultureInfo.InvariantCulture), LineRule = LineSpacingRuleValues.Auto,
        });
        double indentLeft, firstLine = 0, indentRight;
        if (paragraph.Alignment is FlowAlignment.Center or FlowAlignment.Right)
        {
            indentLeft = Math.Max(0, paragraph.ColumnLeft - left);
            indentRight = Math.Max(0, right - paragraph.ColumnRight);
        }
        else
        {
            indentLeft = Math.Max(0, paragraph.BodyLeft - left);
            firstLine = Math.Max(-indentLeft, paragraph.FirstLeft - paragraph.BodyLeft);
            // A single line may run to the edge (Word's letters can be a little wider); continued lines wrap where the PDF's did.
            indentRight = paragraph.Lines.Count > 1 ? Math.Max(0, right - paragraph.ColumnRight) : 0;
            if (paragraph.Tight)
                indentRight = paragraph.Lines.Count > 1
                    ? right - Math.Max(paragraph.ColumnRight, paragraph.Lines.Max(line => line.Right)) - 0.5
                    : Math.Min(0, right - paragraph.Lines[0].Right - Math.Max(1.5, 0.03 * (paragraph.Lines[0].Right - paragraph.Lines[0].Left)));
        }
        var indentation = new Indentation
        {
            Left = Twips(indentLeft).ToString(CultureInfo.InvariantCulture),
            Right = Twips(indentRight).ToString(CultureInfo.InvariantCulture),
        };
        if (firstLine >= 0.5) indentation.FirstLine = Twips(firstLine).ToString(CultureInfo.InvariantCulture);
        else if (firstLine <= -0.5) indentation.Hanging = Twips(-firstLine).ToString(CultureInfo.InvariantCulture);
        properties.Append(indentation);
        if (paragraph.Alignment != FlowAlignment.Left)
            properties.Append(new Justification
            {
                Val = paragraph.Alignment switch
                {
                    FlowAlignment.Center => JustificationValues.Center,
                    FlowAlignment.Right => JustificationValues.Right,
                    _ => JustificationValues.Both,
                },
            });
        // The paragraph mark has the size of the last word, so it does not make the last line taller.
        properties.Append(new ParagraphMarkRunProperties(Properties(paragraph.Lines[^1].Words.Last(), paragraph.Fill).ChildElements
            .Select(child => child.CloneNode(true))));

        var result = new Paragraph(properties);
        foreach (var name in paragraph.Bookmarks)
        {
            var id = state.NextId().ToString(CultureInfo.InvariantCulture);
            result.Append(new BookmarkStart { Id = id, Name = name }, new BookmarkEnd { Id = id });
        }
        var runs = new RunBuilder(result, paragraph.Fill, paragraph.Tight, state);
        for (var index = 0; index < paragraph.Lines.Count; index++)
        {
            var line = paragraph.Lines[index];
            runs.Line = line;
            var cut = index + 1 < paragraph.Lines.Count && paragraph.Cuts.Contains(index + 1) ? line.Words.Last() : null;
            if (index > 0)
            {
                var previous = paragraph.Lines[index - 1].Words.Last();
                // A hyphen at the end of a line stays and joins the next line; otherwise the line break was a space.
                if (!(previous.Text.Length > 1 && previous.Text[^1] is '-' or '‐' && char.IsLetter(previous.Text[^2])))
                    runs.Space(previous, line.Words.First());
            }
            for (var f = 0; f < line.Fragments.Count; f++)
            {
                var words = line.Fragments[f];
                if (f > 0 && !(apart && index == 0 && f == 1)) runs.Tab(words[0]);
                for (var w = 0; w < words.Count; w++)
                {
                    if (f == 0 && w == 0 && paragraph.PageStarts.Contains(index)) runs.PageStart();
                    if (marked == 1 && index == 0 && f == 0 && w == 0) continue;
                    if (w > 0 && !(marked == 1 && index == 0 && f == 0 && w == 1))
                    {
                        if (index == 0 && f == 0 && w == 1 && paragraph.Marker) runs.Tab(words[w]);
                        else if (words[w - 1].IsApart(words[w])) runs.Space(words[w - 1], words[w]);
                    }
                    if (state.Numbers?.GetValueOrDefault(words[w]) is { } number) runs.Number(number, words[w]);
                    else if (state.Notes?.GetValueOrDefault(words[w]) is { } note) runs.Note(note, words[w]);
                    else if (ReferenceEquals(state.Own, words[w])) runs.OwnMark(words[w]);
                    else if (ReferenceEquals(words[w], cut)) runs.Append(words[w].Text[..^1] + RunBuilder.SoftHyphen, words[w]);
                    else runs.Append(words[w].Text, words[w]);
                }
            }
        }
        runs.Flush();
        return result;
    }

    private static Paragraph WritePicture(FlowPicture picture, double left, double right, State state)
    {
        var scale = Math.Min(1, Math.Max(1, right - left) / picture.Width);
        var (width, height) = (picture.Width * scale, picture.Height * scale);
        var indent = Math.Clamp(picture.X - left, 0, Math.Max(0, right - left - width));
        var (id, graphic) = Graphic(picture.Png, width, height, state);
        var drawing = new Drawing(new DW.Inline(
            new DW.Extent { Cx = Emu(width), Cy = Emu(height) },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.DocProperties { Id = id, Name = $"Picture {id}" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            graphic)
        {
            DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U,
        });
        return new Paragraph(
            new ParagraphProperties(
                new SpacingBetweenLines { Before = Twips(picture.SpaceBefore).ToString(CultureInfo.InvariantCulture), After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto },
                new Indentation { Left = Twips(indent).ToString(CultureInfo.InvariantCulture), Right = "0" },
                new ParagraphMarkRunProperties(new FontSize { Val = "2" })),
            new Run(new RunProperties(new FontSize { Val = "2" }), drawing));
    }

    private static (uint Id, A.Graphic Graphic) Graphic(byte[] png, double width, double height, State state)
    {
        var part = state.Part switch
        {
            HeaderPart header => header.AddImagePart(ImagePartType.Png),
            FooterPart footer => footer.AddImagePart(ImagePartType.Png),
            _ => state.Main.AddImagePart(ImagePartType.Png),
        };
        using (var stream = new MemoryStream(png)) part.FeedData(stream);
        var id = state.NextId();
        return (id, new A.Graphic(new A.GraphicData(new PIC.Picture(
            new PIC.NonVisualPictureProperties(
                new PIC.NonVisualDrawingProperties { Id = 0U, Name = $"Picture {id}.png" },
                new PIC.NonVisualPictureDrawingProperties()),
            new PIC.BlipFill(new A.Blip { Embed = state.Part.GetIdOfPart(part) }, new A.Stretch(new A.FillRectangle())),
            new PIC.ShapeProperties(
                new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = Emu(width), Cy = Emu(height) }),
                new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
        { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" }));
    }

    /// <summary>A picture at its place on the page, held by the paragraph of <paramref name="block"/> and moving with it.</summary>
    private static Drawing Floating(FlowPicture picture, FlowBlock block, State state)
    {
        var (id, graphic) = Graphic(picture.Png, picture.Width, picture.Height, state);
        return new Drawing(new DW.Anchor(
            new DW.SimplePosition { X = 0, Y = 0 },
            new DW.HorizontalPosition(new DW.PositionOffset(Emu(picture.X).ToString(CultureInfo.InvariantCulture))) { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
            new DW.VerticalPosition(new DW.PositionOffset(Emu(picture.Y - block.TopEdge).ToString(CultureInfo.InvariantCulture))) { RelativeFrom = DW.VerticalRelativePositionValues.Paragraph },
            new DW.Extent { Cx = Emu(picture.Width), Cy = Emu(picture.Height) },
            new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
            new DW.WrapNone(),
            new DW.DocProperties { Id = id, Name = $"Picture {id}" },
            new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
            graphic)
        {
            DistanceFromTop = 0U, DistanceFromBottom = 0U, DistanceFromLeft = 0U, DistanceFromRight = 0U,
            SimplePos = false, RelativeHeight = id, BehindDoc = picture.Behind, Locked = false, LayoutInCell = true, AllowOverlap = true,
        });
    }

    private static Paragraph WriteRule(FlowRule rule, double left, double right) => new(new ParagraphProperties(
        new ParagraphBorders(new BottomBorder { Val = BorderValues.Single, Size = 4U, Space = 0U, Color = "000000" }),
        new SpacingBetweenLines { Before = Twips(rule.SpaceBefore).ToString(CultureInfo.InvariantCulture), After = "0", Line = "20", LineRule = LineSpacingRuleValues.Exact },
        new Indentation
        {
            Left = Twips(Math.Max(0, rule.Left - left)).ToString(CultureInfo.InvariantCulture),
            Right = Twips(Math.Max(0, right - rule.Right)).ToString(CultureInfo.InvariantCulture),
        },
        new ParagraphMarkRunProperties(new FontSize { Val = "2" })));

    private static Table WriteTable(FlowTable table, double left, State state)
    {
        var columns = table.Columns;
        var result = new Table(
            new TableProperties(
                new TableWidth { Type = TableWidthUnitValues.Dxa, Width = Twips(columns[^1] - columns[0]).ToString(CultureInfo.InvariantCulture) },
                new TableIndentation { Width = Twips(columns[0] - left), Type = TableWidthUnitValues.Dxa },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Nil }, new LeftBorder { Val = BorderValues.Nil },
                    new BottomBorder { Val = BorderValues.Nil }, new RightBorder { Val = BorderValues.Nil },
                    new InsideHorizontalBorder { Val = BorderValues.Nil }, new InsideVerticalBorder { Val = BorderValues.Nil }),
                new TableLayout { Type = TableLayoutValues.Fixed },
                new TableCellMarginDefault(
                    new TopMargin { Width = "0", Type = TableWidthUnitValues.Dxa },
                    new TableCellLeftMargin { Width = 0, Type = TableWidthValues.Dxa },
                    new BottomMargin { Width = "0", Type = TableWidthUnitValues.Dxa },
                    new TableCellRightMargin { Width = 0, Type = TableWidthValues.Dxa })),
            new TableGrid(Enumerable.Range(0, columns.Count - 1)
                .Select(index => new GridColumn { Width = Twips(columns[index + 1] - columns[index]).ToString(CultureInfo.InvariantCulture) })));
        for (var row = 0; row < table.Rows.Count - 1; row++)
        {
            // Word adds the line above a row to its height.
            var line = state.KeepGaps && table.Cells.Any(cell => cell.TopBorder && cell.Row == row || cell.BottomBorder && cell.Row + cell.RowSpan == row) ? 0.5 : 0;
            var element = new TableRow(new TableRowProperties(new TableRowHeight
            {
                Val = (UInt32Value)(uint)Math.Max(1, Twips(table.Rows[row + 1] - table.Rows[row] - line)), HeightType = HeightRuleValues.AtLeast,
            }));
            for (var column = 0; column < columns.Count - 1;)
            {
                var cell = table.Cells.First(candidate => candidate.Column == column &&
                    candidate.Row <= row && row < candidate.Row + candidate.RowSpan);
                element.Append(WriteCell(table, cell, row, state));
                column += cell.ColumnSpan;
            }
            result.Append(element);
        }
        return result;
    }

    private static TableCell WriteCell(FlowTable table, FlowCell cell, int row, State state)
    {
        double left = table.Columns[cell.Column], right = table.Columns[cell.Column + cell.ColumnSpan];
        bool first = row == cell.Row, last = row == cell.Row + cell.RowSpan - 1;
        var properties = new TableCellProperties(
            new TableCellWidth { Type = TableWidthUnitValues.Dxa, Width = Twips(right - left).ToString(CultureInfo.InvariantCulture) });
        if (cell.ColumnSpan > 1) properties.Append(new GridSpan { Val = cell.ColumnSpan });
        if (cell.RowSpan > 1) properties.Append(new VerticalMerge { Val = first ? MergedCellValues.Restart : MergedCellValues.Continue });
        properties.Append(new TableCellBorders(
            Border<TopBorder>(first && cell.TopBorder), Border<LeftBorder>(cell.LeftBorder),
            Border<BottomBorder>(last && cell.BottomBorder), Border<RightBorder>(cell.RightBorder)));
        if (cell.Fill is { } fill) properties.Append(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = fill });
        properties.Append(new TableCellMargin(
            new LeftMargin { Width = Twips(cell.Padding).ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa },
            new RightMargin { Width = Twips(cell.RightPadding).ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Dxa }));
        properties.Append(new TableCellVerticalAlignment
        {
            Val = cell.VerticalAlignment switch
            {
                FlowVerticalAlignment.Center => TableVerticalAlignmentValues.Center,
                FlowVerticalAlignment.Bottom => TableVerticalAlignmentValues.Bottom,
                _ => TableVerticalAlignmentValues.Top,
            },
        });
        var result = new TableCell(properties);
        var content = first ? Elements(cell.Content, left + cell.Padding, right - cell.RightPadding, state) : [];
        if (content.Count == 0 || content[^1] is Table) content.Add(Spacer());
        result.Append(content);
        return result;

        static T Border<T>(bool drawn) where T : BorderType, new() => drawn
            ? new T { Val = BorderValues.Single, Size = 4U, Space = 0U, Color = "000000" }
            : new T { Val = BorderValues.Nil };
    }

    /// <summary>Space below the last element; a table can hold none itself, so a spacer takes it.</summary>
    private static void Gap(List<OpenXmlElement> elements, double points)
    {
        if (points < 0.5) return;
        if (elements.LastOrDefault() is Paragraph { ParagraphProperties.SpacingBetweenLines: { } spacing } && spacing.Line?.Value != "20")
        {
            spacing.After = Twips(points).ToString(CultureInfo.InvariantCulture);
            return;
        }
        if (elements.LastOrDefault() is not Paragraph { ParagraphProperties.SpacingBetweenLines: { } own }) elements.Add(Spacer(points));
        else own.Line = Twips(points).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>An empty paragraph of one point, where Word needs a paragraph and the PDF has nothing.</summary>
    private static Paragraph Spacer(double height = 1) => new(new ParagraphProperties(
        new SpacingBetweenLines { Before = "0", After = "0", Line = Math.Max(1, Twips(height)).ToString(CultureInfo.InvariantCulture), LineRule = LineSpacingRuleValues.Exact },
        new ParagraphMarkRunProperties(new FontSize { Val = "2" })));

    /// <param name="fits">Word rounds a font size to half a point: make the letters as much narrower or wider, so that the text
    /// keeps its width.</param>
    /// <param name="raise">Points the word stands above the line.</param>
    private static RunProperties Properties(FlowWord word, string? fill, bool fits = false, double raise = 0)
    {
        var properties = new RunProperties(new RunFonts { Ascii = word.FontFamily, HighAnsi = word.FontFamily, ComplexScript = word.FontFamily });
        if (word.Bold) properties.Append(new Bold());
        if (word.Italic) properties.Append(new Italic());
        properties.Append(new Color { Val = Readable(word.ColorHex, fill) });
        var halves = Math.Max(2, (int)Math.Round(word.FontSize * 2));
        var scale = (int)Math.Round(200 * word.FontSize / halves);
        if (fits && scale != 100) properties.Append(new CharacterScale { Val = scale });
        var size = halves.ToString(CultureInfo.InvariantCulture);
        if (Math.Abs(raise) >= 0.5) properties.Append(new Position { Val = ((int)Math.Round(raise * 2)).ToString(CultureInfo.InvariantCulture) });
        properties.Append(new FontSize { Val = size }, new FontSizeComplexScript { Val = size });
        if (word.Underline) properties.Append(new Underline { Val = UnderlineValues.Single });
        return properties;
    }

    /// <summary>Light text stood on a dark area of the PDF; without a fill behind it (a photo stays a picture of its
    /// own), it would vanish on the white page, so it becomes black.</summary>
    private static string Readable(string color, string? fill)
    {
        if (fill is not null || color.Length != 6 ||
            !int.TryParse(color, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return color;
        var luminance = (0.299 * (rgb >> 16 & 255) + 0.587 * (rgb >> 8 & 255) + 0.114 * (rgb & 255)) / 255;
        return luminance > 0.85 ? "000000" : color;
    }

    private static bool IsNumber(string text) =>
        text.Any(char.IsDigit) && text.Count(char.IsLetter) <= 3 && text.All(c => char.IsLetterOrDigit(c) || " .,%+-()/$€£¥".Contains(c));

    /// <summary>Runs of words that share their look.</summary>
    private sealed class RunBuilder(Paragraph paragraph, string? fill, bool fits, State state)
    {
        public const char SoftHyphen = '\u00AD';

        /// <summary>The line the words come from.</summary>
        public FlowLine Line { get; set; } = null!;

        private double _raise;
        private bool _pageStart;
        private Hyperlink? _link;
        private FlowWord? _linked;

        private RunProperties Look(FlowWord style, double raise) => Properties(style, fill, fits, raise);

        /// <summary>Where runs with the link of <paramref name="style"/> go: the paragraph, or a link in it.</summary>
        private OpenXmlElement Holder(FlowWord style)
        {
            if (style.Uri is null && style.Place is null || state.Part is not MainDocumentPart main) return paragraph;
            if (_link is not null && ReferenceEquals(paragraph.LastChild, _link) && _linked!.Uri == style.Uri && _linked.Place == style.Place) return _link;
            _link = style.Uri is { } uri
                ? new Hyperlink { Id = main.AddHyperlinkRelationship(new Uri(uri), true).Id }
                : new Hyperlink { Anchor = FlowDocument.Bookmark(style.Place!.Value) };
            _linked = style;
            paragraph.Append(_link);
            return _link;
        }

        /// <summary>The next word started a new page of the PDF.</summary>
        public void PageStart()
        {
            Flush();
            _pageStart = true;
        }

        /// <summary>A space looks like the word before it, but a link or an underline does not end in one.</summary>
        public void Space(FlowWord before, FlowWord after) =>
            Append(" ", before.Underline && !after.Underline || before.Uri != after.Uri && before.Uri is not null || before.Place != after.Place && before.Place is not null ? after : before);

        public void Note(FlowNote note, FlowWord style)
        {
            Flush();
            var id = state.NoteIds[note];
            paragraph.Append(state.CountedNotes
                ? new Run(Look(style, Line.Raise(style)), new FootnoteReference { Id = id })
                : new Run(Look(style, Line.Raise(style)), new FootnoteReference { Id = id, CustomMarkFollows = true }, new DocumentFormat.OpenXml.Wordprocessing.Text(style.Text)));
        }

        /// <summary>The number in front of a footnote.</summary>
        public void OwnMark(FlowWord style)
        {
            Flush();
            paragraph.Append(new Run(Look(style, Line.Raise(style)), state.CountedNotes
                ? new FootnoteReferenceMark() : new DocumentFormat.OpenXml.Wordprocessing.Text(style.Text)));
        }

        private readonly StringBuilder _text = new();
        private FlowWord? _style;

        public void Append(string text, FlowWord style)
        {
            // A space has no place of its own.
            var raise = string.IsNullOrWhiteSpace(text) && _style is not null ? _raise : Line.Words.Contains(style) ? Line.Raise(style) : 0;
            if (_style is not null && (!SameLook(_style, style) || Math.Abs(raise - _raise) >= 0.5)) Flush();
            if (_style is null) (_style, _raise) = (style, raise);
            _text.Append(text);
        }

        public void Tab(FlowWord style)
        {
            Flush();
            paragraph.Append(new Run(Properties(style, fill, fits), new TabChar()));
        }

        /// <summary>A page number that Word keeps up to date.</summary>
        public void Number(FlowPageNumber number, FlowWord style)
        {
            if (number.Before.Length > 0) Append(number.Before, style);
            Flush();
            if (number.Number > 0) Field("PAGE", style.Text.Trim(), style);
            if (number.Between.Length > 0) Append(number.Between, style);
            Flush();
            if (number.Total) Field("NUMPAGES", style.Text.Trim(), style);
            if (number.After.Length > 0) Append(number.After, style);
        }

        private void Field(string name, string shown, FlowWord style) => paragraph.Append(
            new SimpleField(new Run(Properties(style, fill, fits), new DocumentFormat.OpenXml.Wordprocessing.Text(shown))) { Instruction = $" {name} " });

        public void Flush()
        {
            if (_style is null || _text.Length == 0)
            {
                _style = null;
                return;
            }
            var run = new Run(Look(_style, _raise));
            if (_pageStart) run.Append(new LastRenderedPageBreak());
            _pageStart = false;
            var parts = _text.ToString().Split(SoftHyphen);
            for (var index = 0; index < parts.Length; index++)
            {
                if (index > 0) run.Append(new SoftHyphen());
                if (parts[index].Length > 0) run.Append(new DocumentFormat.OpenXml.Wordprocessing.Text(parts[index]) { Space = SpaceProcessingModeValues.Preserve });
            }
            Holder(_style).Append(run);
            _text.Clear();
            _style = null;
        }

        private static bool SameLook(FlowWord a, FlowWord b) =>
            a.FontFamily == b.FontFamily && Math.Abs(a.FontSize - b.FontSize) < 0.25 && a.Bold == b.Bold && a.Italic == b.Italic &&
            string.Equals(a.ColorHex, b.ColorHex, StringComparison.OrdinalIgnoreCase) && a.Underline == b.Underline && a.Uri == b.Uri && a.Place == b.Place;
    }

    private sealed class State(MainDocumentPart main)
    {
        private uint _id;

        public bool KeepGaps { get; set; }

        public MainDocumentPart Main { get; } = main;

        /// <summary>The part that is written: the body, a header or a footer.</summary>
        public OpenXmlPart Part { get; set; } = main;

        /// <summary>Numbers of the lists in the numbering part.</summary>
        public Dictionary<FlowList, int> Lists { get; } = new(ReferenceEqualityComparer.Instance);

        public IReadOnlyDictionary<FlowWord, FlowNote>? Notes { get; set; }

        public Dictionary<FlowNote, int> NoteIds { get; } = [];

        /// <summary>The footnotes count on from 1 through the document, so Word can number them.</summary>
        public bool CountedNotes { get; set; }

        /// <summary>The number in front of the footnote that is written.</summary>
        public FlowWord? Own { get; set; }

        /// <summary>The words that are page numbers in the header or footer that is written.</summary>
        public IReadOnlyDictionary<FlowWord, FlowPageNumber>? Numbers { get; set; }

        public uint NextId() => ++_id;
    }

    /// <summary>Normal in the most used font and size; Heading 1–3 add only the outline level (runs keep their look).</summary>
    private static string Styles(IReadOnlyList<FlowPage> pages)
    {
        var words = pages.SelectMany(page => Words(page.Blocks)).ToList();
        var font = words.GroupBy(word => word.FontFamily, StringComparer.Ordinal)
            .OrderByDescending(group => group.Sum(word => word.Text.Length)).Select(group => group.Key).FirstOrDefault() ?? "Arial";
        var size = words.GroupBy(word => (int)Math.Round(word.FontSize * 2))
            .OrderByDescending(group => group.Sum(word => word.Text.Length)).Select(group => group.Key).FirstOrDefault(22);
        font = SecurityElement.Escape(font);
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
              <w:docDefaults>
                <w:rPrDefault><w:rPr><w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:cs="{font}"/><w:sz w:val="{size}"/><w:szCs w:val="{size}"/></w:rPr></w:rPrDefault>
                <w:pPrDefault><w:pPr><w:spacing w:after="0" w:line="240" w:lineRule="auto"/></w:pPr></w:pPrDefault>
              </w:docDefaults>
              <w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:qFormat/></w:style>
            """);
        for (var level = 1; level <= 3; level++)
            builder.Append(CultureInfo.InvariantCulture, $"""
                  <w:style w:type="paragraph" w:styleId="Heading{level}"><w:name w:val="heading {level}"/><w:basedOn w:val="Normal"/><w:next w:val="Normal"/><w:uiPriority w:val="9"/><w:qFormat/><w:pPr><w:keepNext/><w:keepLines/><w:outlineLvl w:val="{level - 1}"/></w:pPr></w:style>
                """);
        builder.Append("""
              <w:style w:type="character" w:default="1" w:styleId="DefaultParagraphFont"><w:name w:val="Default Paragraph Font"/><w:uiPriority w:val="1"/><w:semiHidden/></w:style>
              <w:style w:type="table" w:default="1" w:styleId="TableNormal"><w:name w:val="Normal Table"/><w:uiPriority w:val="99"/><w:semiHidden/><w:tblPr><w:tblInd w:w="0" w:type="dxa"/><w:tblCellMar><w:top w:w="0" w:type="dxa"/><w:left w:w="0" w:type="dxa"/><w:bottom w:w="0" w:type="dxa"/><w:right w:w="0" w:type="dxa"/></w:tblCellMar></w:tblPr></w:style>
            </w:styles>
            """);
        return builder.ToString();

        static IEnumerable<FlowWord> Words(IEnumerable<FlowBlock> blocks) => blocks.SelectMany(block => block switch
        {
            FlowParagraph paragraph => paragraph.Lines.SelectMany(line => line.Words),
            FlowColumns columns => columns.Columns.SelectMany(column => Words(column.Blocks)),
            FlowTable table => table.Cells.SelectMany(cell => Words(cell.Content)),
            _ => [],
        });
    }

    /// <summary>Word 2013 and later layout (a table's indent is to its border, not to its text).</summary>
    private const string Settings = """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <w:settings xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
          <w:defaultTabStop w:val="720"/>
          <w:compat><w:compatSetting w:name="compatibilityMode" w:uri="http://schemas.microsoft.com/office/word" w:val="15"/></w:compat>
        </w:settings>
        """;

    private static void Feed(OpenXmlPart part, string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        part.FeedData(stream);
    }

    private static int Twips(double points) => (int)Math.Round(points * 20);

    private static long Emu(double points) => (long)Math.Round(points * 12_700);
}
