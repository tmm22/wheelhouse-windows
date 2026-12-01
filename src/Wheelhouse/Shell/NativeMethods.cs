using System.Runtime.InteropServices;

namespace Wheelhouse.Shell;

/// The few Win32 calls WPF doesn't wrap.
internal static partial class NativeMethods
{
    /// Groups the app's windows and Jump List under <see cref="AppIdentity.AppUserModelId"/>.
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    internal static partial int SetCurrentProcessExplicitAppUserModelID(string appId);

    /// Lets the running instance bring its window to the front when a second launch hands it files.
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool AllowSetForegroundWindow(int processId);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetNamedPipeServerProcessId(nint pipe, out uint serverProcessId);

    /// The reason Windows shows for Wheelhouse on its "apps are preventing sign-out/restart" screen.
    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShutdownBlockReasonCreate(nint window, string reason);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool ShutdownBlockReasonDestroy(nint window);
}
