// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Runtime.Versioning;

namespace SalPDF.Desktop;

/// <summary>
/// Shows a window of Windows or of a driver on a thread of its own (they need COM's single-threaded apartment), so SalPDF
/// keeps drawing behind it.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class StaThread
{
    public static Task<T> RunAsync<T>(string name, Func<T> work)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(work()); }
#pragma warning disable CA1031 // Handed to the caller, which shows it.
            catch (Exception ex) { result.SetException(ex); }
#pragma warning restore CA1031
        })
        { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }
}
