// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace SalPDF.Conversion.Text;

/// <summary>The document "Extract text" reads: its file name, page count and SHA-256, written at the top of the JSON.</summary>
public sealed record TextExtractSource(string FileName, int PageCount, string? Sha256 = null);

/// <summary>
/// Writes "Extract text" page by page, so a long document is never held in memory: <see cref="Begin"/>, then
/// <see cref="WritePage"/> for each page, then <see cref="End"/>. Output is UTF-8 without a byte order mark and the same for
/// the same input (no dates), so results can be compared and versioned.
/// </summary>
public abstract class TextExtractWriter : IDisposable
{
    /// <summary>Identifies the JSON layout; changes only when a field is removed or changes meaning.</summary>
    public const string JsonSchemaId = "salpdf-text/1";

    public static TextExtractWriter Create(TextExtractFormat format, Stream output, string generator) => format switch
    {
        TextExtractFormat.Json => new JsonWriter(output, generator),
        TextExtractFormat.Markdown => new MarkdownWriter(output),
        TextExtractFormat.PlainText => new PlainTextWriter(output),
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>The usual file extension, with the dot.</summary>
    public static string Extension(TextExtractFormat format) => format switch
    {
        TextExtractFormat.Json => ".json",
        TextExtractFormat.Markdown => ".md",
        _ => ".txt",
    };

    public abstract void Begin(TextExtractSource source);

    public abstract void WritePage(ExtractedPage page);

    public abstract void End();

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private sealed class JsonWriter(Stream output, string generator) : TextExtractWriter
    {
        // Relaxed escaping keeps "Rp", "é" and "≥" readable; the output is still valid JSON.
        private readonly Utf8JsonWriter _json = new(output, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        private readonly List<(int Page, KeyValue Pair)> _pairs = [];

        public override void Begin(TextExtractSource source)
        {
            _json.WriteStartObject();
            _json.WriteString("schema", JsonSchemaId);
            _json.WriteString("generator", generator);
            _json.WriteStartObject("source");
            _json.WriteString("fileName", source.FileName);
            _json.WriteNumber("pageCount", source.PageCount);
            if (source.Sha256 is not null) _json.WriteString("sha256", source.Sha256);
            _json.WriteEndObject();
            _json.WriteString("units", "pt");
            _json.WriteString("origin", "top-left");
            _json.WriteStartArray("pages");
        }

        public override void WritePage(ExtractedPage page)
        {
            _json.WriteStartObject();
            _json.WriteNumber("number", page.Number);
            _json.WriteNumber("width", Math.Round(page.Width, 2));
            _json.WriteNumber("height", Math.Round(page.Height, 2));
            _json.WriteString("source", page.Source.ToString().ToLowerInvariant());
            _json.WriteString("text", page.Text);
            _json.WriteStartArray("blocks");
            foreach (var block in page.Blocks)
            {
                _json.WriteStartObject();
                switch (block)
                {
                    case ParagraphBlock { Paragraph: var paragraph }:
                        _json.WriteString("type", "paragraph");
                        WriteBox(paragraph.Box);
                        _json.WriteString("text", paragraph.Text);
                        _json.WriteStartArray("lines");
                        foreach (var line in paragraph.Lines)
                        {
                            _json.WriteStartObject();
                            _json.WriteString("text", line.Text);
                            WriteBox(line.Box);
                            _json.WriteStartArray("words");
                            foreach (var word in line.Words)
                            {
                                _json.WriteStartObject();
                                _json.WriteString("text", word.Text);
                                WriteBox(word.Box);
                                _json.WriteEndObject();
                            }
                            _json.WriteEndArray();
                            _json.WriteEndObject();
                        }
                        _json.WriteEndArray();
                        break;
                    case TableBlock { Table: var table }:
                        _json.WriteString("type", "table");
                        WriteBox(table.Box);
                        _json.WriteNumber("rows", table.Rows);
                        _json.WriteNumber("columns", table.Columns);
                        _json.WriteStartArray("cells");
                        foreach (var cell in table.Cells)
                        {
                            _json.WriteStartObject();
                            _json.WriteNumber("row", cell.Row);
                            _json.WriteNumber("column", cell.Column);
                            if (cell.RowSpan != 1) _json.WriteNumber("rowSpan", cell.RowSpan);
                            if (cell.ColumnSpan != 1) _json.WriteNumber("columnSpan", cell.ColumnSpan);
                            _json.WriteString("text", cell.Text);
                            WriteBox(cell.Box);
                            _json.WriteEndObject();
                        }
                        _json.WriteEndArray();
                        break;
                }
                _json.WriteEndObject();
            }
            _json.WriteEndArray();
            _json.WriteStartArray("images");
            foreach (var image in page.Images)
            {
                _json.WriteStartObject();
                WriteBox(image.Box);
                _json.WriteNumber("pixelWidth", image.PixelWidth);
                _json.WriteNumber("pixelHeight", image.PixelHeight);
                _json.WriteEndObject();
            }
            _json.WriteEndArray();
            _json.WriteEndObject();
            _json.Flush();
            _pairs.AddRange(page.KeyValues.Select(pair => (page.Number, pair)));
        }

        public override void End()
        {
            _json.WriteEndArray();
            // All pairs in one list (with their page), the easiest form for "find the invoice number" automation.
            _json.WriteStartArray("keyValues");
            foreach (var (pageNumber, pair) in _pairs)
            {
                _json.WriteStartObject();
                _json.WriteNumber("page", pageNumber);
                _json.WriteString("key", pair.Key);
                _json.WriteString("value", pair.Value);
                _json.WriteString("type", pair.Kind.ToString().ToLowerInvariant());
                _json.WriteString("normalized", pair.Normalized);
                if (pair.Currency is not null) _json.WriteString("currency", pair.Currency);
                WriteBox(pair.Box);
                _json.WriteEndObject();
            }
            _json.WriteEndArray();
            _json.WriteEndObject();
            _json.Flush();
        }

        private void WriteBox(Box box)
        {
            _json.WriteStartArray("box");
            _json.WriteNumberValue(Math.Round(box.Left, 2));
            _json.WriteNumberValue(Math.Round(box.Top, 2));
            _json.WriteNumberValue(Math.Round(box.Right, 2));
            _json.WriteNumberValue(Math.Round(box.Bottom, 2));
            _json.WriteEndArray();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _json.Dispose();
        }
    }

    private sealed class MarkdownWriter(Stream output) : TextExtractWriter
    {
        private readonly StreamWriter _writer = new(output, Utf8, leaveOpen: true) { NewLine = "\n" };
        private bool _first = true;

        public override void Begin(TextExtractSource source)
        {
        }

        public override void WritePage(ExtractedPage page)
        {
            if (!_first) _writer.WriteLine();
            _first = false;
            // An HTML comment: invisible when rendered, but tells a reader (or a model) where each page starts.
            _writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"<!-- page {page.Number} -->"));
            foreach (var block in page.Blocks)
            {
                _writer.WriteLine();
                switch (block)
                {
                    case ParagraphBlock { Paragraph: var paragraph }:
                        foreach (var line in paragraph.Lines) _writer.WriteLine(EscapeLine(line.Text));
                        break;
                    case TableBlock { Table: var table }:
                        var grid = table.Grid();
                        for (var r = 0; r < grid.Length; r++)
                        {
                            _writer.WriteLine("| " + string.Join(" | ", grid[r].Select(EscapeCell)) + " |");
                            if (r == 0) _writer.WriteLine("|" + string.Concat(Enumerable.Repeat(" --- |", table.Columns)));
                        }
                        break;
                }
            }
            _writer.Flush();
        }

        public override void End() => _writer.Flush();

        /// <summary>A line starting with # or &gt; would become a heading or a quote.</summary>
        private static string EscapeLine(string line) => line.Length > 0 && line[0] is '#' or '>' ? "\\" + line : line;

        private static string EscapeCell(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("|", "\\|", StringComparison.Ordinal)
            .Replace("\n", "<br>", StringComparison.Ordinal);

        protected override void Dispose(bool disposing)
        {
            if (disposing) _writer.Dispose();
        }
    }

    private sealed class PlainTextWriter(Stream output) : TextExtractWriter
    {
        private readonly StreamWriter _writer = new(output, Utf8, leaveOpen: true) { NewLine = "\n" };
        private bool _first = true;

        public override void Begin(TextExtractSource source)
        {
        }

        public override void WritePage(ExtractedPage page)
        {
            if (!_first) _writer.Write("\f");
            _first = false;
            _writer.WriteLine(page.Text);
            _writer.Flush();
        }

        public override void End() => _writer.Flush();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _writer.Dispose();
        }
    }
}
