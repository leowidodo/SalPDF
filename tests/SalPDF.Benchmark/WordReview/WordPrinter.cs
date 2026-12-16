// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SalPDF.Benchmark.WordReview;

/// <summary>A document for <see cref="WordPrinter"/> and the PDF to write; <see cref="Error"/> says why there is none.</summary>
internal sealed class PrintJob(string docx, string pdf)
{
    public string Docx { get; } = docx;
    public string Pdf { get; } = pdf;
    public string? Error { get; set; }
}

/// <summary>
/// Lets the installed Microsoft Word draw documents as PDF without a window, so that they can be compared as Word shows
/// them. It always starts a Word of its own and stops only that one: the Word somebody works in is never used or closed,
/// and even its own stays open when somebody opened a document in it meanwhile.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class WordPrinter(TimeSpan limit)
{
    private const string ProgId = "Word.Application";
    private const string ProcessName = "WINWORD";

    public static bool IsInstalled => OperatingSystem.IsWindows() && Type.GetTypeFromProgID(ProgId) is not null;

    public void Print(IReadOnlyList<PrintJob> jobs, Action<PrintJob> printed, CancellationToken cancellationToken)
    {
        var next = 0;
        while (next < jobs.Count)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var start = next;
            Exception? failure = null;
            // Office automation needs a single-threaded apartment.
            var worker = new Thread(() =>
            {
                try { next = PrintFrom(jobs, start, printed, cancellationToken); }
#pragma warning disable CA1031 // Every failure is handed to the caller.
                catch (Exception e) { failure = e; }
#pragma warning restore CA1031
            }) { IsBackground = true, Name = "Word" };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            worker.Join();
            if (failure is not null) throw new InvalidOperationException($"Word: {failure.Message}", failure);
        }
    }

    /// <summary>Prints with one Word until the list ends or that Word is lost; returns the next job.</summary>
    private int PrintFrom(IReadOnlyList<PrintJob> jobs, int index, Action<PrintJob> printed, CancellationToken cancellationToken)
    {
        var before = Running();
        var word = Activator.CreateInstance(Type.GetTypeFromProgID(ProgId)!)!;
        var mine = Running().Except(before).ToList();
        if (mine.Count != 1)
        {
            // Not certainly our own: leave it alone.
            Marshal.FinalReleaseComObject(word);
            throw new InvalidOperationException($"could not start a separate Word ({mine.Count} new processes).");
        }
        using var process = Process.GetProcessById(mine[0]);
        process.PriorityClass = ProcessPriorityClass.BelowNormal;
        var lost = false;
        try
        {
            Set(word, "Visible", false);
            Set(word, "DisplayAlerts", 0);      // wdAlertsNone
            Set(word, "AutomationSecurity", 3); // msoAutomationSecurityForceDisable: no macros
            var documents = Get(word, "Documents")!;
            for (; index < jobs.Count && !lost; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var job = jobs[index];
                using var watch = new Timer(_ => Stop(process), null, limit, Timeout.InfiniteTimeSpan);
                try { Print(documents, job); }
                catch (COMException e)
                {
                    lost = process.HasExited;
                    job.Error = lost ? $"Word did not finish within {limit.TotalSeconds:0} seconds." : e.Message.ReplaceLineEndings(" ");
                }
                printed(job);
            }
            Marshal.FinalReleaseComObject(documents);
        }
        finally
        {
            if (!process.HasExited) Quit(word);
            Marshal.FinalReleaseComObject(word);
        }
        return index;
    }

    private static void Print(object documents, PrintJob job)
    {
        object? document = null;
        try
        {
            document = Call(documents, "Open", [Path.GetFullPath(job.Docx)], ("ConfirmConversions", false), ("ReadOnly", true),
                ("AddToRecentFiles", false), ("PasswordDocument", ""), ("Visible", false), ("OpenAndRepair", false), ("NoEncodingDialog", true))!;
            Call(document, "ExportAsFixedFormat", [Path.GetFullPath(job.Pdf), 17]); // wdExportFormatPDF
        }
        finally
        {
            if (document is not null)
            {
                try { Call(document, "Close", [0]); } // wdDoNotSaveChanges
                catch (COMException) { }
                Marshal.FinalReleaseComObject(document);
            }
        }
    }

    private static void Quit(object word)
    {
        try
        {
            var documents = Get(word, "Documents")!;
            if (Convert.ToInt32(Get(documents, "Count"), CultureInfo.InvariantCulture) > 0)
            {
                Set(word, "Visible", true); // somebody opened a document in it
                return;
            }
            Set(Get(word, "NormalTemplate")!, "Saved", true);
            Call(word, "Quit", [0]);
        }
        catch (COMException) { }
    }

    /// <summary>Ends the Word started here when it hangs, unless it shows a window: then somebody is using it.</summary>
    private static void Stop(Process process)
    {
        try
        {
            process.Refresh();
            if (!process.HasExited && process.MainWindowHandle == IntPtr.Zero) process.Kill();
        }
        catch (InvalidOperationException) { }
    }

    private static List<int> Running()
    {
        var processes = Process.GetProcessesByName(ProcessName);
        var ids = processes.Select(process => process.Id).ToList();
        foreach (var process in processes) process.Dispose();
        return ids;
    }

    private static object? Get(object target, string name) => Invoke(target, name, BindingFlags.GetProperty, [], null);

    private static void Set(object target, string name, object value) => Invoke(target, name, BindingFlags.SetProperty, [value], null);

    /// <summary>Calls a method; arguments with a name come first, as IDispatch takes them.</summary>
    private static object? Call(object target, string name, object[] arguments, params (string Name, object Value)[] named) =>
        Invoke(target, name, BindingFlags.InvokeMethod, [.. named.Select(n => n.Value), .. arguments], named.Length == 0 ? null : [.. named.Select(n => n.Name)]);

    private static object? Invoke(object target, string name, BindingFlags kind, object[] arguments, string[]? names)
    {
        try { return target.GetType().InvokeMember(name, kind, null, target, arguments, null, CultureInfo.InvariantCulture, names); }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(e.InnerException); // the COMException Word gave
            throw;
        }
    }
}
