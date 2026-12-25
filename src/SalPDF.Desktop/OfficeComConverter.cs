// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using SalPDF.Conversion;

namespace SalPDF.Desktop;

/// <summary>
/// Office → PDF through the installed Microsoft Office desktop apps (COM automation): macros are force-disabled for the
/// session and the document is opened read-only from a private copy. The Office program SalPDF started is always ended
/// again, also after a failure; one the user works in is never closed.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class OfficeComConverter : IOfficeToPdfConverter
{
    private static readonly Dictionary<string, (string ProgId, string Process)> Apps = new(StringComparer.OrdinalIgnoreCase)
    {
        [".docx"] = ("Word.Application", "WINWORD"),
        [".pptx"] = ("PowerPoint.Application", "POWERPNT"),
        [".xlsx"] = ("Excel.Application", "EXCEL"),
    };

    /// <summary>
    /// Office's own language. With any other (the invariant one has no Office resources) Excel answers every call with
    /// "Old format or invalid type library".
    /// </summary>
    private static readonly CultureInfo OfficeCulture = CultureInfo.GetCultureInfo("en-US");

    /// <summary>One at a time: which Office program belongs to SalPDF is told from the programs running before and after.</summary>
    private static readonly SemaphoreSlim Turn = new(1, 1);

    private readonly Dictionary<string, bool> _installed = new(StringComparer.OrdinalIgnoreCase);

    public string Name => "Microsoft Office";

    /// <summary>How long Office may take: a window nobody can see (a password, a repair) would keep it waiting for ever.</summary>
    internal TimeSpan Limit { get; init; } = TimeSpan.FromMinutes(5);

    public bool CanConvert(string extension)
    {
        if (!Apps.TryGetValue(extension, out var app)) return false;
        lock (_installed)
        {
            if (!_installed.TryGetValue(extension, out var installed))
                _installed[extension] = installed = Type.GetTypeFromProgID(app.ProgId) is not null;
            return installed;
        }
    }

    public async Task ConvertAsync(string input, string output, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(input);
        if (!Apps.TryGetValue(extension, out var app)) throw new NotSupportedException(extension);
        await Turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Limit);
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            // Office automation needs a single-threaded apartment.
            var worker = new Thread(() =>
            {
                try
                {
                    Export(input, output, extension.ToLowerInvariant(), app.ProgId, app.Process, limit.Token);
                    done.SetResult();
                }
#pragma warning disable CA1031 // Every failure is handed to the awaiting caller.
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    done.SetException(ex);
                }
            })
            { IsBackground = true, Name = "SalPDF Office export" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            try
            {
                await done.Task.ConfigureAwait(false);
            }
            catch (Exception) when (limit.IsCancellationRequested) // Office was ended in the middle of a call
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("Microsoft Office did not finish the conversion in time.");
            }
        }
        finally
        {
            Turn.Release();
        }
    }

    private static void Export(string input, string output, string extension, string progId, string processName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var type = Type.GetTypeFromProgID(progId) ?? throw new OfficeConverterMissingException($"{progId} is not installed.");
        var before = Running(processName);
        var application = CreateComObject(type);
        // Word and Excel always start a program of their own; PowerPoint joins the one that is running.
        var started = Running(processName).Except(before).ToList();
        using var own = started.Count == 1 ? Find(started[0]) : null;
        // A COM call cannot be interrupted: ending the program is what makes it return.
        using var stop = cancellationToken.Register(() => Kill(own));
        object? collection = null;
        object? document = null;
        object? security = null;
        object? mapPaper = null;
        try
        {
            security = Get(application, "AutomationSecurity");
            Set(application, "AutomationSecurity", 3); // msoAutomationSecurityForceDisable
            switch (extension)
            {
                case ".docx":
                    Set(application, "DisplayAlerts", 0); // wdAlertsNone
                    collection = Get(application, "Documents")!;
                    document = Call(collection, "Open", [input], ("ConfirmConversions", false), ("ReadOnly", true), ("AddToRecentFiles", false),
                        ("PasswordDocument", ""), ("Visible", false), ("NoEncodingDialog", true))!;
                    // wdExportFormatPDF, for print, the document without its comments, headings as bookmarks, tagged.
                    Call(document, "ExportAsFixedFormat", [], ("OutputFileName", output), ("ExportFormat", 17), ("OpenAfterExport", false),
                        ("OptimizeFor", 0), ("Item", 0), ("IncludeDocProps", true), ("CreateBookmarks", 1), ("DocStructureTags", true));
                    break;
                case ".pptx":
                    if (own is not null) Set(application, "DisplayAlerts", 1); // ppAlertsNone
                    collection = Get(application, "Presentations")!;
                    document = Call(collection, "Open", [input, -1, 0, 0])!; // ReadOnly, Untitled = false, WithWindow = false
                    Call(document, "SaveAs", [output, 32]); // ppSaveAsPDF
                    break;
                default:
                    Set(application, "DisplayAlerts", false);
                    // Excel swaps A4 and Letter for the paper usual where Windows says it is: the workbook's own size counts.
                    mapPaper = Get(application, "MapPaperSize");
                    Set(application, "MapPaperSize", false);
                    collection = Get(application, "Workbooks")!;
                    document = Call(collection, "Open", [input], ("UpdateLinks", 0), ("ReadOnly", true), ("Password", ""),
                        ("IgnoreReadOnlyRecommended", true), ("AddToMru", false))!;
                    FitWideSheets(document);
                    // xlTypePDF, standard quality, with the document's properties and the print areas it sets.
                    Call(document, "ExportAsFixedFormat", [0, output, 0, true, false]);
                    break;
            }
        }
        finally
        {
            if (document is not null)
            {
                try
                {
                    if (extension == ".pptx") Call(document, "Close", []);
                    else Call(document, "Close", [0]);
                }
                catch (COMException) { }
                Release(document);
            }
            try
            {
                if (mapPaper is not null) Set(application, "MapPaperSize", mapPaper); // Excel remembers it
                if (own is null)
                {
                    if (security is not null) Set(application, "AutomationSecurity", security);
                }
                else if (collection is not null && Convert.ToInt32(Get(collection, "Count"), CultureInfo.InvariantCulture) > 0)
                {
                    Set(application, "Visible", extension == ".pptx" ? -1 : true); // somebody opened a document in it meanwhile
                }
                else
                {
                    Call(application, "Quit", []);
                }
            }
            catch (COMException) { Kill(own); }
            if (collection is not null) Release(collection);
            Release(application);
        }
    }

    /// <summary>
    /// A sheet wider than its paper would be cut into strips of columns, each on pages of its own. Unless the workbook says
    /// itself how to print the sheet, all columns go on one page, turned sideways when that keeps them larger.
    /// </summary>
    private static void FitWideSheets(object workbook)
    {
        const double A4Short = 595.3, A4Long = 841.9;
        const double SmallestScale = 0.4; // below it nothing can be read: then more than one page wide
        var sheets = Get(workbook, "Worksheets")!;
        var count = Convert.ToInt32(Get(sheets, "Count"), CultureInfo.InvariantCulture);
        for (var i = 1; i <= count; i++)
        {
            object? sheet = null, setup = null;
            try
            {
                sheet = Get(sheets, "Item", i)!;
                if (Convert.ToInt32(Get(sheet, "Visible"), CultureInfo.InvariantCulture) != -1) continue; // xlSheetVisible
                setup = Get(sheet, "PageSetup")!;
                // Zoom is false when the sheet is already fitted to pages.
                if (Get(setup, "Zoom") is not double and not int || Number(setup, "Zoom") != 100) continue;
                if (Get(setup, "PrintArea") is string { Length: > 0 }) continue;
                var right = RightEdge(sheet);
                // 8 = A3, 9 = A4; other sizes are close enough to A4 for this choice, Excel measures the real one itself.
                var (narrow, wide) = Number(setup, "PaperSize") == 8 ? (A4Long, 2 * A4Short) : (A4Short, A4Long);
                var margins = Number(setup, "LeftMargin") + Number(setup, "RightMargin");
                var landscape = Number(setup, "Orientation") == 2; // xlLandscape
                if (right <= (landscape ? wide : narrow) - margins) continue;
                if (!landscape) Set(setup, "Orientation", 2);
                Set(setup, "Zoom", false);
                Set(setup, "FitToPagesWide", Math.Max(1, (int)Math.Ceiling(right * SmallestScale / (wide - margins))));
                Set(setup, "FitToPagesTall", false);
            }
            catch (COMException) { } // without a printer Excel has no page setup: the sheet stays as it is
            finally
            {
                if (setup is not null) Release(setup);
                if (sheet is not null) Release(sheet);
            }
        }
        Release(sheets);
    }

    /// <summary>How far the cells in use, the pictures and the charts of a sheet reach to the right, in points.</summary>
    private static double RightEdge(object sheet)
    {
        var used = Get(sheet, "UsedRange")!;
        var right = Number(used, "Left") + Number(used, "Width");
        Release(used);
        var shapes = Get(sheet, "Shapes")!;
        var count = Math.Min(Convert.ToInt32(Get(shapes, "Count"), CultureInfo.InvariantCulture), 200);
        for (var i = 1; i <= count; i++)
        {
            var shape = Call(shapes, "Item", [i])!;
            if (Convert.ToInt32(Get(shape, "Visible"), CultureInfo.InvariantCulture) != 0)
                right = Math.Max(right, Number(shape, "Left") + Number(shape, "Width"));
            Release(shape);
        }
        Release(shapes);
        return right;
    }

    private static double Number(object target, string name) => Convert.ToDouble(Get(target, name), CultureInfo.InvariantCulture);

    private static List<int> Running(string processName)
    {
        var processes = Process.GetProcessesByName(processName);
        var ids = processes.Select(process => process.Id).ToList();
        foreach (var process in processes) process.Dispose();
        return ids;
    }

    private static Process? Find(int id)
    {
        try { return Process.GetProcessById(id); }
        catch (ArgumentException) { return null; } // it has ended
    }

    /// <summary>Ends the program SalPDF started, unless it shows a window: then somebody is using it.</summary>
    private static void Kill(Process? own)
    {
        try
        {
            if (own is null) return;
            own.Refresh();
            if (!own.HasExited && own.MainWindowHandle == IntPtr.Zero) own.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static void Release(object target) => Marshal.FinalReleaseComObject(target);

    // Office's objects are called by name through IDispatch: no .NET type is looked up, so this also works in the trimmed
    // application, where "dynamic" does not.
    private const string Dispatch = "The members belong to a COM object and are found through IDispatch, not in .NET metadata.";

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = Dispatch)]
    private static object CreateComObject(Type type) => Activator.CreateInstance(type)!;

    private static object? Get(object target, string name, params object[] arguments) => Invoke(target, name, BindingFlags.GetProperty, arguments, null);

    private static void Set(object target, string name, object value) => Invoke(target, name, BindingFlags.SetProperty, [value], null);

    /// <summary>Calls a method; arguments with a name come first, as IDispatch takes them.</summary>
    private static object? Call(object target, string name, object[] arguments, params (string Name, object Value)[] named) =>
        Invoke(target, name, BindingFlags.InvokeMethod, [.. named.Select(n => n.Value), .. arguments],
            named.Length == 0 ? null : [.. named.Select(n => n.Name)]);

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = Dispatch)]
    private static object? Invoke(object target, string name, BindingFlags kind, object[] arguments, string[]? names)
    {
        const int CallRejected = unchecked((int)0x80010001), RetryLater = unchecked((int)0x8001010A);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return target.GetType().InvokeMember(name, kind, null, target, arguments, null, OfficeCulture, names);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is COMException { HResult: CallRejected or RetryLater } && attempt < 40)
            {
                Thread.Sleep(250); // Office is still starting or busy with something else
            }
            catch (COMException ex) when (ex.HResult is CallRejected or RetryLater && attempt < 40)
            {
                Thread.Sleep(250);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException); // the COMException Office gave
                throw;
            }
        }
    }
}
