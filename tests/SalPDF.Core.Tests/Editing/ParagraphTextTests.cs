// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Typing in a paragraph as in a word processor: which lines are one, how they are laid out again, and what is saved.</summary>
public sealed class ParagraphTextTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-paragraph-").FullName;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string PathFor(string name) => Path.Combine(_dir, name);

    private static MuPdfEngine CreateEngine()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            const string reason = "Native salpdf_mupdf library not found (build it with native/build-mupdf.*).";
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", reason);
            Assert.Skip(reason);
        }
        return new MuPdfEngine();
    }

    /// <summary>A page of 400 × 400 points in Helvetica (F1), Helvetica-Bold (F2) and Times (F3).</summary>
    private string Pdf(string content, int rotate = 0)
    {
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 400] /Rotate {rotate} /Contents 4 0 R /Resources << /Font << /F1 5 0 R /F2 6 0 R /F3 7 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Times-Roman /Encoding /WinAnsiEncoding >>",
        };
        var pdf = new StringBuilder("%PDF-1.7\n");
        for (var i = 0; i < objects.Length; i++) pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        pdf.Append("trailer << /Root 1 0 R /Size 8 >>\n%%EOF");
        var path = PathFor("in.pdf");
        File.WriteAllText(path, pdf.ToString(), Encoding.Latin1);
        return path;
    }

    private const string Two = """
        BT /F2 16 Tf 50 360 Td (A heading) Tj ET
        BT /F1 12 Tf 14 TL 50 330 Td (The quick brown fox jumps over the lazy dog and then) Tj
        T* (runs back to the ) Tj /F2 12 Tf (dark) Tj /F1 12 Tf ( forest where it lives with all) Tj
        T* (of its friends.) Tj ET
        BT /F1 12 Tf 14 TL 50 280 Td (Another paragraph starts here and it goes on for some) Tj T* (more words.) Tj ET
        """;

    private static async Task<ParagraphText> ClickAsync(MuPdfEngine engine, EditSession session, double x, double y, int direction = 0)
    {
        await using var renderer = new PageRenderService(engine);
        var page = await renderer.GetTextAsync(session.Pages[0], Ct);
        var paragraph = TextParagraph.At(TextDirections.Upright(page, direction), x, y);
        Assert.NotNull(paragraph);
        return new ParagraphText(paragraph, await renderer.MeasureAsync(session.Pages[0], paragraph.Looks, paragraph.Text, Ct));
    }

    private static List<string> Lines(IPdfDocument document) =>
        [.. TextRuns.JoinLines(document.ExtractText(0)).Blocks.SelectMany(b => b.Lines).Where(l => l.Text.Trim().Length > 0)
            .OrderBy(l => l.Chars[0].Baseline).ThenBy(l => l.Chars[0].Bounds.X).Select(l => l.Text.Trim())];

    private async Task<List<string>> SaveAsync(MuPdfEngine engine, EditSession session)
    {
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);
        using var saved = engine.Open(PathFor("out.pdf"));
        return Lines(saved);
    }

    private static string Shown(ParagraphText text) => string.Join('|', text.Rows.Select(r => text.Text[r.Start..r.End]));

    [Fact]
    public async Task AClick_FindsTheWholeParagraph_AndItsPlace()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, Pdf(Two), cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 100, 80);
        Assert.Equal("The quick brown fox jumps over the lazy dog and then runs back to the dark forest where it lives with all of its friends.", text.Text);
        Assert.Equal(3, text.Rows.Count);
        Assert.False(text.IsChanged);
        Assert.Null(text.Build());
        // The caret goes to the letter clicked.
        var place = text.HitTest(text.CaretX(9) + 0.3, 66);
        Assert.Equal(9, place);
        Assert.Equal("A heading", (await ClickAsync(engine, session, 80, 36)).Text);
        Assert.StartsWith("Another", (await ClickAsync(engine, session, 80, 118)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Typing_WrapsTheLinesAgain_AndKeepsBoldWordsAndOtherParagraphs()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, Pdf(Two), cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 100, 80);
        var at = text.Text.IndexOf("forest", StringComparison.Ordinal);
        text.Replace(at, 0, "and mysterious ", text.LookAt(at));
        Assert.True(text.IsChanged);
        Assert.True(text.Rows[0].Kept, "the first line did not change");
        Assert.False(text.Rows[1].Kept);
        var edit = Assert.IsType<TextEdit>(text.Build());
        session.ApplyTextEdit(0, edit);

        var lines = await SaveAsync(engine, session);
        Assert.Equal(
        [
            "A heading", "The quick brown fox jumps over the lazy dog and then",
            .. Shown(text).Split('|').Skip(1),
            "Another paragraph starts here and it goes on for some", "more words.",
        ], lines);
        Assert.Contains("dark and mysterious", string.Join(' ', lines), StringComparison.Ordinal);
        using var saved = engine.Open(PathFor("out.pdf"));
        var bold = string.Concat(saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars)
            .Where(c => c.Bounds.Y > 50 && c.Style.HasFlag(TextStyle.Bold)).Select(c => c.Text)).Trim();
        Assert.Equal("dark", bold);
    }

    [Fact]
    public async Task WhatIsTypedAndTakenAwayAgain_ChangesNothing()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, Pdf(Two), cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 100, 80);
        var before = text.Save();
        text.Replace(10, 0, "wonderful and very much ", text.LookAt(10));
        Assert.True(text.IsChanged);
        text.Replace(10, 24, "", text.LookAt(10));
        Assert.False(text.IsChanged);
        text.Replace(0, 9, "", text.LookAt(0));
        Assert.True(text.IsChanged);
        text.Restore(before);
        Assert.False(text.IsChanged);
    }

    [Fact]
    public async Task EnterAndDelete_StartAndRemoveLines()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, Pdf(Two), cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 100, 80);
        var at = text.Text.IndexOf("runs", StringComparison.Ordinal);
        text.Replace(at, 0, "\n", text.LookAt(at));
        Assert.StartsWith("runs back", text.Text[text.Rows[1].Start..], StringComparison.Ordinal);
        text.Replace(text.Length, 0, "\n", text.LookAt(text.Length));
        Assert.Equal(0, text.Rows[^1].End - text.Rows[^1].Start);
        Assert.Equal(text.Rows.Count - 1, text.RowOf(text.Length));

        text.Replace(0, text.Length, "", text.LookAt(0));
        Assert.Single(text.Rows);
        Assert.Equal(50, text.CaretX(0), 1.0);
        session.ApplyTextEdit(0, text.Build()!);
        Assert.Equal(["A heading", "Another paragraph starts here and it goes on for some", "more words."], await SaveAsync(engine, session));
    }

    [Fact]
    public async Task ATableCell_IsOneLine_AndTheNextOnesStay()
    {
        using var engine = CreateEngine();
        var path = Pdf("BT /F1 10 Tf 50 300 Td (Name) Tj 100 0 Td (Qty) Tj 100 0 Td (Price) Tj -200 -14 Td (Bolt) Tj 100 0 Td (12) Tj 100 0 Td (3.50) Tj ET");
        var session = await EditSession.OpenAsync(engine, path, cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 55, 111);
        Assert.Equal("Bolt", text.Text);
        text.Replace(4, 0, "s and nuts", text.LookAt(4));
        Assert.Single(text.Rows);
        session.ApplyTextEdit(0, text.Build()!);
        await SaveAsync(engine, session);
        using var saved = engine.Open(PathFor("out.pdf"));
        var chars = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).ToList();
        Assert.Contains(chars, c => c.Text == "1" && Math.Abs(c.Bounds.X - 150) < 1);
        Assert.Contains("Bolts and nuts", string.Concat(chars.Select(c => c.Text)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task JustifiedAndCentredText_StaysSo()
    {
        using var engine = CreateEngine();
        // Both lines are filled to x = 330; the third is the paragraph's last one.
        using var scratch = engine.CreateEmpty();
        double Width(string s) => scratch.MeasureText(s, 12, StandardFont.Helvetica, TextStyle.None);
        string[] lines = ["Text that is set to both edges of its column has wide", "spaces, and it must still have them after a word has", "been added."];
        var content = new StringBuilder("BT /F1 12 Tf 14 TL 50 330 Td ");
        for (var i = 0; i < lines.Length; i++)
        {
            var spacing = i == 2 ? 0 : (290 - Width(lines[i])) / lines[i].Count(c => c == ' ');
            content.Append(CultureInfo.InvariantCulture, $"{spacing:0.####} Tw ({lines[i]}) Tj T* ");
        }
        content.Append("ET");
        string[] centred = ["A title in the middle that is long enough", "to need two lines"];
        for (var i = 0; i < 2; i++) content.Append(CultureInfo.InvariantCulture, $" BT /F1 12 Tf {200 - Width(centred[i]) / 2:0.###} {200 - 14 * i} Td ({centred[i]}) Tj ET");
        var session = await EditSession.OpenAsync(engine, Pdf(content.ToString()), cancellationToken: Ct);

        var text = await ClickAsync(engine, session, 100, 80);
        Assert.Equal(TextAlignment.Justify, text.Original.Alignment);
        var at = text.Text.IndexOf("both", StringComparison.Ordinal);
        text.Replace(at, 0, "reach ", text.LookAt(at));
        for (var r = 0; r < text.Rows.Count - 1; r++) Assert.Equal(340, text.RowPart(r, text.Rows[r].Start, text.Rows[r].End).Right, 1.0);

        var title = await ClickAsync(engine, session, 200, 197);
        Assert.Equal(TextAlignment.Center, title.Original.Alignment);
        title.Replace(title.Length, 0, " now", title.LookAt(title.Length));
        var last = title.RowPart(1, title.Rows[1].Start, title.Rows[1].End);
        Assert.Equal(200, last.X + last.Width / 2, 1.0);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(270)]
    public async Task VerticalText_IsTypedAlongItsOwnDirection(int direction)
    {
        using var engine = CreateEngine();
        var matrix = direction == 90 ? "0 -1 1 0 200 300" : "0 1 -1 0 200 100";
        var session = await EditSession.OpenAsync(engine, Pdf($"BT /F1 12 Tf {matrix} Tm (PASTE) Tj ET BT /F1 12 Tf 50 350 Td (Level) Tj ET"), cancellationToken: Ct);
        await using var renderer = new PageRenderService(engine);
        var page = await renderer.GetTextAsync(session.Pages[0], Ct);
        var box = page.Blocks.SelectMany(b => b.Lines).Single(l => l.Text.Trim() == "PASTE").Bounds;
        Assert.Equal(direction, TextDirections.At(page, box.X + box.Width / 2, box.Y + box.Height / 2));
        var upright = TextDirections.Upright(page, direction);
        var line = upright.Blocks.SelectMany(b => b.Lines).Single().Bounds;
        var text = await ClickAsync(engine, session, line.X + 5, line.Y + line.Height / 2, direction);
        text.Replace(5, 0, " 12345", text.LookAt(5));
        session.ApplyTextEdit(0, text.Build(direction)!);
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);
        using var saved = engine.Open(PathFor("out.pdf"));
        var written = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).Where(l => TextDirections.Of(l) == direction).ToList();
        Assert.Equal("PASTE 12345", string.Concat(written.Select(l => l.Text)).Trim());
        Assert.Contains(saved.ExtractText(0).Blocks.SelectMany(b => b.Lines), l => l.Text.Trim() == "Level");
    }

    /// <summary>Whatever a page looks like: a click in its text changes nothing, and a letter typed changes only from there on.</summary>
    [Fact]
    public async Task InEveryDocumentOfTheCorpus_AClickChangesNothing()
    {
        using var engine = CreateEngine();
        var root = Environment.GetEnvironmentVariable("SALPDF_TYPING_CORPUS") ?? Path.Combine(Repository(), "tests", "corpus");
        var wrong = new List<string>();
        var paragraphs = 0;
        foreach (var path in Directory.EnumerateFiles(root, "*.pdf", SearchOption.AllDirectories).Order())
        {
            await using var renderer = new PageRenderService(engine);
            var session = await EditSession.OpenAsync(engine, path, cancellationToken: Ct);
            for (var index = 0; index < Math.Min(2, session.Pages.Count); index++)
            {
                var upright = TextDirections.Upright(await renderer.GetTextAsync(session.Pages[index], Ct), 0);
                var seen = new HashSet<(double, double)>();
                foreach (var line in upright.Blocks.SelectMany(b => b.Lines).Where(l => l.Text.Trim().Length > 0))
                {
                    var c = line.Chars.First(x => !string.IsNullOrWhiteSpace(x.Text));
                    if (TextParagraph.At(upright, c.Bounds.X + c.Bounds.Width / 2, c.Baseline - c.FontSize * 0.3) is not { } paragraph) continue;
                    if (!seen.Add((paragraph.Lines[0].Area.X, paragraph.Lines[0].Baseline))) continue;
                    paragraphs++;
                    var where = $"{Path.GetFileName(path)} p{index + 1} '{paragraph.Text[..Math.Min(30, paragraph.Text.Length)]}'";
                    var text = new ParagraphText(paragraph, await renderer.MeasureAsync(session.Pages[index], paragraph.Looks, paragraph.Text, Ct));
                    if (text.IsChanged) wrong.Add($"{where}: changed by a click");
                    text.Replace(text.Length, 0, "x", text.LookAt(text.Length));
                    if (text.Rows.Take(paragraph.Lines.Count - 1).Any(r => !r.Kept)) wrong.Add($"{where}: a letter at the end moved the lines before");
                    if (text.Build() is not { Placed.Count: > 0 }) wrong.Add($"{where}: nothing to write");
                }
            }
        }
        Assert.True(paragraphs > 100 || Environment.GetEnvironmentVariable("SALPDF_TYPING_CORPUS") is not null, $"only {paragraphs} paragraphs");
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {paragraphs}\n{string.Join('\n', wrong.Take(20))}");
    }

    private static string Repository()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "SalPDF.sln"))) dir = Path.GetDirectoryName(dir);
        return dir ?? throw new InvalidOperationException("Not in the repository.");
    }

    [Fact]
    public async Task ThePageBehindAParagraph_HasNoneOfItsLetters()
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, Pdf(Two), cancellationToken: Ct);
        var text = await ClickAsync(engine, session, 100, 80);
        await using var renderer = new PageRenderService(engine);
        var behind = await renderer.RenderWithoutAsync(session.Pages[0], [.. text.Original.Lines.SelectMany(l => l.Glyphs)], 72, Ct);
        var whole = await renderer.RenderAsync(session.Pages[0], 72, Ct);
        Assert.Equal((whole.Width, whole.Height), (behind.Width, behind.Height));
        Assert.True(Dark(whole, 58, 102) > 100);
        Assert.Equal(0, Dark(behind, 58, 102));
        Assert.Equal(Dark(whole, 104, 140), Dark(behind, 104, 140));

        static int Dark(PdfBitmap bitmap, int from, int to)
        {
            var pixels = bitmap.Pixels;
            var count = 0;
            for (var y = from; y < to; y++)
                for (var x = 0; x < bitmap.Width; x++)
                    if (pixels[y * bitmap.Stride + x * 4 + 1] < 128) count++;
            return count;
        }
    }
}
