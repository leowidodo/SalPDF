// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace SalPDF.Engine.MuPdf;

/// <summary>
/// Locates the native MuPDF binding library (mupdfcsharp + libmupdf + libmupdfcpp) next to the app.
/// The SWIG output hard-codes the Linux file name ("mupdfcsharp.so"), so the resolver maps it per OS.
/// </summary>
public static class MuPdfNative
{
    private static readonly string[] Candidates = OperatingSystem.IsWindows()
        ? ["mupdfcsharp.dll"]
        : OperatingSystem.IsMacOS()
            ? ["mupdfcsharp.so", "libmupdfcsharp.dylib", "mupdfcsharp.dylib"]
            : ["mupdfcsharp.so", "libmupdfcsharp.so"];

    private static IntPtr _handle;
    private static string? _loadError;

    /// <summary>True when the binding was compiled in (SALPDF_MUPDF) and its native library loads.</summary>
    public static bool IsAvailable => CompiledIn && TryLoad();

    /// <summary>Why <see cref="IsAvailable"/> is false.</summary>
    public static string UnavailableReason => !CompiledIn
        ? "MuPDF bindings were not compiled in: no native/build/<rid>/mupdf.cs (run native/build-mupdf-*.sh)."
        : _loadError ?? "";

#if SALPDF_MUPDF
    private static bool CompiledIn => true;

#pragma warning disable CA2255 // The resolver must be registered before the SWIG static constructor runs.
    [ModuleInitializer]
    internal static void Register() =>
        NativeLibrary.SetDllImportResolver(typeof(global::mupdf.mupdf).Assembly, Resolve);
#pragma warning restore CA2255

    private static IntPtr Resolve(string name, Assembly assembly, DllImportSearchPath? searchPath) =>
        name.StartsWith("mupdf", StringComparison.Ordinal) && TryLoad() ? _handle : IntPtr.Zero;
#else
    private static bool CompiledIn => false;
#endif

    private static bool TryLoad()
    {
        if (_handle != IntPtr.Zero) return true;
        var directories = new[]
        {
            AppContext.BaseDirectory,
            Path.Combine(AppContext.BaseDirectory, "runtimes", RuntimeInformation.RuntimeIdentifier, "native"),
        };
        foreach (var directory in directories)
        foreach (var file in Candidates)
        {
            var path = Path.Combine(directory, file);
            if (!File.Exists(path)) continue;
            if (NativeLibrary.TryLoad(path, out var handle))
            {
                _handle = handle;
                return true;
            }
            _loadError = $"Found {path} but it could not be loaded (missing libmupdf/libmupdfcpp next to it?).";
        }
        _loadError ??= $"Native MuPDF binding ({string.Join(", ", Candidates)}) not found in {AppContext.BaseDirectory}.";
        return false;
    }
}
