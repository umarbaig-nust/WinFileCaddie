using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;

namespace FileCaddie.App;

/// <param name="Paths">Files and folders to add. When empty, the window is only brought up.</param>
internal sealed record LaunchMessage(string[] Paths, bool Exit);

/// <summary>
/// Keeps one instance per user session. Later launches hand their paths to it through a named pipe
/// that only the same user can open.
/// </summary>
internal sealed partial class SingleInstance : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex, string pipeName) => (_mutex, _pipeName) = (mutex, pipeName);

    /// <summary>Returns null when another instance is already running.</summary>
    public static SingleInstance? TryAcquire(string scope)
    {
        var mutex = new Mutex(false, MutexName(scope), out var createdNew);
        if (createdNew)
        {
            return new(mutex, PipeName(scope));
        }

        mutex.Dispose();
        return null;
    }

    public static bool Send(string scope, LaunchMessage message)
    {
        try
        {
            // This process was started by the user, so it may pass on the right to take the focus.
            AllowSetForegroundWindow(-1);
            using var pipe = new NamedPipeClientStream(".", PipeName(scope), PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(Timeout);
            JsonSerializer.Serialize(pipe, message);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Waits until the running instance has ended. False if it takes too long.</summary>
    public static bool WaitForExit(string scope)
    {
        var waited = Stopwatch.StartNew();
        while (Mutex.TryOpenExisting(MutexName(scope), out var mutex))
        {
            mutex.Dispose();
            if (waited.Elapsed > Timeout)
            {
                return false;
            }

            Thread.Sleep(100);
        }

        return true;
    }

    /// <summary>Calls back on a background thread for every later launch.</summary>
    public void Listen(Action<LaunchMessage> onMessage) => Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    _pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                timeout.CancelAfter(Timeout);
                if (await JsonSerializer.DeserializeAsync<LaunchMessage>(pipe, cancellationToken: timeout.Token) is { Paths: not null } message)
                {
                    onMessage(message);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or OperationCanceledException or UnauthorizedAccessException)
            {
                // A sender that broke off. Wait a little so a lasting problem cannot keep the processor busy.
                await Task.Delay(200);
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }

    /// <summary>The installer looks for this name to see whether FileCaddie is running.</summary>
    private static string MutexName(string scope) => @"Local\FileCaddie" + scope;

    private static string PipeName(string scope)
    {
        // Pipe names are shared by all users of the computer.
        using var user = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        return $"FileCaddie-{user.User}-{process.SessionId}{scope}";
    }

    [LibraryImport("user32")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(int processId);
}
