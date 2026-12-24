// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.ComponentModel;
using System.Drawing.Printing;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// Windows' own print dialog (<c>PrintDlgEx</c>), the one other programs show: printer, its preferences, pages and copies.
/// It only asks; SalPDF then prints with what was chosen, and the printer's defaults in Windows stay as they are.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class SystemPrintDialog
{
    private const int MostRanges = 32;

    private const uint AllPages = 0x0, PageNumbers = 0x2, NoSelection = 0x4, Collated = 0x10, HidePrintToFile = 0x100000, CurrentPageOnly = 0x400000;
    private const uint GeneralPage = 0xFFFFFFFF; // START_PAGE_GENERAL
    private const uint ResultPrint = 1;
    private const uint Movable = 0x2; // GMEM_MOVEABLE

    public static Task<SystemPrintChoice?> ShowAsync(SystemPrintStart start, nint owner) =>
        StaThread.RunAsync("Windows print dialog", () => Show(start, owner));

    private static unsafe SystemPrintChoice? Show(SystemPrintStart start, nint owner)
    {
        var settings = new PrinterSettings();
        if (start.PrinterName is { } name) settings.PrinterName = name;
        if (!settings.IsValid) throw new InvalidOperationException($"Printer not found: {start.PrinterName}");
        var given = start.Setup is { } setup && PrinterProperties.IsValid(setup.Settings)
            ? (byte[])setup.Settings.Clone()
            : PrinterProperties.Defaults(settings.PrinterName);
        PrinterProperties.SetCopies(given, start.Copies);

        var ranges = stackalloc PageSpan[MostRanges];
        var count = start.Ranges.Count <= MostRanges ? start.Ranges.Count : 0;
        for (var i = 0; i < count; i++) ranges[i] = new PageSpan { First = (uint)start.Ranges[i].First, Last = (uint)start.Ranges[i].Last };
        var dialog = new PrintDialogData
        {
            Size = (uint)sizeof(PrintDialogData),
            Owner = owner != 0 ? owner : GetDesktopWindow(), // the dialog refuses to open without an owner
            Mode = ToGlobal(given),
            Names = settings.GetHdevnames(),
            Flags = (count > 0 ? PageNumbers : AllPages) | NoSelection | Collated | HidePrintToFile,
            RangeCount = (uint)count,
            MostRanges = MostRanges,
            Ranges = (nint)ranges,
            FirstPage = 1,
            LastPage = (uint)Math.Max(1, start.PageCount),
            Copies = (uint)Math.Clamp(start.Copies, 1, 999),
            StartPage = GeneralPage,
        };
        try
        {
            var answer = PrintDlgEx(&dialog);
            if (answer < 0) throw new Win32Exception(answer);
            if (dialog.Result != ResultPrint) return null;
            settings.SetHdevnames(dialog.Names);
            var chosen = FromGlobal(dialog.Mode);
            List<(int First, int Last)> pages = [];
            if ((dialog.Flags & PageNumbers) != 0)
                for (var i = 0; i < Math.Min(dialog.RangeCount, MostRanges); i++) pages.Add(((int)ranges[i].First, (int)ranges[i].Last));
            // Without PD_USEDEVMODECOPIESANDCOLLATE the dialog counts the copies itself.
            return new SystemPrintChoice(settings.PrinterName, new PrinterSetup(chosen, null), (int)Math.Max(1, dialog.Copies),
                (dialog.Flags & Collated) != 0, (dialog.Flags & CurrentPageOnly) != 0, pages);
        }
        finally
        {
            if (dialog.Mode != 0) GlobalFree(dialog.Mode);
            if (dialog.Names != 0) GlobalFree(dialog.Names);
        }
    }

    private static nint ToGlobal(byte[] bytes)
    {
        var handle = GlobalAlloc(Movable, (nuint)bytes.Length);
        if (handle == 0) throw new Win32Exception();
        Marshal.Copy(bytes, 0, GlobalLock(handle), bytes.Length);
        _ = GlobalUnlock(handle);
        return handle;
    }

    private static byte[] FromGlobal(nint handle)
    {
        var bytes = new byte[(int)GlobalSize(handle)];
        Marshal.Copy(GlobalLock(handle), bytes, 0, bytes.Length);
        _ = GlobalUnlock(handle);
        return bytes;
    }

    /// <summary>PRINTPAGERANGE.</summary>
    private struct PageSpan
    {
        public uint First, Last;
    }

    /// <summary>PRINTDLGEXW, as 64-bit Windows lays it out.</summary>
    private struct PrintDialogData
    {
        public uint Size;
        public nint Owner;
        public nint Mode;
        public nint Names;
        public nint DeviceContext;
        public uint Flags;
        public uint Flags2;
        public uint Exclusions;
        public uint RangeCount;
        public uint MostRanges;
        public nint Ranges;
        public uint FirstPage;
        public uint LastPage;
        public uint Copies;
        public nint Instance;
        public nint Template;
        public nint Callback;
        public uint PropertyPageCount;
        public nint PropertyPages;
        public uint StartPage;
        public uint Result;
    }

    [LibraryImport("comdlg32.dll", EntryPoint = "PrintDlgExW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial int PrintDlgEx(PrintDialogData* dialog);

    [LibraryImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GetDesktopWindow();

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GlobalLock(nint handle);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int GlobalUnlock(nint handle);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nuint GlobalSize(nint handle);

    [LibraryImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial nint GlobalFree(nint handle);
}
