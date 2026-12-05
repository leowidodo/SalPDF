// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SalPDF.Engine;

namespace SalPDF.UI.Services;

internal static class BitmapConvert
{
    /// <summary>
    /// Copies an engine bitmap (straight BGRA, opaque) into an Avalonia bitmap. It always says 96 DPI, so its size in
    /// DIPs is its size in pixels, and the <c>Image</c> showing it scales it to the page's size. A bitmap rendered for a
    /// 125 % display has 1.25 pixels per DIP: given that DPI, <c>Image</c> drew only its top-left 80 %, 1.25 × too large,
    /// and the page looked cut off on the right.
    /// </summary>
    public static WriteableBitmap ToAvalonia(PdfBitmap source)
    {
        var bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var rowBytes = source.Width * 4;
        for (var y = 0; y < source.Height; y++)
            Marshal.Copy(source.Pixels, y * source.Stride, buffer.Address + y * buffer.RowBytes, rowBytes);
        return bitmap;
    }
}
