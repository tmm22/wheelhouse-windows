using System.Windows;
using System.Windows.Threading;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;
using Wheelhouse.Shell;

namespace Wheelhouse;

/// Starts Wheelhouse: one running copy per user, crash recovery, then a window per document.
public partial class App : Application
{
    SingleInstance? _instance;

    /// What Wheelhouse was started with (files, <c>--snapshot-dir</c>, <c>--theme</c>), for the
    /// automated walkthrough and anything else that needs it.
    public static LaunchOptions Options { get; private set; } = LaunchOptions.Empty;

    public static DocumentController? Documents { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Options = LaunchOptions.Parse(e.Args);
        NativeMethods.SetCurrentProcessExplicitAppUserModelID(AppIdentity.AppUserModelId);

        _instance = SingleInstance.TryAcquire();
        if (_instance is null && SingleInstance.SendToPrimary(Options))
        {
            Shutdown();
            return;
        }

        if (Options.Theme is { } theme) ThemeMode = theme == ThemeOverride.Dark ? ThemeMode.Dark : ThemeMode.Light;
        PlatformImaging.Register();
        DispatcherUnhandledException += ReportUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ErrorLog.Write("Unhandled exception (terminating)", args.ExceptionObject as Exception ?? new Exception(args.ExceptionObject?.ToString()));
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            ErrorLog.Write("Unobserved task exception", args.Exception);
            args.SetObserved();
        };
        // Build the font catalogue in the background so the first text and font picker are quick.
        _ = Wheelhouse.Core.FontResolver.WarmUpAsync();

        var library = LogoLibraryModel.Shared;
        Activated += (_, _) => _ = library.ReloadIfChanged();
        Documents = new DocumentController(Preferences.Shared, library);
        SessionEnding += (_, args) => Documents.SessionEnding(args);
        try
        {
            DocumentController.ConfigureJumpList(this);
        }
        catch (Exception error) when (error is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // Without a Jump List everything else still works.
        }
        Documents.Start(Options);
        if (Options.SnapshotDirectory is { } snapshots) Automation.Walkthrough.Start(snapshots, Documents);

        _instance?.Listen(options => Dispatcher.InvokeAsync(() => Documents.HandleLaunch(options)));
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }

    /// Keeps the app running after an unexpected error, telling the user what happened. Unsaved
    /// work is also in the autosave folder, so it can be recovered if things go badly wrong.
    void ReportUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        ErrorLog.Write("Unhandled exception on the UI thread", e.Exception);
        var owner = Windows.OfType<Window>().FirstOrDefault(w => w.IsActive);
        var message = $"Something went wrong: {e.Exception.Message}\n\nYour designs are still open. If anything looks wrong, save a copy with File ▸ Save As.";
        if (owner is not null) MessageBox.Show(owner, message, AppIdentity.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        else MessageBox.Show(message, AppIdentity.ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
