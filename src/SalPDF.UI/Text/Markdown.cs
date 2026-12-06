// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Text;
using System.Text.RegularExpressions;

namespace SalPDF.UI.Text;

/// <summary>A block of a Markdown answer.</summary>
public abstract record MarkdownBlock;

/// <summary><c># Title</c> (level 1–6).</summary>
public sealed record MarkdownHeading(int Level, string Text) : MarkdownBlock;

/// <summary>Text; a single line break inside it is kept (chat answers use them as line breaks).</summary>
public sealed record MarkdownParagraph(string Text) : MarkdownBlock;

/// <summary>A run of list items; nested items have a higher <see cref="MarkdownListItem.Level"/>.</summary>
public sealed record MarkdownList(IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

/// <summary>A list item: <see cref="Number"/> is "1." for a numbered item, null for a bullet.</summary>
public sealed record MarkdownListItem(int Level, string? Number, string Text);

/// <summary>A fenced code block.</summary>
public sealed record MarkdownCode(string? Language, string Text) : MarkdownBlock;

/// <summary><c>&gt; quoted</c> text, itself made of blocks.</summary>
public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks) : MarkdownBlock;

/// <summary>A horizontal rule (<c>---</c>).</summary>
public sealed record MarkdownRule : MarkdownBlock;

/// <summary>A pipe table; every row has as many cells as the header.</summary>
public sealed record MarkdownTable(IReadOnlyList<string> Header, IReadOnlyList<MarkdownAlign> Align, IReadOnlyList<IReadOnlyList<string>> Rows) : MarkdownBlock;

public enum MarkdownAlign
{
    Left,
    Center,
    Right,
}

[Flags]
public enum MarkdownStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Code = 4,
    Strike = 8,
    Link = 16,
}

/// <summary>A piece of inline text with its style; <see cref="IsLineBreak"/> marks a line break.</summary>
public sealed record MarkdownSpan(string Text, MarkdownStyle Style, string? Url = null)
{
    public static readonly MarkdownSpan LineBreak = new("\n", MarkdownStyle.None);

    public bool IsLineBreak => ReferenceEquals(this, LineBreak);
}

/// <summary>
/// The Markdown AI providers answer in, read into blocks and styled spans so the assistant panel can show headings,
/// lists, tables and code instead of the raw marks. Only what chat answers use (CommonMark blocks, GitHub tables,
/// bold/italic/code/strike/links); anything else stays as written. No HTML is interpreted and links are not opened.
/// </summary>
public static partial class Markdown
{
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        var lines = (markdown ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        return ParseBlocks(lines);
    }

    private static List<MarkdownBlock> ParseBlocks(IReadOnlyList<string> lines)
    {
        var blocks = new List<MarkdownBlock>();
        var i = 0;
        while (i < lines.Count)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                i++;
                continue;
            }
            if (Fence().Match(line) is { Success: true } fence)
            {
                var marker = fence.Groups[1].Value;
                var code = new List<string>();
                i++;
                while (i < lines.Count && !lines[i].TrimStart().StartsWith(marker, StringComparison.Ordinal)) code.Add(lines[i++]);
                i++; // the closing fence (or the end)
                var language = fence.Groups[2].Value.Trim();
                blocks.Add(new MarkdownCode(language.Length == 0 ? null : language, string.Join('\n', code)));
                continue;
            }
            if (Heading().Match(line) is { Success: true } heading)
            {
                blocks.Add(new MarkdownHeading(heading.Groups[1].Length, heading.Groups[2].Value.Trim()));
                i++;
                continue;
            }
            if (Rule().IsMatch(line))
            {
                blocks.Add(new MarkdownRule());
                i++;
                continue;
            }
            if (line.Contains('|', StringComparison.Ordinal) && i + 1 < lines.Count && TableSeparator().IsMatch(lines[i + 1]))
            {
                i = ReadTable(lines, i, blocks);
                continue;
            }
            if (line.TrimStart().StartsWith('>'))
            {
                var quoted = new List<string>();
                while (i < lines.Count && lines[i].TrimStart().StartsWith('>'))
                {
                    var text = lines[i].TrimStart()[1..];
                    quoted.Add(text.StartsWith(' ') ? text[1..] : text);
                    i++;
                }
                blocks.Add(new MarkdownQuote(ParseBlocks(quoted)));
                continue;
            }
            if (ListItem().IsMatch(line))
            {
                i = ReadList(lines, i, blocks);
                continue;
            }
            var paragraph = new List<string>();
            while (i < lines.Count && lines[i].Trim().Length > 0 && (paragraph.Count == 0 || !StartsBlock(lines, i)))
                paragraph.Add(lines[i++].Trim());
            blocks.Add(new MarkdownParagraph(string.Join('\n', paragraph)));
        }
        return blocks;
    }

    private static bool StartsBlock(IReadOnlyList<string> lines, int i)
    {
        var line = lines[i];
        return Fence().IsMatch(line) || Heading().IsMatch(line) || Rule().IsMatch(line) || ListItem().IsMatch(line)
            || line.TrimStart().StartsWith('>')
            || (line.Contains('|', StringComparison.Ordinal) && i + 1 < lines.Count && TableSeparator().IsMatch(lines[i + 1]));
    }

    private static int ReadList(IReadOnlyList<string> lines, int i, List<MarkdownBlock> blocks)
    {
        var items = new List<MarkdownListItem>();
        var indents = new List<int>(); // indentation of each open level
        while (i < lines.Count)
        {
            var line = lines[i];
            if (ListItem().Match(line) is { Success: true } item)
            {
                var indent = item.Groups[1].Value.Replace("\t", "    ", StringComparison.Ordinal).Length;
                while (indents.Count > 0 && indent < indents[^1] - 1) indents.RemoveAt(indents.Count - 1);
                if (indents.Count == 0 || indent > indents[^1] + 1) indents.Add(indent);
                var marker = item.Groups[2].Value;
                var number = char.IsDigit(marker[0]) ? marker.TrimEnd(')', '.') + "." : null;
                var text = TaskBox().Replace(item.Groups[3].Value.Trim(), m => m.Groups[1].Value is "x" or "X" ? "☑ " : "☐ ");
                items.Add(new MarkdownListItem(indents.Count - 1, number, text));
                i++;
                continue;
            }
            if (line.Trim().Length == 0)
            {
                // A blank line ends the list unless the next line continues it.
                if (i + 1 < lines.Count && (ListItem().IsMatch(lines[i + 1]) || (lines[i + 1].StartsWith("  ", StringComparison.Ordinal) && lines[i + 1].Trim().Length > 0)))
                {
                    i++;
                    continue;
                }
                break;
            }
            // A line under an item, not starting another block, belongs to that item.
            if (items.Count > 0 && (char.IsWhiteSpace(line[0]) || !StartsBlock(lines, i)))
            {
                var last = items[^1];
                items[^1] = last with { Text = last.Text + "\n" + line.Trim() };
                i++;
                continue;
            }
            break;
        }
        blocks.Add(new MarkdownList(items));
        return i;
    }

    private static int ReadTable(IReadOnlyList<string> lines, int i, List<MarkdownBlock> blocks)
    {
        var header = Cells(lines[i]);
        var align = Cells(lines[i + 1]).Select(cell =>
        {
            var c = cell.Trim();
            return c.StartsWith(':') && c.EndsWith(':') && c.Length > 1 ? MarkdownAlign.Center
                : c.EndsWith(':') ? MarkdownAlign.Right : MarkdownAlign.Left;
        }).ToList();
        i += 2;
        var rows = new List<IReadOnlyList<string>>();
        while (i < lines.Count && lines[i].Trim().Length > 0 && lines[i].Contains('|', StringComparison.Ordinal))
        {
            var cells = Cells(lines[i++]);
            rows.Add([.. Enumerable.Range(0, header.Count).Select(c => c < cells.Count ? cells[c] : "")]);
        }
        while (align.Count < header.Count) align.Add(MarkdownAlign.Left);
        blocks.Add(new MarkdownTable(header, [.. align.Take(header.Count)], rows));
        return i;
    }

    private static List<string> Cells(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('|')) text = text[1..];
        if (text.EndsWith('|') && !text.EndsWith("\\|", StringComparison.Ordinal)) text = text[..^1];
        var cells = new List<string>();
        var cell = new StringBuilder();
        for (var c = 0; c < text.Length; c++)
        {
            if (text[c] == '\\' && c + 1 < text.Length && text[c + 1] == '|')
            {
                cell.Append('|');
                c++;
            }
            else if (text[c] == '|')
            {
                cells.Add(cell.ToString().Trim());
                cell.Clear();
            }
            else
            {
                cell.Append(text[c]);
            }
        }
        cells.Add(cell.ToString().Trim());
        return cells;
    }

    // ------------------------------------------------------------------------------------------------ inline

    /// <summary>The styled pieces of one block's text.</summary>
    public static IReadOnlyList<MarkdownSpan> Inline(string? text)
    {
        var spans = new List<MarkdownSpan>();
        ParseInline(text ?? "", MarkdownStyle.None, spans);
        // Neighbours with the same style are joined, so text is not cut into many runs.
        var merged = new List<MarkdownSpan>();
        foreach (var span in spans)
        {
            if (merged.Count > 0 && !span.IsLineBreak && !merged[^1].IsLineBreak && merged[^1].Style == span.Style && merged[^1].Url == span.Url)
                merged[^1] = merged[^1] with { Text = merged[^1].Text + span.Text };
            else
                merged.Add(span);
        }
        return merged;
    }

    private static void ParseInline(string s, MarkdownStyle style, List<MarkdownSpan> spans, string? url = null)
    {
        var plain = new StringBuilder();
        void Flush()
        {
            if (plain.Length > 0) spans.Add(new MarkdownSpan(plain.ToString(), style, url));
            plain.Clear();
        }
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\\' && i + 1 < s.Length && char.IsPunctuation(s[i + 1]) | char.IsSymbol(s[i + 1]))
            {
                plain.Append(s[i + 1]);
                i += 2;
                continue;
            }
            if (c == '\n')
            {
                Flush();
                spans.Add(MarkdownSpan.LineBreak);
                i++;
                continue;
            }
            if (c == '<' && BreakTag().Match(s, i) is { Success: true } br && br.Index == i)
            {
                Flush();
                spans.Add(MarkdownSpan.LineBreak);
                i += br.Length;
                continue;
            }
            if (c == '`')
            {
                var ticks = 1;
                while (i + ticks < s.Length && s[i + ticks] == '`') ticks++;
                var fence = new string('`', ticks);
                var end = s.IndexOf(fence, i + ticks, StringComparison.Ordinal);
                if (end > i + ticks)
                {
                    Flush();
                    spans.Add(new MarkdownSpan(s[(i + ticks)..end].Trim(), style | MarkdownStyle.Code, url));
                    i = end + ticks;
                    continue;
                }
                plain.Append(fence);
                i += ticks;
                continue;
            }
            if (c == '[' && LinkAt().Match(s, i) is { Success: true } link && link.Index == i)
            {
                Flush();
                ParseInline(link.Groups[1].Value, style | MarkdownStyle.Link, spans, link.Groups[2].Value);
                i += link.Length;
                continue;
            }
            if (TryEmphasis(s, i, "**", MarkdownStyle.Bold, style, spans, Flush, url, out var next)
                || TryEmphasis(s, i, "__", MarkdownStyle.Bold, style, spans, Flush, url, out next)
                || TryEmphasis(s, i, "~~", MarkdownStyle.Strike, style, spans, Flush, url, out next)
                || TryEmphasis(s, i, "*", MarkdownStyle.Italic, style, spans, Flush, url, out next)
                || TryEmphasis(s, i, "_", MarkdownStyle.Italic, style, spans, Flush, url, out next))
            {
                i = next;
                continue;
            }
            plain.Append(c);
            i++;
        }
        Flush();
    }

    private static bool TryEmphasis(string s, int i, string marker, MarkdownStyle add, MarkdownStyle style, List<MarkdownSpan> spans,
        Action flush, string? url, out int next)
    {
        next = i;
        if (string.CompareOrdinal(s, i, marker, 0, marker.Length) != 0) return false;
        var start = i + marker.Length;
        // Opening: followed by text, not a space ("2 * 3", "- item"); "_" only at a word start (snake_case stays).
        // A single mark right before another is left to the double one ("***both***" is bold around italic).
        if (start >= s.Length || char.IsWhiteSpace(s[start]) || (marker.Length == 1 && s[start] == marker[0])) return false;
        if (marker[0] == '_' && i > 0 && char.IsLetterOrDigit(s[i - 1])) return false;
        var search = start;
        while (true)
        {
            var end = s.IndexOf(marker, search, StringComparison.Ordinal);
            if (end < 0) return false;
            // "***" closing a "**": the last two close it, the first belongs to the text inside.
            if (marker.Length > 1) while (end + marker.Length < s.Length && s[end + marker.Length] == marker[0]) end++;
            var closes = end > start && !char.IsWhiteSpace(s[end - 1]) && s[end - 1] != '\\'
                && (marker[0] != '_' || end + marker.Length >= s.Length || !char.IsLetterOrDigit(s[end + marker.Length]))
                // "*a **b** c*": a single "*" does not close on half of a "**".
                && (marker.Length > 1 || ((end + 1 >= s.Length || s[end + 1] != marker[0]) && s[end - 1] != marker[0]));
            if (closes && s.IndexOf('\n', start, end - start) < 0)
            {
                flush();
                ParseInline(s[start..end], style | add, spans, url);
                next = end + marker.Length;
                return true;
            }
            search = end + 1;
            if (search >= s.Length) return false;
        }
    }

    // ------------------------------------------------------------------------------------------------ plain text

    /// <summary>
    /// The answer as plain text for the clipboard (an e-mail or a document): marks removed, bullets as "•", numbered
    /// items kept, tables as tab-separated rows.
    /// </summary>
    public static string ToPlainText(string? markdown)
    {
        var text = new StringBuilder();
        AppendPlain(Parse(markdown), text, "");
        return text.ToString().TrimEnd();
    }

    private static void AppendPlain(IReadOnlyList<MarkdownBlock> blocks, StringBuilder text, string prefix)
    {
        foreach (var block in blocks)
        {
            switch (block)
            {
                case MarkdownHeading heading:
                    text.Append(prefix).AppendLine(Plain(heading.Text));
                    break;
                case MarkdownParagraph paragraph:
                    foreach (var line in Plain(paragraph.Text).Split('\n')) text.Append(prefix).AppendLine(line);
                    break;
                case MarkdownList list:
                    foreach (var item in list.Items)
                    {
                        var lines = Plain(item.Text).Split('\n');
                        var indent = new string(' ', item.Level * 4);
                        text.Append(prefix).Append(indent).Append(item.Number ?? "•").Append(' ').AppendLine(lines[0]);
                        foreach (var more in lines.Skip(1)) text.Append(prefix).Append(indent).Append("  ").AppendLine(more);
                    }
                    break;
                case MarkdownCode code:
                    foreach (var line in code.Text.Split('\n')) text.Append(prefix).AppendLine(line);
                    break;
                case MarkdownQuote quote:
                    AppendPlain(quote.Blocks, text, prefix + "> ");
                    continue;
                case MarkdownRule:
                    text.Append(prefix).AppendLine("————");
                    break;
                case MarkdownTable table:
                    text.Append(prefix).AppendLine(string.Join('\t', table.Header.Select(Plain)));
                    foreach (var row in table.Rows) text.Append(prefix).AppendLine(string.Join('\t', row.Select(Plain)));
                    break;
            }
            text.AppendLine();
        }
    }

    /// <summary>The text of inline Markdown without its marks (a link keeps its text).</summary>
    public static string Plain(string? text) =>
        string.Concat(Inline(text).Select(span => span.Text));

    [GeneratedRegex(@"^\s{0,3}(`{3,}|~{3,})(.*)$")]
    private static partial Regex Fence();

    [GeneratedRegex(@"^\s{0,3}(#{1,6})\s+(.*?)(\s+#+)?\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^\s{0,3}((\*\s*){3,}|(-\s*){3,}|(_\s*){3,})$")]
    private static partial Regex Rule();

    [GeneratedRegex(@"^\s*\|?\s*:?-+:?\s*(\|\s*:?-+:?\s*)*\|?\s*$")]
    private static partial Regex TableSeparator();

    [GeneratedRegex(@"^(\s*)([-*+•]|\d{1,3}[.)])\s+(.*)$")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\[([ xX])\]\s+")]
    private static partial Regex TaskBox();

    [GeneratedRegex(@"\G\[([^\]\n]+)\]\(([^)\s]+)(\s+""[^""]*"")?\)")]
    private static partial Regex LinkAt();

    [GeneratedRegex(@"\G<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex BreakTag();
}
