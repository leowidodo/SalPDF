// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Editing;
using SalPDF.Core.Tests.Editing;
using SalPDF.Core.Viewing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests;

public sealed class PageRenderServiceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("salpdf-render-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RendersOncePerPageAndDpi_AndAppliesTheEditRotation()
    {
        var engine = new FakeFileEngine();
        var source = new PdfSource(FakeFileEngine.Write(Path.Combine(_dir, "a.pdf"), "A", "B"));
        await using var service = new PageRenderService(engine);
        var page = new PageReference(source, 1);

        var upright = await service.RenderAsync(page, 7.2, Token);
        var turned = await service.RenderAsync(page.RotateClockwise(), 7.2, Token);

        Assert.Equal(1, engine.RenderCalls);
        Assert.Equal((60, 85), (upright.Width, upright.Height));
        Assert.Equal((85, 60), (turned.Width, turned.Height));
        Assert.Equal(1, turned.Pixels[(turned.Width - 1) * 4]);             // top-left pixel moved to the top-right
        Assert.Equal(new PdfSize(842, 595), await service.GetPageSizeAsync(page.RotateClockwise(), Token));
        Assert.Equal(1, engine.OpenDocuments);
    }

    [Fact]
    public async Task TextFollowsTheRotation()
    {
        var engine = new FakeFileEngine();
        var source = new PdfSource(FakeFileEngine.Write(Path.Combine(_dir, "a.pdf"), "Hello"));
        await using var service = new PageRenderService(engine);

        var text = await service.GetTextAsync(new PageReference(source, 0, Rotation: 90), Token);

        var c = text.Blocks[0].Lines[0].Chars[0];
        Assert.Equal("H", c.Text);
        Assert.Equal(new PdfRect(842 - 28, 10, 8, 5), c.Bounds);
        Assert.Equal(new PdfSize(842, 595), text.PageSize);
    }

    [Fact]
    public async Task ReleaseClosesTheFileSoItCanBeReplaced_ThenReopens()
    {
        var engine = new FakeFileEngine();
        var path = FakeFileEngine.Write(Path.Combine(_dir, "a.pdf"), "A");
        var source = new PdfSource(path);
        await using var service = new PageRenderService(engine);
        await service.RenderAsync(new PageReference(source, 0), 7.2, Token);

        await service.ReleaseAsync(path);
        Assert.Equal(0, engine.OpenDocuments);

        await service.RenderAsync(new PageReference(source, 0), 7.2, Token);
        Assert.Equal(2, engine.RenderCalls); // the cache was dropped with the file
        Assert.Equal(1, engine.OpenDocuments);
    }

    [Fact]
    public async Task AFileThatIsHeld_StaysClosed_AndWhatIsAskedOfItWaits()
    {
        var engine = new FakeFileEngine();
        var path = FakeFileEngine.Write(Path.Combine(_dir, "a.pdf"), "A");
        var page = new PageReference(new PdfSource(path), 0);
        await using var service = new PageRenderService(engine);
        await service.RenderAsync(page, 7.2, Token);

        Task<PdfBitmap> drawn;
        using (await service.HoldAsync(path))
        {
            drawn = service.RenderAsync(page, 7.2, Token);
            await Task.Delay(50, Token);
            Assert.Equal(0, engine.OpenDocuments);
            Assert.False(drawn.IsCompleted);
        }
        await drawn;
        Assert.Equal(1, engine.OpenDocuments);
    }

    [Fact]
    public async Task RetainClosesSourcesNoPageUses()
    {
        var engine = new FakeFileEngine();
        var a = new PdfSource(FakeFileEngine.Write(Path.Combine(_dir, "a.pdf"), "A"));
        var b = new PdfSource(FakeFileEngine.Write(Path.Combine(_dir, "b.pdf"), "B"));
        await using var service = new PageRenderService(engine);
        await service.GetPageSizeAsync(new PageReference(a, 0), Token);
        await service.GetPageSizeAsync(new PageReference(b, 0), Token);

        await service.RetainAsync([b]);

        Assert.Equal(1, engine.OpenDocuments);
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void FourQuarterTurnsGiveTheSameBitmap(int degrees)
    {
        var pixels = Enumerable.Range(0, 2 * 3 * 4).Select(i => (byte)i).ToArray();
        var bitmap = new PdfBitmap(2, 3, 8, pixels);
        var turned = bitmap;
        for (var i = 0; i < 4; i++) turned = PageGeometry.Rotate(turned, degrees);
        Assert.Equal(pixels, turned.Pixels);
    }
}
