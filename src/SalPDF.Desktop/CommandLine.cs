// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;
using SalPDF.Conversion.Text;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>SalPDF without its window, for scripts: <c>SalPDF extract-text …</c> (<see cref="ExtractTextCommand"/>).</summary>
internal static partial class CommandLine
{
    /// <summary>Whether <paramref name="args"/> is a command (not files to open).</summary>
    public static bool IsCommand(string[] args) => args.Length > 0 && args[0] is ExtractTextCommand.Name;

    public static int Run(string[] args)
    {
        if (OperatingSystem.IsWindows()) AttachToConsole();
        using var standardOutput = Console.OpenStandardOutput();
        return ExtractTextCommand.Run(args[1..], Console.Out, Console.Error, standardOutput, () => new Engine.MuPdf.MuPdfEngine(),
            () => OcrData.Find(OcrDirectory()));
    }

    /// <summary>The Tesseract files shipped next to the executable, or SALPDF_TESSDATA for a development run.</summary>
    internal static string? OcrDirectory() => Directory.Exists(Path.Combine(AppContext.BaseDirectory, "tessdata"))
        ? Path.Combine(AppContext.BaseDirectory, "tessdata")
        : Environment.GetEnvironmentVariable("SALPDF_TESSDATA");

    /// <summary>SalPDF is a window application: write to the console of the command prompt that started it, if any.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void AttachToConsole()
    {
        // Redirected output (a pipe or a file) already works and must not be replaced.
        if (Console.IsOutputRedirected) return;
        if (!AttachConsole(AttachParentProcess)) return;
        Console.SetOut(new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true });
        Console.SetError(new StreamWriter(Console.OpenStandardError()) { AutoFlush = true });
    }

    private const int AttachParentProcess = -1;

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);
}
