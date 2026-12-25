// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using Avalonia.Media;

namespace SalPDF.UI.Views;

/// <summary>
/// The toolbar icons: simple line drawings on a 24 × 24 grid, drawn for this project and stroked in the text colour
/// (<see cref="IconLabel"/>), so they follow the theme and the disabled state.
/// </summary>
public static class Icons
{
    private const string Doc = "M14,3 H7 A2,2 0 0 0 5,5 V19 A2,2 0 0 0 7,21 H17 A2,2 0 0 0 19,19 V8 Z M14,3 V8 H19 ";
    private const string Lens = "M16.5,10.5 A6,6 0 1 1 4.5,10.5 A6,6 0 1 1 16.5,10.5 Z M14.8,14.8 L20,20 ";

    public static Geometry Open { get; } = P("M3,7.5 A1.5,1.5 0 0 1 4.5,6 H9 L11,8 H19.5 A1.5,1.5 0 0 1 21,9.5 V17.5 A1.5,1.5 0 0 1 19.5,19 H4.5 A1.5,1.5 0 0 1 3,17.5 Z");
    public static Geometry Create { get; } = P(Doc + "M12,11 V17 M9,14 H15");
    public static Geometry Save { get; } = P("M5,4 H16 L20,8 V19 A1,1 0 0 1 19,20 H5 A1,1 0 0 1 4,19 V5 A1,1 0 0 1 5,4 Z M8,4 V9 H15 V4 M7,20 V14 H17 V20");
    public static Geometry SaveAs { get; } = P("M5,4 H16 L20,8 V10.5 M11,20 H5 A1,1 0 0 1 4,19 V5 A1,1 0 0 1 5,4 M8,4 V9 H15 V4 M7,20 V14 H11 M14,21 L14.6,18.4 L20,13 L22,15 L16.6,20.4 Z");
    public static Geometry Print { get; } = P("M7,9 V4 H17 V9 M7,17 H5 A2,2 0 0 1 3,15 V11 A2,2 0 0 1 5,9 H19 A2,2 0 0 1 21,11 V15 A2,2 0 0 1 19,17 H17 M7,14 H17 V20 H7 Z");
    public static Geometry Undo { get; } = P("M9,14 L4,9 L9,4 M4,9 H15 A5,5 0 0 1 15,19 H11");
    public static Geometry Redo { get; } = P("M15,14 L20,9 L15,4 M20,9 H9 A5,5 0 0 0 9,19 H13");
    public static Geometry SelectText { get; } = P("M8,4 C10,4 11,5 12,6 C13,5 14,4 16,4 M8,20 C10,20 11,19 12,18 C13,19 14,20 16,20 M12,6 V18 M10,12 H14");
    public static Geometry Hand { get; } = P("M8,13 V5.5 A1.5,1.5 0 0 1 11,5.5 V11 M11,10 V4.5 A1.5,1.5 0 0 1 14,4.5 V11 M14,10.5 V5.5 A1.5,1.5 0 0 1 17,5.5 V12 M17,9.5 A1.5,1.5 0 0 1 20,9.5 V14 A7,7 0 0 1 13,21 H12 A6,6 0 0 1 7,18.5 L4.5,14.5 A1.6,1.6 0 0 1 7.2,12.8 L8,13.8");
    public static Geometry EditText { get; } = P("M4,7 V4 H15 V7 M9.5,4 V18 M7,18 H12 M13.5,21 L14.1,18.4 L19.5,13 L21.5,15 L16.1,20.4 Z");
    public static Geometry Copy { get; } = P("M9,9 H19 A1,1 0 0 1 20,10 V20 A1,1 0 0 1 19,21 H9 A1,1 0 0 1 8,20 V10 A1,1 0 0 1 9,9 Z M5,15 H4.5 A0.5,0.5 0 0 1 4,14.5 V4 A1,1 0 0 1 5,3 H14.5 A0.5,0.5 0 0 1 15,3.5 V5");
    public static Geometry Search { get; } = P(Lens);
    public static Geometry Up { get; } = P("M12,19 V5 M6,11 L12,5 L18,11");
    public static Geometry Down { get; } = P("M12,5 V19 M6,13 L12,19 L18,13");
    public static Geometry RotateLeft { get; } = P("M4,4 V9 H9 M4.6,9 A8,8 0 1 1 6.3,17.7");
    public static Geometry Update { get; } = P("M12,3 V15 M7,10.5 L12,15.5 L17,10.5 M4,16 V20.5 H20 V16");
    public static Geometry RotatePages { get; } = P("M21,3 V8 H16 M20.4,8 A9,9 0 0 0 4,8.5 M8,11 H16 V21 H8 Z M5,13 V19 M19,13 V19");
    public static Geometry RotateRight { get; } = P("M20,4 V9 H15 M19.4,9 A8,8 0 1 0 17.7,17.7");
    public static Geometry Delete { get; } = P("M4,7 H20 M9,7 V4.5 A0.5,0.5 0 0 1 9.5,4 H14.5 A0.5,0.5 0 0 1 15,4.5 V7 M6,7 L7,20 H17 L18,7 M10,11 V16 M14,11 V16");
    public static Geometry MoveUp { get; } = P("M12,20 V7 M7,12 L12,7 L17,12 M5,3.5 H19");
    public static Geometry MoveDown { get; } = P("M12,4 V17 M7,12 L12,17 L17,12 M5,20.5 H19");
    public static Geometry Duplicate { get; } = P("M9,8 H19 A1,1 0 0 1 20,9 V20 A1,1 0 0 1 19,21 H9 A1,1 0 0 1 8,20 V9 A1,1 0 0 1 9,8 Z M5,16 V4 A1,1 0 0 1 6,3 H16 M14,11.5 V17.5 M11,14.5 H17");
    public static Geometry Insert { get; } = P(Doc + "M12,10 V17 M9,14 L12,17 L15,14");
    public static Geometry Extract { get; } = P(Doc + "M12,17 V10 M9,13 L12,10 L15,13");
    public static Geometry Split { get; } = P("M4,4 H10 V20 H4 Z M14,4 H20 V20 H14 Z M12,2 V5 M12,8 V11 M12,14 V17 M12,20 V22");
    public static Geometry Combine { get; } = P("M4,3 H10 V10 H4 Z M14,3 H20 V10 H14 Z M7,10 V12 A2,2 0 0 0 9,14 H15 A2,2 0 0 0 17,12 V10 M12,14 V21 M9.5,18.5 L12,21 L14.5,18.5");
    public static Geometry ExtractText { get; } = P(Doc + "M10,11.5 C8.8,11.5 8.8,12.3 8.8,13.2 C8.8,14 8.4,14.5 7.6,14.5 C8.4,14.5 8.8,15 8.8,15.8 C8.8,16.7 8.8,17.5 10,17.5 M14,11.5 C15.2,11.5 15.2,12.3 15.2,13.2 C15.2,14 15.6,14.5 16.4,14.5 C15.6,14.5 15.2,15 15.2,15.8 C15.2,16.7 15.2,17.5 14,17.5");
    public static Geometry RestructureScan { get; } = P("M4,8 V5 A1,1 0 0 1 5,4 H8 M16,4 H19 A1,1 0 0 1 20,5 V8 M20,16 V19 A1,1 0 0 1 19,20 H16 M8,20 H5 A1,1 0 0 1 4,19 V16 M8,10.5 V8 H16 V10.5 M12,8 V16 M10,16 H14");
    public static Geometry EnhanceScan { get; } = P(Doc + "M11.5,10.5 L12.5,13.5 L15.5,14.5 L12.5,15.5 L11.5,18.5 L10.5,15.5 L7.5,14.5 L10.5,13.5 Z");
    public static Geometry Assistant { get; } = P("M11,3 L12.9,9.1 L19,11 L12.9,12.9 L11,19 L9.1,12.9 L3,11 L9.1,9.1 Z M18.5,15 L19.3,17.2 L21.5,18 L19.3,18.8 L18.5,21 L17.7,18.8 L15.5,18 L17.7,17.2 Z M18,3 L18.5,4.5 L20,5 L18.5,5.5 L18,7 L17.5,5.5 L16,5 L17.5,4.5 Z");
    public static Geometry Key { get; } = P("M20,8.5 A4.5,4.5 0 1 1 11,8.5 A4.5,4.5 0 1 1 20,8.5 Z M12.4,11.6 L4,20 V21 H7 V19 H9 V17 H11 L13.4,14.6 M17,7 V7.1");
    public static Geometry Send { get; } = P("M4,12 L20,4 L16,20 L11.5,13.5 Z M11.5,13.5 L20,4");
    public static Geometry Compress { get; } = P(Doc + "M12,9.5 V13 M9.8,11 L12,13.2 L14.2,11 M12,18.5 V15 M9.8,17 L12,14.8 L14.2,17");
    public static Geometry Word { get; } = P(Doc + "M8.5,11.5 L10,17 L12,13 L14,17 L15.5,11.5");
    public static Geometry PowerPoint { get; } = P(Doc + "M10,17.5 V11.5 H12.6 A1.9,1.9 0 0 1 12.6,15.3 H10");
    public static Geometry Excel { get; } = P(Doc + "M9.5,11.5 L14.5,17.5 M14.5,11.5 L9.5,17.5");
    public static Geometry Images { get; } = P("M4,5 H20 V19 H4 Z M4,16 L9,11 L13,15 L15.5,12.5 L20,17 M16.5,8.5 A1.5,1.5 0 1 1 13.5,8.5 A1.5,1.5 0 1 1 16.5,8.5 Z");
    public static Geometry Lock { get; } = P("M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.5,8 V11 M12,14.5 V16.5");
    public static Geometry Unlock { get; } = P("M6,11 H18 V20 H6 Z M8.5,11 V8 A3.5,3.5 0 0 1 15.2,6.5 M12,14.5 V16.5");
    public static Geometry Watermark { get; } = P("M12,3.5 C12,3.5 6,10 6,14 A6,6 0 0 0 18,14 C18,10 12,3.5 12,3.5 Z M9,14.5 A3,3 0 0 0 12,17.5");
    public static Geometry RemoveWatermark { get; } = P("M12,3.5 C12,3.5 6,10 6,14 A6,6 0 0 0 18,14 C18,10 12,3.5 12,3.5 Z M4,4 L20,20");
    public static Geometry ZoomIn { get; } = P(Lens + "M10.5,7.5 V13.5 M7.5,10.5 H13.5");
    public static Geometry ZoomOut { get; } = P(Lens + "M7.5,10.5 H13.5");
    public static Geometry ActualSize { get; } = P("M4,6 H20 V18 H4 Z M8,10 V14 M12,10.5 V10.6 M12,13.5 V13.6 M16,10 V14");
    public static Geometry FitWidth { get; } = P("M4,5 V19 M20,5 V19 M7,12 H17 M10,9 L7,12 L10,15 M14,9 L17,12 L14,15");
    public static Geometry FitPage { get; } = P("M7,3 H17 A1,1 0 0 1 18,4 V20 A1,1 0 0 1 17,21 H7 A1,1 0 0 1 6,20 V4 A1,1 0 0 1 7,3 Z M9,8 H15 M9,12 H15 M9,16 H13");
    public static Geometry Thumbnails { get; } = P("M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z");
    public static Geometry Smaller { get; } = P("M6,6 H10.5 V10.5 H6 Z M13.5,6 H18 V10.5 H13.5 Z M6,13.5 H10.5 V18 H6 Z M13.5,13.5 H18 V18 H13.5 Z");
    public static Geometry Larger { get; } = P("M4,4 H20 V20 H4 Z M9,12 H15 M12,9 V15");
    public static Geometry Presentation { get; } = P("M3,4 H21 V16 H3 Z M12,16 V20 M8,20 H16 M10,7.5 V12.5 L14.5,10 Z");
    /// <summary>A window whose top band (the ribbon) folds away, and one where it comes back.</summary>
    public static Geometry RibbonHide { get; } = P("M3,6 A2,2 0 0 1 5,4 H19 A2,2 0 0 1 21,6 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z M3,9 H21 M8.5,16 L12,12.5 L15.5,16");
    public static Geometry RibbonShow { get; } = P("M3,6 A2,2 0 0 1 5,4 H19 A2,2 0 0 1 21,6 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z M3,9 H21 M8.5,12.5 L12,16 L15.5,12.5");
    /// <summary>A dashed selection frame (the area tool).</summary>
    public static Geometry SelectArea { get; } = P("M4,7 V4 H7 M10,4 H14 M17,4 H20 V7 M20,10 V14 M20,17 V20 H17 M14,20 H10 M7,20 H4 V17 M4,14 V10 M13,13 L19,19 M13,13 V18 M13,13 H18");
    public static Geometry Cut { get; } = P("M9.5,6.5 A2.5,2.5 0 1 1 4.5,6.5 A2.5,2.5 0 1 1 9.5,6.5 Z M9.5,17.5 A2.5,2.5 0 1 1 4.5,17.5 A2.5,2.5 0 1 1 9.5,17.5 Z M8.8,8.2 L20,17 M8.8,15.8 L20,7");
    public static Geometry Paste { get; } = P("M9,4 H15 V7 H9 Z M9,5.5 H6 A1,1 0 0 0 5,6.5 V20 A1,1 0 0 0 6,21 H18 A1,1 0 0 0 19,20 V6.5 A1,1 0 0 0 18,5.5 H15 M9,12 H15 M9,16 H13");
    public static Geometry Erase { get; } = P("M8,20 H20 M5.5,14.5 L13.5,6.5 A1.5,1.5 0 0 1 15.6,6.5 L19.5,10.4 A1.5,1.5 0 0 1 19.5,12.5 L12,20 H8.5 L5.5,17 A1.8,1.8 0 0 1 5.5,14.5 Z M9.5,10.5 L15.5,16.5");
    public static Geometry ChevronUp { get; } = P("M6,15 L12,9 L18,15");
    public static Geometry ChevronDown { get; } = P("M6,9 L12,15 L18,9");
    public static Geometry Clock { get; } = P("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M12,7.5 V12 L15,14");
    public static Geometry Sort { get; } = P("M4,6 H14 M4,12 H11 M4,18 H8 M18,5 V19 M15,16 L18,19 L21,16");
    public static Geometry Help { get; } = P("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M9.4,9.6 A2.6,2.6 0 1 1 13.2,11.9 C12.3,12.4 12,12.9 12,13.8 M12,16.4 V16.5");
    public static Geometry Guide { get; } = P("M12,6.5 C10,5 7,4.5 3.5,5 V18.5 C7,18 10,18.5 12,20 C14,18.5 17,18 20.5,18.5 V5 C17,4.5 14,5 12,6.5 Z M12,6.5 V20");
    /// <summary>Playing and holding the film of a guide.</summary>
    public static Geometry PlayFilm { get; } = P("M8,5 L18.5,12 L8,19 Z");
    public static Geometry PauseFilm { get; } = P("M8.5,5.5 V18.5 M15.5,5.5 V18.5");
    public static Geometry Info { get; } = P("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M12,11 V16.5 M12,7.6 V7.7");
    public static Geometry Check { get; } = P("M5,12.5 L10,17.5 L19,7");
    public static Geometry Shield { get; } = P("M12,3 L19,6 V11.5 C19,16 16,19.5 12,21 C8,19.5 5,16 5,11.5 V6 Z M9,12 L11.2,14.2 L15.5,9.8");
    /// <summary>A shield with a keyhole: copying and printing restricted.</summary>
    public static Geometry ShieldLock { get; } = P("M12,3 L19,6 V11.5 C19,16 16,19.5 12,21 C8,19.5 5,16 5,11.5 V6 Z M13.6,10.4 A1.6,1.6 0 1 1 10.4,10.4 A1.6,1.6 0 1 1 13.6,10.4 Z M12,12 V15.5");
    /// <summary>A shield struck through: restrictions removed.</summary>
    /// <summary>A pen signing on a line: the document's digital signatures.</summary>
    public static Geometry Signature { get; } = P("M3,20.5 H21 M4.5,16.5 C6,13.5 7.5,13 8,15 C8.5,17 10,16 11.5,14.5 M14,13.5 L19,8.5 L21,10.5 L16,15.5 L13.5,16 Z M17.5,10 L19.5,12");
    /// <summary>A triangle with an exclamation mark: a warning.</summary>
    public static Geometry Warning { get; } = P("M12,4 L21,19.5 H3 Z M12,10 V14 M12,16.8 V17");
    /// <summary>A circle with a cross: a failed check.</summary>
    public static Geometry Error { get; } = P("M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z M9,9 L15,15 M15,9 L9,15");
    public static Geometry ShieldOff { get; } = P("M12,3 L19,6 V11.5 C19,16 16,19.5 12,21 C8,19.5 5,16 5,11.5 V6 Z M4,4 L20,20");
    public static Geometry TextSmaller { get; } = P("M3,19 L7.5,8 L12,19 M4.8,15 H10.2 M15,13.5 H21");
    public static Geometry TextLarger { get; } = P("M2,20 L8,5 L14,20 M4.4,15 H11.6 M16,12 H22 M19,9 V15");
    /// <summary>A painter's palette: the look of SalPDF.</summary>
    public static Geometry Palette { get; } = P("M12,3.5 C7,3.5 3.5,7.2 3.5,12 C3.5,16.8 7,20.5 11.5,20.5 C13.3,20.5 13.6,19.2 13,18 C12.3,16.4 13.2,15 15,15 H17 C19.3,15 20.5,13.6 20.5,11.5 C20.5,7 16.8,3.5 12,3.5 Z M7.5,11.5 V11.6 M10,7.7 V7.8 M14.3,7.7 V7.8 M16.9,11 V11.1");
    public static Geometry Theme { get; } = P("M20.5,12 A8.5,8.5 0 1 1 3.5,12 A8.5,8.5 0 1 1 20.5,12 Z M12,3.5 V20.5 M12,7.5 H18.5 M12,11 H20.3 M12,14.5 H20 M12,18 H17.5");
    /// <summary>An open book: e-books (EPUB).</summary>
    public static Geometry Ebook { get; } = P("M12,6.5 C10,5 6.5,4.5 3,5 V18.5 C6.5,18 10,18.5 12,20 C14,18.5 17.5,18 21,18.5 V5 C17.5,4.5 14,5 12,6.5 Z M12,6.5 V20");

    public static Geometry Contents { get; } = P("M8.5,6 H20 M8.5,12 H20 M11.5,18 H20 M4,6 H4.6 M4,12 H4.6 M7,18 H7.6");
    public static Geometry Eye { get; } = P("M2.5,12 C5,7.5 8.3,5.5 12,5.5 C15.7,5.5 19,7.5 21.5,12 C19,16.5 15.7,18.5 12,18.5 C8.3,18.5 5,16.5 2.5,12 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12 Z");
    public static Geometry Previous { get; } = P("M15,6 L9,12 L15,18");
    public static Geometry Next { get; } = P("M9,6 L15,12 L9,18");
    public static Geometry Close { get; } = P("M6,6 L18,18 M18,6 L6,18");
    public static Geometry File { get; } = P(Doc);

    // Inserted objects: the tool, what it inserts, and how objects stack.
    public static Geometry ObjectTool { get; } = P("M6,3 V18 L9.8,14.4 L12.6,20.5 L15,19.4 L12.2,13.4 H17.5 Z");
    public static Geometry TextBox { get; } = P("M3,5 H21 V19 H3 Z M7.5,9 H16.5 M12,9 V16");
    public static Geometry Picture { get; } = P("M3,5 H21 V19 H3 Z M3,16 L8.5,10.5 L13,15 L16,12 L21,17 M17.5,8.5 A1.5,1.5 0 1 1 14.5,8.5 A1.5,1.5 0 1 1 17.5,8.5 Z");
    public static Geometry Shapes { get; } = P("M3,11 H11 V19 H3 Z M21,8.5 A5,5 0 1 1 11,8.5 A5,5 0 1 1 21,8.5 Z M15,14 L20,21 H10 Z");
    public static Geometry BringToFront { get; } = P("M3,3 H11 V8 M3,3 V11 H8 M13,13 H21 V21 H13 Z M8,8 H16 V16 H8 Z");
    public static Geometry SendToBack { get; } = P("M8,8 H16 V16 H8 Z M3,3 H11 V8 M3,3 V11 H8 M16,13 H21 V21 H13 V16");
    public static Geometry RemoveBackground { get; } = P("M4,20 L14,10 M12,8 L16,12 M17,3 V6 M15.5,4.5 H18.5 M20,8 V10 M19,9 H21 M7,4 V6 M6,5 H8");
    public static Geometry ShapeRectangle { get; } = P("M4,6 H20 V18 H4 Z");
    public static Geometry ShapeRoundedRectangle { get; } = P("M7,6 H17 A3,3 0 0 1 20,9 V15 A3,3 0 0 1 17,18 H7 A3,3 0 0 1 4,15 V9 A3,3 0 0 1 7,6 Z");
    public static Geometry ShapeEllipse { get; } = P("M20,12 A8,6 0 1 1 4,12 A8,6 0 1 1 20,12 Z");
    public static Geometry ShapeTriangle { get; } = P("M12,4 L20,19 H4 Z");
    public static Geometry ShapeRightTriangle { get; } = P("M5,4 L19,19 H5 Z");
    public static Geometry ShapeDiamond { get; } = P("M12,3 L21,12 L12,21 L3,12 Z");
    public static Geometry ShapePentagon { get; } = P("M12,3 L21,10 L17.5,20 H6.5 L3,10 Z");
    public static Geometry ShapeHexagon { get; } = P("M8,4 H16 L21,12 L16,20 H8 L3,12 Z");
    public static Geometry ShapeOctagon { get; } = P("M8.5,3.5 H15.5 L20.5,8.5 V15.5 L15.5,20.5 H8.5 L3.5,15.5 V8.5 Z");
    public static Geometry ShapeStar { get; } = P("M12,3 L14.6,9.4 L21.5,9.9 L16.2,14.3 L17.9,21 L12,17.3 L6.1,21 L7.8,14.3 L2.5,9.9 L9.4,9.4 Z");
    public static Geometry ShapeLine { get; } = P("M4,20 L20,4");
    public static Geometry ShapeArrow { get; } = P("M4,20 L20,4 M12,4 H20 V12");

    /// <summary>The closed shapes of an icon (a page, a lock, a lens), for the themes that fill them; null for one of open lines only.</summary>
    internal static Geometry? BodyOf(Geometry? icon) => icon is not null && Bodies.TryGetValue(icon, out var body) ? body : null;

    // Filled while the icons above are made, so it has to be there before them.
    private static Dictionary<Geometry, Geometry> Bodies => s_bodies ??= [];
    private static Dictionary<Geometry, Geometry>? s_bodies;

    private static StreamGeometry P(string data)
    {
        var icon = StreamGeometry.Parse(data);
        // Every figure starts with M and uses absolute coordinates, so each can stand on its own.
        var closed = data.Split('M', StringSplitOptions.RemoveEmptyEntries).Where(figure => figure.TrimEnd().EndsWith('Z')).ToList();
        if (closed.Count > 0) Bodies[icon] = StreamGeometry.Parse("F1 M" + string.Join(" M", closed));
        return icon;
    }
}
