// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Headless.XUnit;
using Avalonia.Platform;
using SalPDF.Core.Editing;
using SalPDF.Core.Fonts;
using SalPDF.Engine;
using SalPDF.Engine.MuPdf;
using SkiaSharp;
using Xunit;
using static SalPDF.UI.Tests.TestSupport;

namespace SalPDF.UI.Tests;

/// <summary>
/// Edited text keeps the original font and size, like a Word document's embedded subset font, and the editor shows
/// exactly the original text (a date with a non-breaking hyphen stays whole).
/// </summary>
public sealed class OriginalFontEditTests(ITestOutputHelper output)
{
    private const string Date = "05‑12‑2026";

    /// <summary>A PDF made by Skia with an embedded subset of the Inter font (OFL, shipped with Avalonia).</summary>
    private static string EmbeddedFontPdf(TempFolder temp)
    {
        using var data = SKData.Create(AssetLoader.Open(InterRegular()));
        using var typeface = SKTypeface.FromData(data);
        var path = Path.Combine(temp.Path, "embedded.pdf");
        using (var stream = File.Create(path))
        using (var document = SKDocument.CreatePdf(stream))
        {
            var canvas = document.BeginPage(595, 842);
            using var font = new SKFont(typeface, 14);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            canvas.DrawText($"Tanggal: {Date}", 72, 100, font, paint);
            canvas.DrawText("Nomor 6 dari 9", 72, 140, font, paint);
            document.EndPage();
            document.Close();
        }
        return path;
    }

    private static Uri InterRegular()
    {
        var fonts = AssetLoader.GetAssets(new Uri("avares://Avalonia.Fonts.Inter/Assets"), null)
            .Where(u => u.AbsolutePath.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || u.AbsolutePath.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
            .ToList();
        return fonts.FirstOrDefault(u => u.AbsolutePath.Contains("Regular", StringComparison.OrdinalIgnoreCase)) ?? fonts[0];
    }

    [AvaloniaFact]
    public void RealEngine_EditKeepsTheEmbeddedFont_OrFallsBackWhenACharacterIsMissing()
    {
        if (!MuPdfEngine.IsAvailable)
        {
            Assert.False(Environment.GetEnvironmentVariable("SALPDF_REQUIRE_MUPDF") == "1", "salpdf_mupdf missing");
            Assert.Skip("Native salpdf_mupdf library not found.");
        }
        using var temp = new TempFolder();
        var source = EmbeddedFontPdf(temp);
        using var engine = new MuPdfEngine();

        TextRun run;
        using (var document = engine.Open(source))
        {
            var page = document.ExtractText(0);
            run = TextRuns.At(page, 150, 95) ?? throw new InvalidOperationException("no run at the date");
            output.WriteLine($"run '{run.Text}' font {run.FontName} size {run.FontSize}");
        }
        Assert.Equal($"Tanggal: {Date}", run.Text); // exactly what the page shows
        Assert.Equal(14, run.FontSize, 0.2);
        Assert.NotNull(run.FontName);

        string Edited(string text, out IReadOnlyList<TextChar> chars)
        {
            using var document = engine.Open(source);
            TextEditor.Apply(document, 0, [run.ToEdit() with { Text = text }], flatten: false);
            var output = Path.Combine(temp.Path, $"edited-{Guid.NewGuid():N}.pdf");
            document.Save(output, new PdfSaveOptions());
            using var saved = engine.Open(output);
            var page = saved.ExtractText(0);
            chars = [.. page.Blocks.SelectMany(b => b.Lines).SelectMany(l => l.Chars).Where(c => c.Bounds.Y < 110)];
            return string.Concat(chars.Select(c => c.Text));
        }

        // Every character is on the page already: the new date is set in the original font and can be found again.
        var kept = Edited($"Tanggal: 06‑12‑2026", out var keptChars);
        output.WriteLine($"kept: '{kept}' fonts {string.Join(", ", keptChars.Select(c => c.FontName).Distinct())}");
        Assert.Contains("06‑12‑2026", kept, StringComparison.Ordinal);
        Assert.All(keptChars.Where(c => c.Text.Trim().Length > 0), c => Assert.Equal(run.FontName, c.FontName));
        Assert.All(keptChars.Where(c => c.Text.Trim().Length > 0), c => Assert.Equal(14, c.FontSize, 0.2));

        // "Z" is not in the page's subset: a standard face sets the text, the hyphens become plain ones (not '?').
        var fallback = Edited("Zona 05‑12", out var fallbackChars);
        output.WriteLine($"fallback: '{fallback}' fonts {string.Join(", ", fallbackChars.Select(c => c.FontName).Distinct())}");
        Assert.Contains("Zona 05-12", fallback, StringComparison.Ordinal);
        Assert.Equal("Helvetica", fallbackChars.First(c => c.Text == "Z").FontName); // the standard face closest to Inter
        Assert.NotEqual(run.FontName, fallbackChars.First(c => c.Text == "Z").FontName);

        // With the same font installed on this computer its missing characters come from there.
        var folder = Directory.CreateDirectory(Path.Combine(temp.Path, "fonts")).FullName;
        using (var data = SKData.Create(AssetLoader.Open(InterRegular())))
            File.WriteAllBytes(Path.Combine(folder, "inter.ttf"), data.ToArray());
        var before = FontCatalog.Current;
        try
        {
            FontCatalog.Current = new FontCatalog([folder]);
            Assert.Contains("Zona 05‑12", Edited("Zona 05‑12", out var installedChars), StringComparison.Ordinal);
            Assert.All(installedChars.Where(c => c.Text.Trim().Length > 0), c => Assert.Equal(FontNames.Family(run.FontName!), FontNames.Family(c.FontName)));
        }
        finally
        {
            FontCatalog.Current = before;
        }
    }

    [AvaloniaFact]
    public async Task Editor_OffersTheOriginalFontFirst_AndDropsItForAnotherStyle()
    {
        using var temp = new TempFolder();
        var (_, viewModel) = Show(() => new FakeEngine(1));
        await viewModel.OpenPathAsync(temp.File("doc.pdf"));
        var document = viewModel.SelectedDocument!;
        var page = document.Pages[0];
        document.IsEditTool = true;
        var k = page.PointsToDip;
        await document.BeginTextEditAsync(page, new Avalonia.Point(80 * k, 105 * k)); // "Page 1 hello", set in "Helvetica"
        var editor = document.Editor!;

        Assert.Equal("Helvetica", editor.OriginalFamily);
        Assert.Equal(4, editor.FontChoices.Count);
        Assert.True(editor.UsesOriginalFont);
        Assert.Equal("Helvetica", editor.FontFamily.FamilyNames.PrimaryFamilyName);
        Assert.Equal("Helvetica", editor.Build().OriginalFont);

        editor.Bold = true; // the font has no bold of its own: a standard bold face sets the text
        Assert.False(editor.UsesOriginalFont);
        Assert.Null(editor.Build().OriginalFont);
        editor.Bold = false;
        editor.FontChoice = 2; // Serif
        Assert.Equal(StandardFont.Times, editor.Build().Font);
        Assert.Null(editor.Build().OriginalFont);
        await viewModel.DisposeAsync();
    }
}
