namespace Wheelhouse.Shell;

/// Names Windows uses to tie files, the taskbar and the Jump List to Wheelhouse. The installer
/// registers the same values (file association and Start menu shortcut).
public static class AppIdentity
{
    /// Taskbar grouping and Jump List identity (set on the process and on the Start menu shortcut).
    public const string AppUserModelId = "WheelieMods.Wheelhouse";

    /// ProgID the installer registers for .wheelhouse files; its open command is
    /// <c>"…\Wheelhouse.exe" "%1"</c>.
    public const string ProgId = "Wheelhouse.Design";

    /// ProgID the installer offers in Explorer's "Open with" for SVGs and images (never as their
    /// default app); opening one starts a new design from it.
    public const string ImageProgId = "Wheelhouse.Image";

    public const string FileExtension = ".wheelhouse";

    public const string ProductName = "Wheelhouse";
}
