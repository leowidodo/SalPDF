// Copyright (C) 2026 Leo R Widodo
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
/// Office → PDF through the installed Microsoft Office desktop apps (COM automation), ported from SalPDF 0.28: macros are
/// force-disabled for the session, the document is opened read-only from a private copy, and Office is closed again only
/// if SalPDF started it.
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

    private readonly Dictionary<string, bool> _installed = new(StringComparer.OrdinalIgnoreCase);

    public string Name => "Microsoft Office";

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

    public Task ConvertAsync(string input, string output, CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(input);
        if (!Apps.TryGetValue(extension, out var app)) throw new NotSupportedException(extension);
        cancellationToken.ThrowIfCancellationRequested();
        // Office automation needs a single-threaded apartment; COM calls cannot be interrupted, so cancellation is
        // checked by the caller when the export returns.
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                Export(input, output, extension, app.ProgId, app.Process);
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
        return done.Task;
    }

    private static void Export(string input, string output, string extension, string progId, string processName)
    {
        var type = Type.GetTypeFromProgID(progId) ?? throw new OfficeConverterMissingException($"{progId} is not installed.");
        var running = Process.GetProcessesByName(processName);
        var wasRunning = running.Length > 0;
        foreach (var process in running) process.Dispose();
        object? application = null;
        object? collection = null;
        object? document = null;
        int? security = null;
        try
        {
            application = CreateComObject(type);
            security = Convert.ToInt32(Get(application, "AutomationSecurity"), CultureInfo.InvariantCulture);
            Set(application, "AutomationSecurity", 3); // msoAutomationSecurityForceDisable
            switch (extension.ToLowerInvariant())
            {
                case ".docx":
                    collection = Get(application, "Documents")!;
                    document = Call(collection, "Open", [input], ("ConfirmConversions", false), ("ReadOnly", true), ("AddToRecentFiles", false),
                        ("PasswordDocument", ""), ("Visible", false), ("NoEncodingDialog", true))!;
                    Call(document, "ExportAsFixedFormat", [output, 17]); // wdExportFormatPDF
                    break;
                case ".pptx":
                    collection = Get(application, "Presentations")!;
                    document = Call(collection, "Open", [input, -1, 0, 0])!; // ReadOnly, Untitled = false, WithWindow = false
                    Call(document, "SaveAs", [output, 32]); // ppSaveAsPDF
                    break;
                default:
                    collection = Get(application, "Workbooks")!;
                    document = Call(collection, "Open", [input], ("UpdateLinks", 0), ("ReadOnly", true), ("Password", ""),
                        ("IgnoreReadOnlyRecommended", true), ("AddToMru", false))!;
                    Call(document, "ExportAsFixedFormat", [0, output]); // xlTypePDF
                    break;
            }
        }
        finally
        {
            if (document is not null)
            {
                try
                {
                    if (extension.Equals(".pptx", StringComparison.OrdinalIgnoreCase)) Call(document, "Close", []);
                    else Call(document, "Close", [0]);
                }
                catch (COMException) { }
                finally { Marshal.FinalReleaseComObject(document); }
            }
            if (collection is not null) Marshal.FinalReleaseComObject(collection);
            if (application is not null)
            {
                try
                {
                    if (security.HasValue) Set(application, "AutomationSecurity", security.Value);
                    if (!wasRunning) Call(application, "Quit", []);
                }
                catch (COMException) { }
                finally { Marshal.FinalReleaseComObject(application); }
            }
        }
    }
    // Office's objects are called by name through IDispatch: no .NET type is looked up, so this also works in the trimmed
    // application, where "dynamic" does not.
    private const string Dispatch = "The members belong to a COM object and are found through IDispatch, not in .NET metadata.";

    [UnconditionalSuppressMessage("Trimming", "IL2067", Justification = Dispatch)]
    private static object CreateComObject(Type type) => Activator.CreateInstance(type)!;

    private static object? Get(object target, string name) => Invoke(target, name, BindingFlags.GetProperty, [], null);

    private static void Set(object target, string name, object value) => Invoke(target, name, BindingFlags.SetProperty, [value], null);

    /// <summary>Calls a method; arguments with a name come first, as IDispatch takes them.</summary>
    private static object? Call(object target, string name, object[] arguments, params (string Name, object Value)[] named) =>
        Invoke(target, name, BindingFlags.InvokeMethod, [.. named.Select(n => n.Value), .. arguments],
            named.Length == 0 ? null : [.. named.Select(n => n.Name)]);

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = Dispatch)]
    private static object? Invoke(object target, string name, BindingFlags kind, object[] arguments, string[]? names)
    {
        try
        {
            return target.GetType().InvokeMember(name, kind, null, target, arguments, null, CultureInfo.InvariantCulture, names);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex.InnerException); // the COMException Office gave
            throw;
        }
    }
}
