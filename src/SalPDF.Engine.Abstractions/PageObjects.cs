// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

namespace SalPDF.Engine;

/// <summary>A point in PDF points, origin at the top-left corner of the page as displayed.</summary>
public readonly record struct PdfPoint(double X, double Y);

/// <summary>An object SalPDF put on a page (text box, image, shape), kept as an annotation so that it can be edited again.</summary>
/// <param name="Name">The annotation's unique name (/NM).</param>
/// <param name="Bounds">The annotation's rectangle on the page as displayed.</param>
/// <param name="Data">SalPDF's description of the object (JSON).</param>
public sealed record PdfPageObject(string Name, PdfRect Bounds, string Data);

/// <summary>Text the engine lays out (HTML with a user style sheet), for the appearance of an object. The style sheet
/// refers to <see cref="Fonts"/> by name (<c>@font-face { src: url("f0.ttf") }</c>).</summary>
public sealed record PdfTextLayout(string Html, string StyleSheet, IReadOnlyDictionary<string, byte[]> Fonts);

/// <summary>An object as <see cref="IPdfDocument.PutPageObject"/> writes it: an annotation of <see cref="Subtype"/>
/// (FreeText, Square, Circle, Polygon, Line, Stamp) whose appearance is the box of <see cref="Bounds"/> painted by
/// <see cref="Operations"/>: PDF content operators in the box (origin bottom-left, y up, upright as displayed) that can
/// use <c>/Im0 Do</c> (<see cref="Image"/>, or the image of the object <see cref="ImageOf"/> on the same page),
/// <c>/GS0 gs</c> (<see cref="Opacity"/> when below 1) and <c>/Text0 Do</c> (<see cref="Text"/> laid out in
/// <see cref="TextArea"/>, box coordinates from the top-left). The rest describes the object to other PDF readers.</summary>
public sealed record PdfObjectAppearance
{
    public required string Subtype { get; init; }

    public required string Name { get; init; }

    public required PdfRect Bounds { get; init; }

    public required string Data { get; init; }

    /// <summary>The object's text, or a short description, for other readers and screen readers.</summary>
    public string? Contents { get; init; }

    /// <summary>The default appearance string of a FreeText annotation (<c>/Helv 12 Tf 0 0 0 rg</c>).</summary>
    public string? DefaultAppearance { get; init; }

    public PdfColor? Stroke { get; init; }

    public PdfColor? Fill { get; init; }

    public double StrokeWidth { get; init; }

    /// <summary>The corners of a Polygon, the two ends of a Line (page as displayed).</summary>
    public IReadOnlyList<PdfPoint>? Points { get; init; }

    public string Operations { get; init; } = "";

    public double Opacity { get; init; } = 1;

    /// <summary>An image file (PNG, JPEG, ...); a JPEG is stored as it is.</summary>
    public byte[]? Image { get; init; }

    public string? ImageOf { get; init; }

    public PdfTextLayout? Text { get; init; }

    public PdfRect TextArea { get; init; }
}

/// <summary>Which annotations a page copied into another document keeps.</summary>
public enum PdfAnnotationCopy
{
    /// <summary>None: only the page's content.</summary>
    None = 0,

    /// <summary>All but form fields and links to places inside the source file (a saved edit).</summary>
    All = 1,

    /// <summary>Only the objects SalPDF put on the page (text boxes, pictures, shapes).</summary>
    Objects = 2,

    /// <summary>What a reader sees on the page (stamps, signatures, text boxes, drawings) without links and note icons;
    /// form fields become part of the page's content. A copy to read, as conversion does.</summary>
    Visible = 3,
}
