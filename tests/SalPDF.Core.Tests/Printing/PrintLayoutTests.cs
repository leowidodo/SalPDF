// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using SalPDF.Core.Printing;
using SalPDF.Engine;
using Xunit;

namespace SalPDF.Core.Tests.Printing;

public sealed class PrintLayoutTests
{
    private static readonly PaperInfo s_a4 = new(595, 842, new PdfRect(12, 12, 571, 818));

    [Fact]
    public void ActualSize_OnPaperOfThatSize_MovesNothing() =>
        Assert.Equal(new PdfRect(0, 0, 595, 842), PrintLayout.Place(new PdfSize(595, 842), s_a4, PrintSizing.ActualSize));

    [Fact]
    public void Fit_StaysInsideThePrintableArea_AndIsCentred()
    {
        var place = PrintLayout.Place(new PdfSize(595, 842), s_a4, PrintSizing.Fit);
        Assert.Equal(571, place.Width, 6);
        Assert.Equal(12, place.X, 6);
        Assert.Equal((842 - place.Height) / 2, place.Y, 6);
        Assert.True(place.Y >= 12);
        Assert.Equal(2, PrintLayout.Scale(new PdfSize(200, 409), s_a4, PrintSizing.Fit), 6); // also larger
    }

    [Fact]
    public void Percent_IsOfTheActualSize()
    {
        var place = PrintLayout.Place(new PdfSize(200, 100), s_a4, PrintSizing.Percent, 150);
        Assert.Equal(new PdfRect((595 - 300) / 2.0, (842 - 150) / 2.0, 300, 150), place);
    }

    [Fact]
    public void SameSize_IgnoresOrientationAndRounding_ButNotLetter()
    {
        Assert.True(PrintLayout.IsSameSize(new PdfSize(595.32, 841.92), s_a4));
        Assert.True(PrintLayout.IsSameSize(new PdfSize(842, 595), s_a4));
        Assert.False(PrintLayout.IsSameSize(new PdfSize(612, 792), s_a4));
    }

    [Fact]
    public void CutOff_OnlyWhenThePageLeavesThePaper()
    {
        Assert.False(PrintLayout.IsCutOff(new PdfSize(595, 842), s_a4, PrintSizing.ActualSize));
        Assert.True(PrintLayout.IsCutOff(new PdfSize(842, 1191), s_a4, PrintSizing.ActualSize));
        Assert.False(PrintLayout.IsCutOff(new PdfSize(842, 1191), s_a4, PrintSizing.Fit));
        Assert.True(PrintLayout.IsCutOff(new PdfSize(595, 842), s_a4, PrintSizing.Percent, 110));
    }

    [Fact]
    public void ToGray_LeavesTheGivenPictureAlone()
    {
        var picture = new PdfBitmap(2, 1, 8, [0, 0, 255, 255, 255, 255, 255, 255]); // red, white
        var gray = PrintLayout.ToGray(picture);
        Assert.Equal([77, 77, 77, 255, 255, 255, 255, 255], gray.Pixels);
        Assert.Equal(255, picture.Pixels[2]);
    }
}
