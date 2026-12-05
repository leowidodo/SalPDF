// Copyright (C) 2026 Leo R Widodo
// SPDX-License-Identifier: AGPL-3.0-or-later

using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace SalPDF.Desktop;

/// <summary>
/// One SalPDF process per user (like 0.28): a second start hands its files to the running process, which opens them as
/// tabs, and exits. A named mutex decides who runs; files travel over a per-user named pipe, one path per line.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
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
    /// <paramref name="files"/> to the running process (the caller then exits).
    /// </summary>
    public static SingleInstance? TryStart(IReadOnlyList<string> files)
    {
        var id = UserId();
        var mutex = new Mutex(initiallyOwned: true, $"SalPDF-{id}", out var createdNew);
        if (createdNew) return new SingleInstance(mutex, $"SalPDF-{id}");
        mutex.Dispose();
        if (Send($"SalPDF-{id}", files)) return null;
        // The other process holds the mutex but does not answer (still starting or hung): run on our own.
        return new SingleInstance(new Mutex(false), $"SalPDF-{id}-{Environment.ProcessId}");
    }

    /// <summary>Listens for files from later starts and passes each batch to <paramref name="open"/> (any thread).</summary>
    public void Listen(Action<IReadOnlyList<string>> open) => _ = Task.Run(async () =>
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
                open(files);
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

    private static bool Send(string pipeName, IReadOnlyList<string> files)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(ConnectTimeout);
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            foreach (var file in files) writer.WriteLine(Path.GetFullPath(file));
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A short, stable hash of the user name: pipe and mutex names must not reveal it.</summary>
    private static string UserId() =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Environment.UserDomainName + "\\" + Environment.UserName)))[..16];
}
