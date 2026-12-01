using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// Keeps one Wheelhouse running per user session, like the Mac's single application: a second
/// launch (double-clicking a .wheelhouse file, the Jump List, or <c>Wheelhouse.exe file</c>) hands
/// its command line to the running instance through a named pipe and exits.
internal sealed class SingleInstance : IDisposable
{
    readonly Mutex _mutex;
    readonly CancellationTokenSource _stop = new();

    SingleInstance(Mutex mutex) => _mutex = mutex;

    static string Name
    {
        get
        {
            var user = new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());
            return $"WheelieMods.Wheelhouse.{System.Diagnostics.Process.GetCurrentProcess().SessionId}.{user}";
        }
    }

    /// Becomes the primary instance, or returns null when Wheelhouse is already running.
    public static SingleInstance? TryAcquire()
    {
        var mutex = new Mutex(initiallyOwned: true, $@"Local\{Name}", out bool createdNew);
        if (createdNew) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    /// Sends <paramref name="options"/> to the running instance. Returns false if it couldn't be reached.
    public static bool SendToPrimary(LaunchOptions options)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(TimeSpan.FromSeconds(5));
            // Let the running instance bring its window to the front (Windows only allows that
            // for the process the user just interacted with, unless it passes the right on).
            if (NativeMethods.GetNamedPipeServerProcessId(pipe.SafePipeHandle.DangerousGetHandle(), out uint serverId))
            {
                NativeMethods.AllowSetForegroundWindow((int)serverId);
            }
            var payload = JsonSerializer.SerializeToUtf8Bytes(options.ToArguments());
            pipe.Write(payload);
            pipe.Flush();
            return true;
        }
        catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// Listens for later launches; <paramref name="onLaunch"/> runs on a background thread.
    public void Listen(Action<LaunchOptions> onLaunch)
    {
        var token = _stop.Token;
        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await using var pipe = new NamedPipeServerStream(Name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                                                                     PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await pipe.WaitForConnectionAsync(token);
                    using var buffer = new MemoryStream();
                    await pipe.CopyToAsync(buffer, token);
                    var args = JsonSerializer.Deserialize<string[]>(Encoding.UTF8.GetString(buffer.ToArray())) ?? [];
                    onLaunch(LaunchOptions.Parse(args));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
                {
                    // A broken message from one launch shouldn't stop later ones.
                }
            }
        }, token);
    }

    public void Dispose()
    {
        _stop.Cancel();
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released on another thread already; disposing is enough.
        }
        _mutex.Dispose();
    }
}
