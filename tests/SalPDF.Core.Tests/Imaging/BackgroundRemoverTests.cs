// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Imaging;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests.Imaging;

public sealed class BackgroundRemoverTests
{
    /// <summary>100 x 100 white, with a red ring (radius 20 to 35) whose middle is white too.</summary>
    private static PdfBitmap Ring()
    {
        var pixels = new byte[100 * 100 * 4];
        for (var y = 0; y < 100; y++)
            for (var x = 0; x < 100; x++)
            {
                var r = Math.Sqrt((x - 50) * (x - 50) + (y - 50) * (y - 50));
                var ring = r is >= 20 and <= 35;
                var i = (y * 100 + x) * 4;
                pixels[i] = ring ? (byte)30 : (byte)252;
                pixels[i + 1] = ring ? (byte)30 : (byte)250;
                pixels[i + 2] = ring ? (byte)210 : (byte)255;
                pixels[i + 3] = 255;
            }
        return new PdfBitmap(100, 100, 400, pixels);
    }

    private static byte Alpha(PdfBitmap image, int x, int y) => image.Pixels[y * image.Stride + x * 4 + 3];

    [Fact]
    public void TheEdgeColour_IsTheBackground()
    {
        Assert.Equal(new PdfColor(255, 250, 252), BackgroundRemover.FindBackground(Ring()));
    }

    [Fact]
    public void TheBackground_GoesFromTheEdgesInwards_AndTheRingStays()
    {
        var result = BackgroundRemover.Remove(Ring());

        Assert.Equal(0, Alpha(result, 2, 2));
        Assert.Equal(0, Alpha(result, 98, 50));
        Assert.Equal(255, Alpha(result, 50, 22)); // the ring
        Assert.Equal(255, Alpha(result, 50, 50)); // the middle does not touch the edge
        Assert.Equal(210, result.Pixels[(22 * 100 + 50) * 4 + 2]);
    }

    [Fact]
    public void Everywhere_AlsoClearsTheMiddle()
    {
        var result = BackgroundRemover.Remove(Ring(), everywhere: true);

        Assert.Equal(0, Alpha(result, 50, 50));
        Assert.Equal(255, Alpha(result, 50, 22));
    }

    [Fact]
    public void AnImageWithoutBackground_IsLeftAsItIs()
    {
        var clear = new PdfBitmap(4, 4, 16, new byte[64]);
        Assert.Same(clear, BackgroundRemover.Remove(clear));
    }
}
