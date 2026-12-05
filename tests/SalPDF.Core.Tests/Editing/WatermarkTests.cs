// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests.Editing;

public sealed class WatermarkLayoutTests
{
    private static readonly PdfSize A4 = new(595, 842);

    private static TextWatermark Mark(WatermarkPosition position = WatermarkPosition.Center, double rotation = 0) =>
        new("CONFIDENTIAL") { Position = position, Rotation = rotation };

    [Fact]
    public void Center_Unrotated_CentresTheTextBox()
    {
        var (size, x, y) = WatermarkLayout.Place(A4, 288, Mark());
        Assert.Equal(48, size);
        Assert.Equal((595 - 288) / 2.0, x, 6);
        Assert.Equal((842 - 48) / 2.0 + 0.75 * 48, y, 6); // baseline 0.75 em below the top of the box
    }

    [Fact]
    public void BottomRight_KeepsTheMargin()
    {
        var (_, x, y) = WatermarkLayout.Place(A4, 288, Mark(WatermarkPosition.BottomRight));
        Assert.Equal(595 - 24 - 288, x, 6);
        Assert.Equal(842 - 24 - 48 + 36, y, 6);
    }

    [Fact]
    public void WideText_IsShrunkToThePageWidth()
    {
        var (size, x, _) = WatermarkLayout.Place(A4, 1094, Mark(WatermarkPosition.TopLeft));
        Assert.Equal(48 * 547 / 1094.0, size, 6);
        Assert.Equal(24, x, 6);
    }

    [Fact]
    public void Rotation_TurnsTheTextAroundTheBoxCentre()
    {
        // 90° clockwise: the baseline runs downwards, starting half the text width above the centre.
        var (_, x, y) = WatermarkLayout.Place(A4, 288, Mark(rotation: 90));
        Assert.Equal(297.5 - 12, x, 6);
        Assert.Equal(421 - 144, y, 6);
    }

    [Theory]
    [InlineData(595, 842, 300)]       // A4: 300 DPI as in 0.28
    [InlineData(100, 100, 864)]       // small page: at least 1200 px wide
    [InlineData(2384, 3370, 128.19)]  // A0: at most 6000 px on the longest edge
    public void FlattenDpi_StaysWithinPixelBounds(double width, double height, double expected) =>
        Assert.Equal(expected, WatermarkLayout.FlattenDpi(new PdfSize(width, height)), 2);

    [Theory]
    [InlineData(0)]
    [InlineData(-45)]
    public void Tiled_CoversTheWholePage(double rotation)
    {
        var (size, starts) = WatermarkLayout.Tile(A4, 288, Mark(rotation: rotation) with { Tiled = true });
        Assert.Equal(48, size);
        Assert.InRange(starts.Count, 8, 60);
        // Copies start near every edge of the page, not in one place that could be cropped away.
        Assert.Contains(starts, s => s.X < 150);
        Assert.Contains(starts, s => s.X > 300);
        Assert.Contains(starts, s => s.Y < 200);
        Assert.Contains(starts, s => s.Y > 650);
    }

    [Fact]
    public void BlankText_IsRejected() => Assert.Throws<ArgumentException>(() => new TextWatermark(" "));
}

public sealed class WatermarkSessionTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-watermark-").FullName;
    private readonly FakeFileEngine _engine = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string PathFor(string name) => Path.Combine(_dir, name);

    // Ported: RemoveWatermarks_RestoresPendingPagesBeforeSave
    [Fact]
    public async Task RemoveWatermarks_RestoresPendingPagesBeforeSave()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2"), cancellationToken: Ct);
        session.ApplyWatermark([0, 1], new TextWatermark("DRAFT") { Opacity = 0.3, Rotation = -30 });

        Assert.True(session.HasWatermark);
        Assert.True(session.IsModified);
        Assert.True(session.RemoveWatermarks());
        Assert.False(session.HasWatermark);
        Assert.All(session.Pages, p => Assert.Null(p.Watermark));
        Assert.False(session.RemoveWatermarks());
    }

    [Fact]
    public async Task ApplyWatermark_WithAnInvalidIndex_ChangesNothing()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2"), cancellationToken: Ct);
        Assert.Throws<ArgumentOutOfRangeException>(() => session.ApplyWatermark([0, 5], new TextWatermark("DRAFT")));
        session.ApplyWatermark([], new TextWatermark("DRAFT"));
        Assert.False(session.HasWatermark);
        Assert.False(session.IsModified);
    }

    [Fact]
    public async Task Save_AppliesTheWatermarkToTheChosenPagesOnly_ThenTheSavedFileHasNonePending()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1", "2", "3"), cancellationToken: Ct);
        session.ApplyWatermark([0], new TextWatermark("SECRET") { Rotation = 0 });
        session.ApplyWatermark([2], new TextWatermark("DRAFT") { Rotation = -45, Flatten = false });

        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        var pages = FakeFileEngine.Read(PathFor("out.pdf")).Pages;
        var expected = WatermarkLayout.Place(new PdfSize(595, 842), FakeFileEngine.TextWidth("SECRET", 48), new TextWatermark("SECRET") { Rotation = 0 });
        Assert.Equal(FormattableString.Invariant($"SECRET@{expected.X:0.##},{expected.Y:0.##},48,0"), pages[0].AddedText);
        Assert.True(pages[0].Flattened);
        Assert.Null(pages[1].AddedText);
        Assert.False(pages[1].Flattened);
        Assert.StartsWith("DRAFT@", pages[2].AddedText, StringComparison.Ordinal);
        Assert.EndsWith(",-45", pages[2].AddedText, StringComparison.Ordinal);
        Assert.False(pages[2].Flattened);
        Assert.False(session.HasWatermark);
    }

    [Fact]
    public async Task Save_TiledWatermark_RepeatsTheTextOverThePage_AndFlattensIt()
    {
        var session = await EditSession.OpenAsync(_engine, FakeFileEngine.Write(PathFor("in.pdf"), "1"), cancellationToken: Ct);
        session.ApplyWatermark([0], new TextWatermark("SECRET") { Tiled = true });
        await session.SaveAsync(PathFor("out.pdf"), cancellationToken: Ct);

        var page = FakeFileEngine.Read(PathFor("out.pdf")).Pages[0];
        var copies = page.AddedText!.Split(';');
        Assert.Equal(WatermarkLayout.Tile(new PdfSize(595, 842), FakeFileEngine.TextWidth("SECRET", 48), new TextWatermark("SECRET") { Tiled = true }).Starts.Count,
            copies.Length);
        Assert.All(copies, c => Assert.StartsWith("SECRET@", c, StringComparison.Ordinal));
        Assert.True(page.Flattened);
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }
}
