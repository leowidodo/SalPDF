// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// The printer driver's own "Printing preferences" window (paper, tray, both sides, colour, quality). The choices come
/// back as the driver's settings block (DEVMODE) and count for SalPDF's print only: the printer's defaults in Windows
/// stay as they are.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class PrinterProperties
{
    // DEVMODEW: the offsets of the fields used here, after the 64 bytes of the device name.
    private const int SizeOffset = 68;
    private const int DriverExtraOffset = 70;
    private const int FieldsOffset = 72;
    private const int OrientationOffset = 76;
    private const int CopiesOffset = 86;
    private const int SmallestSize = 88;
    private const uint OrientationField = 0x1;
    private const uint CopiesField = 0x100;
    private const short LandscapeValue = 2;

    private const uint ModeCopyOut = 2;
    private const uint ModePrompt = 4;
    private const uint ModeCopyIn = 8;
    private const int Accepted = 1; // IDOK

    /// <summary>
    /// Shows the window over <paramref name="owner"/> and waits for it; <c>null</c> when it was cancelled. Runs on a
    /// thread of its own (some drivers need COM's single-threaded apartment), so SalPDF keeps drawing behind it.
    /// </summary>
    public static Task<PrinterSetup?> ShowAsync(string printerName, PrinterSetup? current, int copies, nint owner)
    {
        var result = new TaskCompletionSource<PrinterSetup?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(Show(printerName, current, copies, owner)); }
#pragma warning disable CA1031 // Handed to the caller, which shows it.
            catch (Exception ex) { result.SetException(ex); }
#pragma warning restore CA1031
        })
        { IsBackground = true, Name = "Printer properties" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static PrinterSetup? Show(string printerName, PrinterSetup? current, int copies, nint owner) =>
        WithPrinter(printerName, printer =>
        {
            var start = current is null ? Read(printer, printerName) : (byte[])current.Settings.Clone();
            SetCopies(start, copies);
            var chosen = Call(printer, printerName, start, ModePrompt | ModeCopyIn | ModeCopyOut, owner);
            return chosen is null ? null : new PrinterSetup(chosen, CopiesOf(chosen));
        });

    /// <summary>The printer's settings as Windows has them for this user.</summary>
    public static byte[] Defaults(string printerName) => WithPrinter(printerName, printer => Read(printer, printerName));

    /// <summary>Landscape as chosen in the driver's window, or <c>null</c> when the driver has no orientation.</summary>
    public static bool? IsLandscape(byte[] settings) =>
        IsValid(settings) && (BitConverter.ToUInt32(settings, FieldsOffset) & OrientationField) != 0
            ? BitConverter.ToInt16(settings, OrientationOffset) == LandscapeValue
            : null;

    internal static bool IsValid(byte[] settings) =>
        settings.Length >= SmallestSize
        && BitConverter.ToUInt16(settings, SizeOffset) >= SmallestSize
        && BitConverter.ToUInt16(settings, SizeOffset) + BitConverter.ToUInt16(settings, DriverExtraOffset) <= settings.Length;

    internal static int? CopiesOf(byte[] settings) =>
        IsValid(settings) && (BitConverter.ToUInt32(settings, FieldsOffset) & CopiesField) != 0
            ? Math.Max(1, (int)BitConverter.ToInt16(settings, CopiesOffset))
            : null;

    internal static void SetCopies(byte[] settings, int copies)
    {
        // Only where the driver counts copies itself; the others would not know the field.
        if (CopiesOf(settings) is null) return;
        BitConverter.TryWriteBytes(settings.AsSpan(CopiesOffset), (short)Math.Clamp(copies, 1, short.MaxValue));
    }

    private static byte[] Read(nint printer, string printerName) =>
        Call(printer, printerName, null, ModeCopyOut, 0) ?? throw new Win32Exception();

    private static byte[]? Call(nint printer, string printerName, byte[]? input, uint mode, nint owner)
    {
        var size = DocumentProperties(owner, printer, printerName, 0, 0, 0);
        if (size <= 0) throw new Win32Exception();
        // The driver reads as much as its own size, whatever the input's header says.
        var given = new byte[Math.Max(size, input?.Length ?? 0)];
        input?.CopyTo(given, 0);
        var output = new byte[given.Length];
        int answer;
        unsafe
        {
            fixed (byte* source = given)
            fixed (byte* target = output)
                answer = DocumentProperties(owner, printer, printerName, (nint)target, input is null ? 0 : (nint)source, mode);
        }
        if (answer < 0) throw new Win32Exception();
        return (mode & ModePrompt) != 0 && answer != Accepted ? null : output;
    }

    private static T WithPrinter<T>(string printerName, Func<nint, T> use)
    {
        if (!OpenPrinter(printerName, out var printer, 0)) throw new Win32Exception();
        try { return use(printer); }
        finally { ClosePrinter(printer); }
    }

    [LibraryImport("winspool.drv", EntryPoint = "OpenPrinterW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenPrinter(string name, out nint printer, nint defaults);

    [LibraryImport("winspool.drv", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ClosePrinter(nint printer);

    [LibraryImport("winspool.drv", EntryPoint = "DocumentPropertiesW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int DocumentProperties(nint owner, nint printer, string deviceName, nint output, nint input, uint mode);
}
