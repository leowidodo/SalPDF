// Copyright (C) 2026 SalSoftware
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using SalPDF.UI.Services;

namespace SalPDF.Desktop;

/// <summary>
/// One SalPDF process per user (like 0.28): a second start hands its files to the running process, which opens them as
/// tabs, and exits. A named mutex decides who runs; files travel over a per-user named pipe, one path per line.
/// </summary>
internal sealed partial class SingleInstance : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Explorer starts SalPDF once for each file picked: with many of them the first one is busy for a while.</summary>
    private static readonly TimeSpan TaskConnectTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Begins the line that says what to do with the files after it; no path begins like this.</summary>
    private const string TaskMark = "?quick ";

    /// <summary>
    /// The copy from the Microsoft Store has a name of its own: with an older SalPDF running beside it, a start of the
    /// Store copy would otherwise open the file in the older one and end.
    /// </summary>
    internal static string Name(bool fromStore) => $"SalPDF-{(fromStore ? "Store-" : "")}{UserId()}";

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName)
    {
        _mutex = mutex;
        _pipeName = pipeName;
    }

    /// <summary>
    /// Returns the instance guard when this process is the first, or <see langword="null"/> after handing
    /// <paramref name="files"/> to the running process (the caller then exits), to open or for <paramref name="task"/>.
    /// </summary>
    public static SingleInstance? TryStart(IReadOnlyList<string> files, QuickAction? task = null, bool fromStore = false)
    {
        var name = Name(fromStore);
        var mutex = new Mutex(initiallyOwned: true, name, out var createdNew);
        if (createdNew) return new SingleInstance(mutex, name);
        mutex.Dispose();
        if (Send(name, files, task)) return null;
        // The other process holds the mutex but does not answer (still starting or hung): run on our own.
        return new SingleInstance(new Mutex(false), $"{name}-{Environment.ProcessId}");
    }

    /// <summary>
    /// Listens for files from later starts and passes each batch to <paramref name="open"/>, or to <paramref name="run"/>
    /// when something else is to be done with them (any thread).
    /// </summary>
    public void Listen(Action<IReadOnlyList<string>> open, Action<QuickRequest> run) => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var reader = new StreamReader(server, Encoding.UTF8);
                var files = new List<string>();
                while (await reader.ReadLineAsync(_stop.Token).ConfigureAwait(false) is { } line)
                    if (line.Length > 0) files.Add(line);
                if (files.Count == 0 || !files[0].StartsWith(TaskMark, StringComparison.Ordinal)) open(files);
                else if (QuickRequest.ActionOf(files[0][TaskMark.Length..]) is { } task) run(new QuickRequest(task, files[1..]));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (IOException)
            {
                // A client that went away mid-message: wait for the next one.
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
        try { _mutex.ReleaseMutex(); }
        catch (ApplicationException) { } // not owned (fallback instance)
        _mutex.Dispose();
    }

    private static bool Send(string pipeName, IReadOnlyList<string> files, QuickAction? task)
    {
        // Windows lets only the program started last bring a window to the front: hand that on to the running SalPDF.
        if (OperatingSystem.IsWindows()) AllowSetForegroundWindow(AnyProcess);
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(task is null ? ConnectTimeout : TaskConnectTimeout);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            if (task is { } action) writer.WriteLine(TaskMark + QuickRequest.NameOf(action));
            foreach (var file in files) writer.WriteLine(Path.GetFullPath(file));
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private const int AnyProcess = -1;

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);

    /// <summary>A short, stable hash of the user name: pipe and mutex names must not reveal it.</summary>
    private static string UserId() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
}
