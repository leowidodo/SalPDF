// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Globalization;
using System.Text;
using SalPDF.Core.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

/// <summary>Editing a selected piece of text: only that piece changes, whatever is around it.</summary>
public sealed class TextBlockEditTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-block-edit-").FullName;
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

    private static List<string> Lines(IPdfDocument document) =>
        [.. TextRuns.JoinLines(document.ExtractText(0)).Blocks.SelectMany(b => b.Lines).Where(l => l.Text.Trim().Length > 0)
            .OrderBy(l => l.Chars[0].Baseline).ThenBy(l => l.Chars[0].Bounds.X).Select(l => l.Text.Trim())];

    /// <summary>The piece of text <paramref name="selected"/> on the page as it is now, as dragging over it selects it.</summary>
    private static async Task<TextRun> SelectAsync(MuPdfEngine engine, EditSession session, string selected)
    {
        await using var renderer = new PageRenderService(engine);
        var text = new PageText(TextRuns.JoinLines(await renderer.GetTextAsync(session.Pages[0], Ct)));
        var all = string.Concat(Enumerable.Range(0, text.Length).Select(i => text.Range(i, i).Text));
        var at = all.IndexOf(selected, StringComparison.Ordinal);
        Assert.True(at >= 0, $"'{selected}' is not in '{all}'");
        return Assert.IsType<TextRun>(text.Run(at, at + selected.Length - 1));
    }

    private async Task<List<string>> SaveAsync(MuPdfEngine engine, EditSession session)
    {
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);
        using var saved = engine.Open(PathFor("out.pdf"));
        return Lines(saved);
    }

    /// <summary>
    /// A page in a font that declares a box several lines high, as Cambria does. Editing one line used to remove the
    /// lines around it too (reported with a video: INTERNATIONAL / STANDARD).
    /// </summary>
    private string TallFontPage(int rotate = 0)
    {
        const string content = "BT /F1 20 Tf 40 150 Td (AAAA) Tj 0 -24 Td (BBBB) Tj 0 -24 Td (CCCC) Tj ET";
        var glyph = "600 0 0 0 600 700 d1 50 0 500 700 re f";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            string.Create(CultureInfo.InvariantCulture, $"<< /Type /Page /Parent 2 0 R /MediaBox [10 20 310 220] /Rotate {rotate} /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>"),
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",
            "<< /Type /Font /Subtype /Type3 /Name /F1 /FontBBox [0 -2500 600 3500] /FontMatrix [0.001 0 0 0.001 0 0] /FirstChar 65 /LastChar 67 " +
                "/Widths [600 600 600] /Encoding << /Type /Encoding /Differences [65 /A /B /C] >> /CharProcs << /A 6 0 R /B 6 0 R /C 6 0 R >> /Resources << >> >>",
            $"<< /Length {glyph.Length} >>\nstream\n{glyph}\nendstream",
        };
        var pdf = new StringBuilder("%PDF-1.7\n");
        for (var i = 0; i < objects.Length; i++) pdf.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        pdf.Append("trailer << /Root 1 0 R /Size 7 >>\n%%EOF");
        var path = PathFor("tall.pdf");
        File.WriteAllText(path, pdf.ToString(), Encoding.Latin1);
        return path;
    }

    [Fact]
    public async Task ATallFont_DoesNotLoseTheLinesAround()
    {
        using var engine = CreateEngine();
        var path = TallFontPage();
        using (var document = engine.Open(path))
        {
            var text = document.ExtractText(0);
            Assert.True(text.Blocks[0].Lines[0].Chars[0].Bounds.Height > 60, "the font's box must be several lines high for this test");
            // A click on a line finds that line, not the one whose box reaches over it.
            foreach (var (line, baseline) in (IEnumerable<(string, double)>)[("AAAA", 70), ("BBBB", 94), ("CCCC", 118)])
                Assert.Equal(line, TextRuns.At(text, 45, baseline - 6)?.Text);
        }
        var session = await EditSession.OpenAsync(engine, path, cancellationToken: Ct);
        session.ApplyTextEdit(0, (await SelectAsync(engine, session, "BBBB")).ToEdit() with { Text = "New" });

        Assert.Equal(["AAAA", "New", "CCCC"], await SaveAsync(engine, session));
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public async Task OnAPageStoredTurned_OnlyTheSelectedTextIsRemoved(int rotate)
    {
        using var engine = CreateEngine();
        var session = await EditSession.OpenAsync(engine, TallFontPage(rotate), cancellationToken: Ct);
        session.ApplyTextEdit(0, (await SelectAsync(engine, session, "BBBB")).ToEdit() with { Text = "" });
        var lines = await SaveAsync(engine, session);
        Assert.Equal(["AAAA", "CCCC"], lines.Order());
    }

    [Fact]
    public async Task AWordInsideALine_ChangesAlone_AndTheRestMakesRoom()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(500, 200).Text("The old report is ready", 40, 60, 12).Text("Second line", 40, 75, 12).Text("Column", 300, 60, 12);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        var run = await SelectAsync(engine, session, "old");
        Assert.Equal("old", run.Text);
        Assert.Equal(["report", "is", "ready"], run.Following.Select(f => f.Text)); // not the column further on

        session.ApplyTextEdit(0, run.ToEdit() with { Text = "completely new" });
        Assert.Equal(["The completely new report is ready", "Column", "Second line"], await SaveAsync(engine, session));
        using (var saved = engine.Open(PathFor("out.pdf")))
        {
            var chars = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).ToList();
            Assert.Equal(300, chars.First(c => c.Text == "C").Bounds.X, 0.5);
            Assert.Equal(40, chars.First(c => c.Text == "T").Bounds.X, 0.5);
        }

        // The line is one again: a selection across the edit takes nothing from other lines.
        Assert.Equal("The completely", (await SelectAsync(engine, session, "The completely")).Text);

        // A second edit on the moved text, then a shorter first word again: nothing doubles or disappears.
        session.ApplyTextEdit(0, (await SelectAsync(engine, session, "ready")).ToEdit() with { Text = "done" });
        session.ApplyTextEdit(0, (await SelectAsync(engine, session, "completely new")).ToEdit() with { Text = "old" });
        Assert.Equal(["The old report is done", "Column", "Second line"], await SaveAsync(engine, session));
    }

    [Fact]
    public async Task SeveralLines_KeepTheirPlaces_AndWhatIsNotSelectedStays()
    {
        using var engine = CreateEngine();
        var pdf = new SyntheticPdf();
        pdf.AddPage(500, 200).Text("Alpha beta gamma", 40, 60, 12).Text("Delta epsilon zeta", 60, 78, 12).Text("Last line", 40, 96, 12);
        var session = await EditSession.OpenAsync(engine, pdf.Save(PathFor("in.pdf")), cancellationToken: Ct);
        var run = await SelectAsync(engine, session, "gammaDelta epsilon");
        Assert.Equal("gamma\nDelta epsilon", run.Text);

        session.ApplyTextEdit(0, run.ToEdit() with { Text = "G\nD" });

        Assert.Equal(["Alpha beta G", "D zeta", "Last line"], await SaveAsync(engine, session));
        using var saved = engine.Open(PathFor("out.pdf"));
        var d = saved.ExtractText(0).Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).First(c => c.Text == "D");
        Assert.Equal(60, d.Bounds.X, 0.5);
        Assert.Equal(78, d.Baseline, 0.5);
    }

    [Fact]
    public void RunIn_TakesTheWordsUnderTheDraggedArea()
    {
        static List<TextChar> Chars(string text, double x, double y) =>
            [.. text.Select((c, i) => new TextChar(c.ToString(), new PdfRect(x + i * 6, y, 6, 10), "Helvetica", 10, TextStyle.None, PdfColor.Black))];
        var page = new PageText(new StructuredTextPage(new PdfSize(600, 800),
            [new TextBlock(default, [new TextLine(default, Chars("one two", 50, 100)), new TextLine(default, Chars("three", 50, 115))])]));
        var run = Assert.IsType<TextRun>(page.RunIn(new PdfRect(72, 98, 60, 14)));
        Assert.Equal("two", run.Text);
        var edit = run.ToEdit(isScan: true);
        Assert.Equal(new PdfRect(74, 100, 18, 10), Assert.Single(edit.Lines).Area);
        Assert.Null(edit.Glyphs);
        Assert.Null(page.RunIn(new PdfRect(300, 300, 10, 10)));
    }
}
