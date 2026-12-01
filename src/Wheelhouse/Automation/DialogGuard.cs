using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using Wheelhouse.Shell;

namespace Wheelhouse.Automation;

/// Keeps the walkthrough from stalling on a dialog nobody will answer: every second it looks for
/// message boxes (an error, a failed import) and Wheelhouse's own question dialogs, reports each one
/// as a failure with its text, and closes it. Runs on a dispatcher timer, so it also works while a
/// modal dialog's message loop is running.
sealed partial class DialogGuard : IDisposable
{
    const string MessageBoxClass = "#32770";
    const int WM_CLOSE = 0x0010;
    const int WM_COMMAND = 0x0111;
    const int IDOK = 1, IDCANCEL = 2;
    const int MessageTextId = 0xFFFF;

    readonly DispatcherTimer _timer;
    readonly Action<string> _report;
    readonly Dictionary<nint, int> _attempts = [];
    readonly HashSet<Window> _reported = [];

    public DialogGuard(Dispatcher dispatcher, Action<string> report)
    {
        _report = report;
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (_, _) => Sweep(), dispatcher);
        _timer.Start();
    }

    /// Closes any unexpected dialog now. Returns how many were found.
    public int Sweep()
    {
        int found = 0;
        try
        {
            found += SweepPromptDialogs();
            found += SweepMessageBoxes();
        }
        catch (Exception e) when (e is InvalidOperationException or ExternalException)
        {
            // Try again on the next tick.
        }
        return found;
    }

    int SweepPromptDialogs()
    {
        int found = 0;
        foreach (var dialog in Application.Current.Windows.OfType<PromptDialog>().ToList())
        {
            if (!dialog.IsVisible) continue;
            found++;
            if (_reported.Add(dialog)) _report($"{dialog.Title}: {AutomationProperties.GetName(dialog)}");
            dialog.Close(); // answers with the dialog's cancel choice
        }
        return found;
    }

    int SweepMessageBoxes()
    {
        int found = 0;
        uint thread = GetCurrentThreadId();
        uint process = (uint)Environment.ProcessId;
        nint hwnd = 0;
        while ((hwnd = FindWindowExW(0, hwnd, MessageBoxClass, null)) != 0)
        {
            if (GetWindowThreadProcessId(hwnd, out uint owner) != thread || owner != process || !IsWindowVisible(hwnd)) continue;
            found++;
            _attempts.TryGetValue(hwnd, out int attempts);
            _attempts[hwnd] = attempts + 1;
            if (attempts == 0) _report($"{WindowText(hwnd)}: {MessageText(hwnd)}");
            // WM_CLOSE answers most message boxes; OK and Cancel cover the rest.
            int message = attempts % 3;
            if (message == 0) PostMessageW(hwnd, WM_CLOSE, 0, 0);
            else PostMessageW(hwnd, WM_COMMAND, message == 1 ? IDOK : IDCANCEL, 0);
        }
        return found;
    }

    static unsafe string WindowText(nint hwnd)
    {
        char* buffer = stackalloc char[256];
        int length = GetWindowTextW(hwnd, buffer, 256);
        return new string(buffer, 0, Math.Max(0, length));
    }

    /// The message of a standard message box (its static text control).
    static unsafe string MessageText(nint hwnd)
    {
        char* buffer = stackalloc char[2048];
        int length = (int)GetDlgItemTextW(hwnd, MessageTextId, buffer, 2048);
        return new string(buffer, 0, Math.Max(0, length));
    }

    public void Dispose() => _timer.Stop();

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindWindowExW(nint parent, nint after, string? className, string? windowName);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint hwnd, out uint processId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint hwnd);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetWindowTextW(nint hwnd, char* text, int maxCount);

    [LibraryImport("user32.dll")]
    private static unsafe partial uint GetDlgItemTextW(nint dialog, int itemId, char* text, int maxCount);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint hwnd, int message, nint wParam, nint lParam);

    [LibraryImport("kernel32.dll")]
    private static partial uint GetCurrentThreadId();
}
