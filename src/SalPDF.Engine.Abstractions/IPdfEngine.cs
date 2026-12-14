// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>
/// Entry point of a PDF engine adapter (MuPDF, PDFium, ...). Adapters live in their own
/// projects because they carry native code; everything above this interface stays OS-neutral.
/// </summary>
public interface IPdfEngine : IDisposable
{
    /// <summary>Short engine name, for example <c>mupdf</c>.</summary>
    string Name { get; }

    /// <summary>Exact engine version, recorded in benchmark toolchain metadata.</summary>
    string Version { get; }

    PdfEngineCapabilities Capabilities { get; }

    /// <summary>Opens a document (PDF or a supported image). Throws <see cref="PdfPasswordException"/>
    /// when a password is required or wrong.</summary>
    IPdfDocument Open(string path, string? password = null);

    /// <summary>Like <see cref="Open(string, string?)"/>; a reflowable document (EPUB) is laid out with
    /// <paramref name="layout"/> before it is returned. Null keeps the engine's own layout.</summary>
    IPdfDocument Open(string path, string? password, ReflowLayout? layout)
    {
        var document = Open(path, password);
        try
        {
            if (layout is not null && document.IsReflowable) document.Layout(layout);
            return document;
        }
        catch
        {
            document.Dispose();
            throw;
        }
    }

    /// <summary>Creates an empty PDF document.</summary>
    IPdfDocument CreateEmpty();
}

[Flags]
public enum PdfEngineCapabilities
{
    None = 0,
    Render = 1 << 0,
    StructuredText = 1 << 1,
    PageEditing = 1 << 2,
    Encryption = 1 << 3,
    Redaction = 1 << 4,
    ContentInsertion = 1 << 5,
    ImageDocuments = 1 << 6,
    Metadata = 1 << 7,
    ImageAndPathExtraction = 1 << 8,
    Ocr = 1 << 9,
}

public class PdfEngineException : Exception
{
    public PdfEngineException() { }
    public PdfEngineException(string message) : base(message) { }
    public PdfEngineException(string message, Exception inner) : base(message, inner) { }
}

public sealed class PdfPasswordException : PdfEngineException
{
    public PdfPasswordException() : base("The document requires a valid password.") { }
    public PdfPasswordException(string message) : base(message) { }
    public PdfPasswordException(string message, Exception inner) : base(message, inner) { }
}
