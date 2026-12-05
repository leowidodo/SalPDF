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
    /// <summary>Copies an engine bitmap (straight BGRA, opaque) into an Avalonia bitmap with the given DPI.</summary>
    public static WriteableBitmap ToAvalonia(PdfBitmap source, double dpi)
    {
        var bitmap = new WriteableBitmap(new PixelSize(source.Width, source.Height), new Vector(dpi, dpi), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using var buffer = bitmap.Lock();
        var rowBytes = source.Width * 4;
        for (var y = 0; y < source.Height; y++)
            Marshal.Copy(source.Pixels, y * source.Stride, buffer.Address + y * buffer.RowBytes, rowBytes);
        return bitmap;
    }
}
