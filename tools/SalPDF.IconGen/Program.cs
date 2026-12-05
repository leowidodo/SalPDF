// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Buffers.Binary;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;

// Renders the SalPDF logo (the "Logo" DrawingImage in src/SalPDF.UI/Assets/Brand.axaml) to the icon files:
//   src/SalPDF.UI/Assets/salpdf.ico      Windows executable, installer and window icon (16–256 px)
//   src/SalPDF.UI/Assets/salpdf-256.png  Linux window and AppImage icon
//   packaging/icons/salpdf.icns          macOS application icon (16–1024 px)
// Usage: dotnet run --project tools/SalPDF.IconGen -- <repository root>
var root = Path.GetFullPath(args.Length > 0 ? args[0] : ".");
AppBuilder.Configure<Application>()
    .UseSkia()
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

var brand = (ResourceDictionary)AvaloniaXamlLoader.Load(new Uri("avares://SalPDF.UI/Assets/Brand.axaml"));
var logo = (IImage)brand["Logo"]!;

byte[] Png(int size)
{
    // The drawing's bounds are the tile (16–240 of 256 units): keep that margin around it.
    var margin = size / 16.0;
    var frame = new Border { Width = size, Height = size, Padding = new Thickness(margin), Child = new Image { Source = logo, Stretch = Stretch.Uniform } };
    frame.Measure(new Size(size, size));
    frame.Arrange(new Rect(0, 0, size, size));
    using var bitmap = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96));
    bitmap.Render(frame);
    using var stream = new MemoryStream();
    bitmap.Save(stream, new PngBitmapEncoderOptions());
    return stream.ToArray();
}

// ICO with PNG entries (Windows Vista and later).
int[] icoSizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];
var images = icoSizes.Select(Png).ToList();
using (var ico = new MemoryStream())
{
    var header = new byte[6 + 16 * images.Count];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)images.Count);
    var offset = header.Length;
    for (var i = 0; i < images.Count; i++)
    {
        var entry = header.AsSpan(6 + 16 * i, 16);
        entry[0] = entry[1] = (byte)(icoSizes[i] >= 256 ? 0 : icoSizes[i]);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], 32);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], (uint)images[i].Length);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], (uint)offset);
        offset += images[i].Length;
    }
    ico.Write(header);
    foreach (var image in images) ico.Write(image);
    Write(Path.Combine(root, "src", "SalPDF.UI", "Assets", "salpdf.ico"), ico.ToArray());
}

Write(Path.Combine(root, "src", "SalPDF.UI", "Assets", "salpdf-256.png"), Png(256));

// ICNS with PNG entries: (type, pixel size).
(string Type, int Size)[] icns = [("icp4", 16), ("icp5", 32), ("icp6", 64), ("ic07", 128), ("ic08", 256), ("ic09", 512), ("ic10", 1024),
    ("ic11", 32), ("ic12", 64), ("ic13", 256), ("ic14", 512)];
using (var mac = new MemoryStream())
{
    var entries = icns.Select(e => (e.Type, Data: Png(e.Size))).ToList();
    var total = 8 + entries.Sum(e => 8 + e.Data.Length);
    var head = new byte[8];
    "icns"u8.CopyTo(head);
    BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(4), (uint)total);
    mac.Write(head);
    foreach (var (type, data) in entries)
    {
        var entry = new byte[8];
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(entry, 0);
        BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(4), (uint)(8 + data.Length));
        mac.Write(entry);
        mac.Write(data);
    }
    Write(Path.Combine(root, "packaging", "icons", "salpdf.icns"), mac.ToArray());
}

static void Write(string path, byte[] data)
{
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, data);
    Console.WriteLine($"{path} ({data.Length:N0} bytes)");
}
