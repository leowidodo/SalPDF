// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.InteropServices;

namespace SalPDF.Engine.Pdfium;

/// <summary>Minimal PDFium P/Invoke surface used by the SPIKE-001 comparison adapter.</summary>
internal static unsafe partial class Native
{
    private const string Lib = "pdfium";

    public const int ErrPassword = 4;
    public const int FpdfAnnot = 0x01;
    public const int NoIncremental = 2;
    public const int ObjText = 1, ObjPath = 2, ObjImage = 3;
    public const int SegLineTo = 0, SegBezierTo = 1, SegMoveTo = 2;

    [LibraryImport(Lib, EntryPoint = "FPDF_InitLibrary")] public static partial void InitLibrary();
    [LibraryImport(Lib, EntryPoint = "FPDF_GetLastError")] public static partial uint GetLastError();
    [LibraryImport(Lib, EntryPoint = "FPDF_LoadDocument", StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr LoadDocument(string path, string? password);
    [LibraryImport(Lib, EntryPoint = "FPDF_CreateNewDocument")] public static partial IntPtr CreateNewDocument();
    [LibraryImport(Lib, EntryPoint = "FPDF_CloseDocument")] public static partial void CloseDocument(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "FPDF_GetPageCount")] public static partial int GetPageCount(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "FPDF_GetSecurityHandlerRevision")] public static partial int GetSecurityHandlerRevision(IntPtr doc);
    [LibraryImport(Lib, EntryPoint = "FPDF_LoadPage")] public static partial IntPtr LoadPage(IntPtr doc, int index);
    [LibraryImport(Lib, EntryPoint = "FPDF_ClosePage")] public static partial void ClosePage(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDF_GetPageWidthF")] public static partial float GetPageWidthF(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDF_GetPageHeightF")] public static partial float GetPageHeightF(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDFPage_GetRotation")] public static partial int PageGetRotation(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDFPage_SetRotation")] public static partial void PageSetRotation(IntPtr page, int rotate);

    [LibraryImport(Lib, EntryPoint = "FPDFBitmap_Create")] public static partial IntPtr BitmapCreate(int width, int height, int alpha);
    [LibraryImport(Lib, EntryPoint = "FPDFBitmap_FillRect")]
    [return: MarshalAs(UnmanagedType.I4)]
    public static partial int BitmapFillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [LibraryImport(Lib, EntryPoint = "FPDFBitmap_GetBuffer")] public static partial IntPtr BitmapGetBuffer(IntPtr bitmap);
    [LibraryImport(Lib, EntryPoint = "FPDFBitmap_GetStride")] public static partial int BitmapGetStride(IntPtr bitmap);
    [LibraryImport(Lib, EntryPoint = "FPDFBitmap_Destroy")] public static partial void BitmapDestroy(IntPtr bitmap);
    [LibraryImport(Lib, EntryPoint = "FPDF_RenderPageBitmap")]
    public static partial void RenderPageBitmap(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Lib, EntryPoint = "FPDFText_LoadPage")] public static partial IntPtr TextLoadPage(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDFText_ClosePage")] public static partial void TextClosePage(IntPtr textPage);
    [LibraryImport(Lib, EntryPoint = "FPDFText_CountChars")] public static partial int TextCountChars(IntPtr textPage);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetUnicode")] public static partial uint TextGetUnicode(IntPtr textPage, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFText_IsGenerated")] public static partial int TextIsGenerated(IntPtr textPage, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetFontSize")] public static partial double TextGetFontSize(IntPtr textPage, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetFontWeight")] public static partial int TextGetFontWeight(IntPtr textPage, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetFontInfo")]
    public static partial nuint TextGetFontInfo(IntPtr textPage, int index, byte* buffer, nuint length, int* flags);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetCharBox")]
    public static partial int TextGetCharBox(IntPtr textPage, int index, out double left, out double right, out double bottom, out double top);
    [LibraryImport(Lib, EntryPoint = "FPDFText_GetFillColor")]
    public static partial int TextGetFillColor(IntPtr textPage, int index, out uint r, out uint g, out uint b, out uint a);

    [LibraryImport(Lib, EntryPoint = "FPDFPage_CountObjects")] public static partial int PageCountObjects(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDFPage_GetObject")] public static partial IntPtr PageGetObject(IntPtr page, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_GetType")] public static partial int PageObjGetType(IntPtr obj);
    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_GetBounds")]
    public static partial int PageObjGetBounds(IntPtr obj, out float left, out float bottom, out float right, out float top);
    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_GetMatrix")] public static partial int PageObjGetMatrix(IntPtr obj, out FsMatrix matrix);
    [LibraryImport(Lib, EntryPoint = "FPDFImageObj_GetImagePixelSize")]
    public static partial int ImageObjGetImagePixelSize(IntPtr obj, out uint width, out uint height);
    [LibraryImport(Lib, EntryPoint = "FPDFPath_CountSegments")] public static partial int PathCountSegments(IntPtr path);
    [LibraryImport(Lib, EntryPoint = "FPDFPath_GetPathSegment")] public static partial IntPtr PathGetPathSegment(IntPtr path, int index);
    [LibraryImport(Lib, EntryPoint = "FPDFPathSegment_GetPoint")] public static partial int PathSegmentGetPoint(IntPtr segment, out float x, out float y);
    [LibraryImport(Lib, EntryPoint = "FPDFPathSegment_GetType")] public static partial int PathSegmentGetType(IntPtr segment);

    [LibraryImport(Lib, EntryPoint = "FPDFPage_Delete")] public static partial void PageDelete(IntPtr doc, int index);
    [LibraryImport(Lib, EntryPoint = "FPDF_MovePages")] public static partial int MovePages(IntPtr doc, int* indices, nuint length, int destination);
    [LibraryImport(Lib, EntryPoint = "FPDF_ImportPagesByIndex")]
    public static partial int ImportPagesByIndex(IntPtr dest, IntPtr src, int* indices, nuint length, int index);
    [LibraryImport(Lib, EntryPoint = "FPDF_SaveAsCopy")] public static partial int SaveAsCopy(IntPtr doc, FileWrite* writer, uint flags);

    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_NewTextObj", StringMarshalling = StringMarshalling.Utf8)]
    public static partial IntPtr NewTextObj(IntPtr doc, string font, float size);
    [LibraryImport(Lib, EntryPoint = "FPDFText_SetText", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int TextSetText(IntPtr textObject, string text);
    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_Transform")]
    public static partial void PageObjTransform(IntPtr obj, double a, double b, double c, double d, double e, double f);
    [LibraryImport(Lib, EntryPoint = "FPDFPageObj_SetFillColor")]
    public static partial int PageObjSetFillColor(IntPtr obj, uint r, uint g, uint b, uint a);
    [LibraryImport(Lib, EntryPoint = "FPDFPage_InsertObject")] public static partial void PageInsertObject(IntPtr page, IntPtr obj);
    [LibraryImport(Lib, EntryPoint = "FPDFPage_GenerateContent")] public static partial int PageGenerateContent(IntPtr page);
    [LibraryImport(Lib, EntryPoint = "FPDF_GetMetaText", StringMarshalling = StringMarshalling.Utf8)]
    public static partial nuint GetMetaText(IntPtr doc, string tag, byte* buffer, nuint length);

    [StructLayout(LayoutKind.Sequential)]
    public struct FsMatrix { public float A, B, C, D, E, F; }

    [StructLayout(LayoutKind.Sequential)]
    public struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, byte*, nuint, int> WriteBlock;
        public IntPtr Handle; // GCHandle to the target Stream (not read by PDFium)
    }
}
