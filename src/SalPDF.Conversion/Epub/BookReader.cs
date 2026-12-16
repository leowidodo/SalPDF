// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Security.Cryptography;
using SalPDF.Conversion.Exact.Excel;
using SalPDF.Conversion.Exact.Flow;
using SalPDF.Conversion.Exact.Support;
using SalPDF.Engine;

namespace SalPDF.Conversion.Epub;

/// <summary>
/// Reads analysed pages as blocks of a book: the paragraphs, tables and pictures of <see cref="FlowLayout"/> in reading
/// order. The words come from the PDF engine (it knows the style of each letter, its baseline and the reading order of
/// right-to-left text); formulas set on their own line and tables too intricate for an e-book become pictures. Pictures
/// go to <paramref name="folder"/> at once, so a long book does not stay in memory.
/// </summary>
internal sealed class BookReader(IPdfDocument document, string folder, bool pictures)
{
    /// <summary>Photos are stored as JPEG at this quality when that is clearly smaller than PNG.</summary>
    private const int PhotoQuality = 88;

    private const int WorthwhilePng = 48 * 1024;

    /// <summary>A grid with fewer words than this can be a drawing with labels; with more it is a table or a form.</summary>
    private const int DrawingWords = 20;

    public BookPage Read(ExcelPageLayout layout, int index, IReadOnlyList<BookLink> links)
    {
        ArgumentNullException.ThrowIfNull(layout);
        var written = layout.Recognized ? null : document.ExtractText(index);
        // A wide table turned to fit the page, with nearly all its text: only the page as it looks shows it.
        if (Pictures && written is not null && TurnedText(written) is { } turned)
        {
            var picture = new BookPicture(Store(Cut(layout.Rendered, 0, 0, 1, 1)), 1) { Text = turned, Page = index, Top = 0, Bottom = layout.Height };
            return new BookPage(index, layout.Width, layout.Height, [picture], false, false);
        }
        var words = written is null ? layout.Text : Words(written);
        if (words.Count == 0) words = layout.Text;
        // Parts of tall brackets and the like: the page shows them, the text has no letter for them.
        _unreadable = [.. words.Where(word => word.Text.All(c => c == '\uFFFD'))];
        if (_unreadable.Count > 0) words = [.. words.Where(word => !word.Text.All(c => c == '\uFFFD'))];
        words = ContentsRows.Strip(words, layout.Width, layout.Height, out _contentsRows);
        var mirrored = IsRightToLeft(words);
        _captions.Clear();
        var rulings = layout.Rulings;
        List<ExcelImage> images;
        if (layout.Scan || layout.Recognized)
            // What OCR left over of a scan (specks, letters it did not read) is not a picture.
            images = [.. layout.Images.Where(image => image.Width * layout.Width >= 48 && image.Height * layout.Height >= 48)];
        else
        {
            var size = document.GetPageSize(index);
            var photos = document.ExtractImages(index).Select(image => (image.Bounds.X / size.Width, image.Bounds.Y / size.Height,
                image.Bounds.Width / size.Width, image.Bounds.Height / size.Height)).ToList();
            images = [];
            foreach (var figure in BookFigures.Find(layout, words, photos))
            {
                var drawn = figure.Words.ToHashSet<ExcelText>(ReferenceEqualityComparer.Instance);
                // Text that stays text is not in the picture too.
                var covers = words.Any(word => !drawn.Contains(word) && Covers(figure, word));
                var png = covers && layout.Images.FirstOrDefault(image => Math.Abs(image.X - figure.X) < 0.02 && Math.Abs(image.Y - figure.Y) < 0.02 &&
                    Math.Abs(image.Width - figure.Width) < 0.03 && Math.Abs(image.Height - figure.Height) < 0.03) is { } without
                    ? without.PngBytes : Cut(layout.Rendered, figure.X, figure.Y, figure.X + figure.Width, figure.Y + figure.Height);
                images.Add(new ExcelImage(png, figure.X, figure.Y, figure.Width, figure.Height));
                if (drawn.Count > 0) _captions[png] = string.Join(' ', figure.Words.OrderBy(word => Math.Round(word.Y * 200)).ThenBy(word => word.X).Select(word => word.Text));
                words = [.. words.Where(word => !drawn.Contains(word))];
                rulings = [.. rulings.Where(rule => !(rule.Horizontal
                    ? Within(rule.Coordinate, figure.Y, figure.Height) && Within((rule.Start + rule.End) / 2, figure.X, figure.Width)
                    : Within(rule.Coordinate, figure.X, figure.Width) && Within((rule.Start + rule.End) / 2, figure.Y, figure.Height)))];
            }
        }
        // A scan that was not read: the page itself.
        if (layout.Scan && words.Count == 0 && images.Count == 0) images = [new ExcelImage(Cut(layout.Rendered, 0, 0, 1, 1), 0, 0, 1, 1)];
        if (!Pictures) images = [];
        var prepared = layout with { Text = words, Images = images, Rulings = rulings };
        if (mirrored)
            prepared = prepared with
            {
                Text = [.. words.Select(word => word with { X = 1 - word.X - word.Width })],
                Images = [.. images.Select(image => image with { X = 1 - image.X - image.Width })],
                Rulings = [.. prepared.Rulings.Select(rule => rule.Horizontal
                    ? rule with { Start = 1 - rule.End, End = 1 - rule.Start }
                    : rule with { Coordinate = 1 - rule.Coordinate })],
            };
        var flow = FlowLayout.Build(prepared, book: true);
        var page = new Page(this, layout, index, mirrored, links, Math.Max(1, flow.Right - flow.Left));
        return new BookPage(index, layout.Width, layout.Height, page.Blocks(flow.Blocks), layout.Recognized, layout.Scan);
    }

    private static bool Within(double value, double start, double length) => value > start - 0.003 && value < start + length + 0.003;

    private static bool Covers(BookFigure figure, ExcelText word) =>
        Within(word.X + word.Width / 2, figure.X, figure.Width) && Within(word.Y + word.Height / 2, figure.Y, figure.Height);

    private IReadOnlyList<ExcelText> _unreadable = [];
    private IReadOnlyList<double> _contentsRows = [];

    /// <summary>The words drawn in the pictures of the page being read, by picture.</summary>
    private readonly Dictionary<byte[], string> _captions = new(ReferenceEqualityComparer.Instance);

    /// <summary>A part of the rendered page, given as fractions of it, as PNG.</summary>
    private static byte[] Cut(RenderedPage rendered, double left, double top, double right, double bottom)
    {
        int x0 = Math.Clamp((int)Math.Floor(left * rendered.Width), 0, rendered.Width - 1);
        int y0 = Math.Clamp((int)Math.Floor(top * rendered.Height), 0, rendered.Height - 1);
        int x1 = Math.Clamp((int)Math.Ceiling(right * rendered.Width), x0 + 1, rendered.Width);
        int y1 = Math.Clamp((int)Math.Ceiling(bottom * rendered.Height), y0 + 1, rendered.Height);
        var pixels = new byte[(x1 - x0) * (y1 - y0) * 4];
        for (var row = 0; row < y1 - y0; row++)
            Buffer.BlockCopy(rendered.Pixels, (y0 + row) * rendered.Stride + x0 * 4, pixels, row * (x1 - x0) * 4, (x1 - x0) * 4);
        return PngEncoder.EncodeOpaque(new RenderedPage(pixels, x1 - x0, y1 - y0, (x1 - x0) * 4), 0);
    }

    /// <summary>Keeps a picture, as PNG or (a photo) JPEG; the same picture twice is one file.</summary>
    public string Store(byte[] png)
    {
        var (data, extension) = (png, ".png");
        if (png.Length > WorthwhilePng)
        {
            var jpeg = document.EncodeJpeg(document.DecodeImage(png), PhotoQuality);
            if (jpeg.Length < png.Length * 0.6) (data, extension) = (jpeg, ".jpg");
        }
        var path = Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(data))[..20] + extension);
        if (!File.Exists(path)) File.WriteAllBytes(path, data);
        return path;
    }

    // ---- Words ---------------------------------------------------------------------------------------------------------

    /// <summary>The words of a page as fractions of it. A word ends at a space, where the letters move off the line
    /// (a footnote number), change size or style, and after every Chinese or Japanese character.</summary>
    internal static List<ExcelText> Words(StructuredTextPage page)
    {
        var words = new List<ExcelText>();
        var (width, height) = (page.PageSize.Width, page.PageSize.Height);
        var letters = new List<TextChar>();
        foreach (var line in page.Blocks.SelectMany(block => block.Lines))
        {
            if (IsTurned(line)) continue;
            foreach (var letter in line.Chars)
            {
                // Marks that are never seen (zero-width space, joiners of another script, byte order mark).
                if (letter.Text.All(c => c is '\u200B' or '\u2060' or '\uFEFF' or '\u00AD' && letter.Bounds.Width < 0.1)) continue;
                if (string.IsNullOrWhiteSpace(letter.Text) || letter.Text.All(char.IsControl))
                {
                    Flush();
                    continue;
                }
                if (letters.Count > 0)
                {
                    var last = letters[^1];
                    if (Math.Abs(last.FontSize - letter.FontSize) > 0.1 * last.FontSize || last.Style != letter.Style && BoldItalic(last) != BoldItalic(letter) ||
                        Math.Abs(last.Baseline - letter.Baseline) > 0.12 * last.FontSize ||
                        BookText.IsIdeograph(last.Text[^1]) || BookText.IsIdeograph(letter.Text[0]))
                        Flush();
                }
                letters.Add(letter);
            }
            Flush();
        }
        return words;

        static TextStyle BoldItalic(TextChar letter) => letter.Style & (TextStyle.Bold | TextStyle.Italic);

        void Flush()
        {
            if (letters.Count == 0) return;
            var first = letters[0];
            double left = letters.Min(letter => letter.Bounds.X), right = letters.Max(letter => letter.Bounds.Right);
            // A box around the letters as drawn, whatever the font says about its height: its middle is that of the capitals.
            var baseline = double.IsNaN(first.Baseline) ? first.Bounds.Bottom - 0.22 * first.FontSize : first.Baseline;
            var text = string.Concat(letters.Select(letter => letter.Text));
            var font = first.FontName.IndexOf('+', StringComparison.Ordinal) is > 0 and var plus ? first.FontName[(plus + 1)..] : first.FontName;
            words.Add(new ExcelText(text, left / width, (baseline - 0.7 * first.FontSize) / height,
                Math.Max(0.1, right - left) / width, 0.9 * first.FontSize / height, font, first.FontSize,
                first.Style.HasFlag(TextStyle.Bold), first.Style.HasFlag(TextStyle.Italic),
                $"{first.Color.R:X2}{first.Color.G:X2}{first.Color.B:X2}"));
            letters.Clear();
        }
    }

    /// <summary>Text that does not run along the page (a stamp in the margin, a slanted watermark) is not part of the book.</summary>
    private static bool IsTurned(TextLine line)
    {
        var letters = line.Chars.Where(letter => !string.IsNullOrWhiteSpace(letter.Text) && !double.IsNaN(letter.Baseline)).ToList();
        if (letters.Count < 4) return false;
        var moved = letters.Skip(1).Zip(letters, (a, b) => Math.Abs(a.Baseline - b.Baseline) > 0.2 * a.FontSize).Count(step => step);
        return moved > 0.6 * (letters.Count - 1);
    }

    /// <summary>The text of a page when most of it is turned, or null.</summary>
    private static string? TurnedText(StructuredTextPage page)
    {
        var lines = page.Blocks.SelectMany(block => block.Lines).ToList();
        var turned = lines.Where(IsTurned).ToList();
        int Letters(IEnumerable<TextLine> of) => of.Sum(line => line.Chars.Count(letter => !string.IsNullOrWhiteSpace(letter.Text)));
        return Letters(turned) is >= 60 and var count && count > 0.7 * Letters(lines)
            ? string.Join(' ', turned.Select(line => string.Concat(line.Chars.Select(letter => letter.Text)).Trim())) : null;
    }

    private static bool IsRightToLeft(IEnumerable<ExcelText> words)
    {
        int right = 0, left = 0;
        foreach (var letter in words.SelectMany(word => word.Text).Where(char.IsLetter))
            if (BookText.IsRightToLeft(letter)) right++;
            else left++;
        return right > left;
    }

    // ---- Blocks --------------------------------------------------------------------------------------------------------

    private sealed class Page(BookReader owner, ExcelPageLayout layout, int index, bool mirrored, IReadOnlyList<BookLink> links, double textWidth)
    {
        public List<BookBlock> Blocks(IReadOnlyList<FlowBlock> blocks)
        {
            var result = new List<BookBlock>();
            for (var i = 0; i < blocks.Count; i++)
            {
                if (owner.Pictures && Formula(blocks, i) is { } count and > 0)
                {
                    var parts = blocks.Skip(i).Take(count).Where(block => block is not FlowRule).Cast<FlowParagraph>().SelectMany(p => p.Lines).ToList();
                    const double pad = 3;
                    double left = parts.Min(line => line.Left) - pad, top = parts.Min(line => line.Top) - pad - 2;
                    double right = parts.Max(line => line.Right) + pad, bottom = parts.Max(line => line.Bottom) + pad + 2;
                    foreach (var piece in owner._unreadable)
                    {
                        double x = piece.X * layout.Width, y = piece.Y * layout.Height, w = piece.Width * layout.Width, h = piece.Height * layout.Height;
                        if (x > right + 8 || x + w < left - 8 || y > bottom || y + h < top) continue;
                        (left, top, right, bottom) = (Math.Min(left, x - 1), Math.Min(top, y - 1), Math.Max(right, x + w + 1), Math.Max(bottom, y + h + 1));
                    }
                    result.Add(Crop(left, top, right, bottom,
                        string.Join(' ', parts.SelectMany(line => line.Words).Select(word => word.Text))));
                    i += count - 1;
                    continue;
                }
                switch (blocks[i])
                {
                    case FlowParagraph paragraph when layout.Recognized && !paragraph.Text.Any(char.IsLetterOrDigit):
                        break; // specks of a scan
                    case FlowParagraph paragraph:
                        result.Add(Paragraph(paragraph));
                        break;
                    case FlowPicture picture:
                        result.Add(Place(new BookPicture(owner.Store(picture.Png), Share(picture.Width)) { Text = owner._captions.GetValueOrDefault(picture.Png, "") }, picture.Y, picture.Y + picture.Height));
                        break;
                    case FlowRule rule:
                        result.Add(Place(new BookRule(), rule.TopEdge, rule.BottomEdge));
                        break;
                    case FlowTable table:
                        if (Table(table) is { } made) result.Add(made);
                        break;
                    case FlowColumns columns:
                        foreach (var column in columns.Columns) result.AddRange(Blocks(column.Blocks));
                        break;
                }
            }
            return result;
        }

        private T Place<T>(T block, double top, double bottom) where T : BookBlock
        {
            block.Page = index;
            block.Top = top;
            block.Bottom = bottom;
            return block;
        }

        private double Share(double width) => Math.Clamp(width / textWidth, 0.02, 1);

        private BookParagraph Paragraph(FlowParagraph source)
        {
            var lines = source.Lines.Select(line => new BookLine(index, [.. line.Fragments.Select(fragment => fragment.Select(word => Word(word, line)).ToList())], line)
            {
                EndsEntry = owner._contentsRows.Any(row => Math.Abs(row - line.Middle) < 0.45 * line.FontSize),
            }).ToList();
            return Place(new BookParagraph(lines)
            {
                Alignment = source.Alignment, ColumnLeft = source.ColumnLeft, ColumnRight = source.ColumnRight,
                FirstLeft = source.FirstLeft, BodyLeft = source.BodyLeft, SpaceBefore = source.SpaceBefore,
            }, source.Lines[0].Top, source.Lines[^1].Bottom);
        }

        private BookWord Word(FlowWord word, FlowLine line)
        {
            var result = new BookWord(word);
            // The size and place OCR gives a word is not exact enough to tell a raised one.
            if (!layout.Recognized && word.FontSize <= 0.82 * line.FontSize)
            {
                // Our boxes end 0.2 em below the baseline.
                var rise = line.Middle + 0.25 * line.FontSize - (word.Bottom - 0.2 * word.FontSize);
                if (rise > 0.12 * line.FontSize) result.Script = 1;
                else if (rise < -0.08 * line.FontSize) result.Script = -1;
            }
            if (links.Count == 0) return result;
            var x = (word.X + word.Width / 2) / layout.Width;
            if (mirrored) x = 1 - x;
            var y = word.Middle / layout.Height;
            var link = links.FirstOrDefault(link => x >= link.X && x <= link.X + link.Width && y >= link.Y && y <= link.Y + link.Height);
            result.Uri = link?.Uri;
            result.Place = link?.Place;
            return result;
        }

        private BookBlock? Table(FlowTable table)
        {
            double left = table.Columns[0], right = table.Columns[^1], top = table.Rows[0], bottom = table.Rows[^1];
            int rows = table.Rows.Count - 1, columns = table.Columns.Count - 1;
            if (table.Cells.Count == 1)
                return Place(new BookBox(Blocks(table.Cells[0].Content)), top, bottom);
            var written = table.Cells.Count(cell => cell.Content.Any(block => block is FlowParagraph));
            var merged = table.Cells.Count(cell => cell.RowSpan > 1 || cell.ColumnSpan > 1);
            var intricate = written < 0.25 * table.Cells.Count && table.Cells.Count > 4 || columns > 12 ||
                            columns > 4 && merged > 0.45 * table.Cells.Count;
            if (written == 0 || intricate)
            {
                // A drawing made of lines reads only as a picture. What is written in a form must stay text.
                var text = Written(table);
                if (owner.Pictures && (written == 0 || bottom - top > 60 && text.Split(' ').Length < DrawingWords)) return Crop(left - 1, top - 1, right + 1, bottom + 1, text);
                return written == 0 ? null : Place(Tightened(table), top, bottom);
            }
            var header = table.Cells.Where(cell => cell.Row == 0).ToList();
            var isHeader = rows > 1 && columns > 1 && header.All(cell => cell.RowSpan == 1) &&
                           header.SelectMany(cell => cell.Content).OfType<FlowParagraph>().ToList() is { Count: > 0 } titles && titles.All(title => title.Bold);
            return Place(new BookTable(rows, columns, [.. table.Cells.Select(cell => new BookCell(cell.Row, cell.Column, cell.RowSpan, cell.ColumnSpan,
                Blocks(cell.Content), isHeader && cell.Row == 0))], true), top, bottom);
        }

        /// <summary>The written cells of an intricate grid in as few rows and columns as they need: one begins only where a
        /// written cell does.</summary>
        private BookBlock Tightened(FlowTable table)
        {
            var cells = table.Cells.Where(cell => cell.Content.Count > 0).ToList();
            var rowStarts = cells.Select(cell => cell.Row).Distinct().Order().ToList();
            var columnStarts = cells.Select(cell => cell.Column).Distinct().Order().ToList();
            if (columnStarts.Count == 1) return new BookBox([.. cells.OrderBy(cell => cell.Row).SelectMany(cell => Blocks(cell.Content))]);
            var taken = new bool[rowStarts.Count, columnStarts.Count];
            var made = new List<BookCell>();
            foreach (var cell in cells)
            {
                int row = rowStarts.IndexOf(cell.Row), column = columnStarts.IndexOf(cell.Column);
                var rows = rowStarts.Count(start => start >= cell.Row && start < cell.Row + cell.RowSpan);
                var columns = columnStarts.Count(start => start >= cell.Column && start < cell.Column + cell.ColumnSpan);
                for (var r = row; r < row + rows; r++)
                    for (var c = column; c < column + columns; c++) taken[r, c] = true;
                made.Add(new BookCell(row, column, rows, columns, Blocks(cell.Content), false));
            }
            for (var r = 0; r < rowStarts.Count; r++)
                for (var c = 0; c < columnStarts.Count; c++)
                    if (!taken[r, c]) made.Add(new BookCell(r, c, 1, 1, [], false));
            return new BookTable(rowStarts.Count, columnStarts.Count, made, true);
        }

        private static string Written(FlowTable table) => string.Join(' ', table.Cells.SelectMany(cell => cell.Content).OfType<FlowParagraph>()
            .SelectMany(paragraph => paragraph.Lines).SelectMany(line => line.Words).Select(word => word.Text));

        /// <summary>The part of the page as it looks, in points; on a mirrored page X is from the right.</summary>
        private BookPicture Crop(double left, double top, double right, double bottom, string text)
        {
            if (mirrored) (left, right) = (layout.Width - right, layout.Width - left);
            var png = Cut(layout.Rendered, left / layout.Width, top / layout.Height, right / layout.Width, bottom / layout.Height);
            return Place(new BookPicture(owner.Store(png), Share(right - left)) { Text = text }, top, bottom);
        }

        // ---- Formulas ------------------------------------------------------------------------------------------------

        /// <summary>How many blocks from <paramref name="start"/> are one displayed formula (0: none): short lines mostly in
        /// a mathematical font, with the fraction bars between them. A formula on one line without tall signs stays text, which
        /// can show raised and lowered letters.</summary>
        private int Formula(IReadOnlyList<FlowBlock> blocks, int start)
        {
            if (blocks[start] is not FlowParagraph first || !IsFormula(first)) return 0;
            var end = start + 1;
            var bottom = first.Lines[^1].Bottom;
            for (var i = start + 1; i < blocks.Count; i++)
            {
                if (blocks[i] is FlowRule) continue;
                if (blocks[i] is not FlowParagraph next || !IsFormula(next) || next.Lines[0].Top - bottom > 1.2 * first.FontSize) break;
                bottom = Math.Max(bottom, next.Lines[^1].Bottom);
                end = i + 1;
            }
            // Its number, at the edge of the same line.
            if (end < blocks.Count && blocks[end] is FlowParagraph { Lines.Count: 1 } number && number.Lines[0].Top < bottom &&
                number.Text.Trim() is ['(', .. { Length: <= 8 } inner, ')'] && inner.Any(char.IsDigit)) end++;
            var parts = blocks.Skip(start).Take(end - start).OfType<FlowParagraph>().ToList();
            if (parts.Sum(part => part.Text.Count(char.IsLetterOrDigit)) < 3) return 0;
            var simple = parts.Sum(part => part.Lines.Count) == 1 && !owner._unreadable.Any(piece =>
                piece.Y * layout.Height < bottom && (piece.Y + piece.Height) * layout.Height > first.Lines[0].Top);
            return simple ? 0 : end - start;
        }

        private static bool IsFormula(FlowParagraph paragraph)
        {
            if (paragraph.Lines.Count > 2) return false;
            var words = paragraph.Lines.SelectMany(line => line.Words).ToList();
            var math = words.Where(word => IsMathFont(word.FontFamily)).Sum(word => word.Text.Length);
            if (math == 0) return false;
            var prose = words.Count(word => !IsMathFont(word.FontFamily) && word.Text.Count(char.IsLetter) >= 4);
            return prose <= 1 && math >= 0.3 * words.Sum(word => word.Text.Length);
        }
    }

    internal static bool IsMathFont(string font) =>
        font.StartsWith("CMMI", StringComparison.OrdinalIgnoreCase) || font.StartsWith("CMSY", StringComparison.OrdinalIgnoreCase) ||
        font.StartsWith("CMEX", StringComparison.OrdinalIgnoreCase) || font.StartsWith("MSBM", StringComparison.OrdinalIgnoreCase) ||
        font.StartsWith("MSAM", StringComparison.OrdinalIgnoreCase) || font.Contains("Math", StringComparison.OrdinalIgnoreCase) ||
        font.StartsWith("MTSY", StringComparison.OrdinalIgnoreCase) || font.StartsWith("MTMI", StringComparison.OrdinalIgnoreCase);

    private bool Pictures { get; } = pictures;
}
