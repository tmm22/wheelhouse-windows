using System.IO;
using System.Text.Json;
using System.Windows;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// Where design windows open: the last window's position and size (remembered across launches,
/// like the Mac's window frame autosave), cascaded for each extra window, always kept on screen.
/// Small screens get a maximised window so nothing is cut off. The sidebar and inspector widths
/// and visibility are remembered beside it (<see cref="PaneLayout"/>), so new windows match the last.
public static class WindowPlacement
{
    sealed record Saved(double Left, double Top, double Width, double Height, bool Maximized);

    const double Cascade = 28;
    const double DefaultWidth = 1380, DefaultHeight = 880;

    static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Wheelhouse", "window.json");

    static string PanesPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Wheelhouse", "panes.json");

    /// The sidebar and inspector as the user last left them.
    public static PaneLayout LoadPanes() => PaneLayout.Load(PanesPath);

    /// Remembers the panes for the next window (and launch).
    public static void RememberPanes(PaneLayout layout) => layout.Save(PanesPath);

    /// Positions <paramref name="window"/> before it is shown.
    public static void Apply(Window window, Window? cascadeFrom)
    {
        var work = SystemParameters.WorkArea;
        window.WindowStartupLocation = WindowStartupLocation.Manual;

        if (cascadeFrom is { WindowState: WindowState.Normal })
        {
            window.Width = cascadeFrom.Width;
            window.Height = cascadeFrom.Height;
            window.Left = cascadeFrom.Left + Cascade;
            window.Top = cascadeFrom.Top + Cascade;
            if (window.Left + window.Width > work.Right || window.Top + window.Height > work.Bottom)
            {
                window.Left = work.Left + Cascade;
                window.Top = work.Top + Cascade;
            }
            KeepOnScreen(window);
            return;
        }

        if (Load() is { } saved && IsVisible(saved))
        {
            window.Width = Math.Max(window.MinWidth, saved.Width);
            window.Height = Math.Max(window.MinHeight, saved.Height);
            window.Left = saved.Left;
            window.Top = saved.Top;
            KeepOnScreen(window);
            if (saved.Maximized) window.WindowState = WindowState.Maximized;
            return;
        }

        // First run: a comfortable size centred on the primary screen, or maximised if it is small.
        if (work.Width < window.MinWidth + 120 || work.Height < window.MinHeight + 120)
        {
            window.Width = Math.Min(DefaultWidth, work.Width);
            window.Height = Math.Min(DefaultHeight, work.Height);
            window.Left = work.Left;
            window.Top = work.Top;
            window.WindowState = WindowState.Maximized;
            return;
        }
        window.Width = Math.Min(DefaultWidth, work.Width * 0.92);
        window.Height = Math.Min(DefaultHeight, work.Height * 0.92);
        window.Left = work.Left + (work.Width - window.Width) / 2;
        window.Top = work.Top + (work.Height - window.Height) / 2;
    }

    /// Records a window's normal (restored) bounds and whether it was maximised.
    public static void Remember(Window window)
    {
        try
        {
            var bounds = window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)
                : window.RestoreBounds;
            if (bounds.IsEmpty || !(bounds.Width > 0 && bounds.Height > 0)) return;
            var saved = new Saved(bounds.Left, bounds.Top, bounds.Width, bounds.Height, window.WindowState == WindowState.Maximized);
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(saved));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not remembering the position is harmless.
        }
    }

    static Saved? Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<Saved>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// Whether enough of the saved window would be on one of the current screens to grab it.
    static bool IsVisible(Saved saved)
    {
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                               SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var visible = Rect.Intersect(desktop, new Rect(saved.Left, saved.Top, saved.Width, saved.Height));
        return !visible.IsEmpty && visible.Width >= 200 && visible.Height >= 120 && saved.Top >= desktop.Top;
    }

    /// Shrinks and moves the window so its title bar and edges are on the desktop.
    static void KeepOnScreen(Window window)
    {
        var desktop = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                               SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        var work = SystemParameters.WorkArea;
        // A window larger than the primary work area is only kept when the desktop spans more screens.
        var limit = desktop.Width > work.Width || desktop.Height > work.Height ? desktop : work;
        window.Width = Math.Min(window.Width, limit.Width);
        window.Height = Math.Min(window.Height, limit.Height);
        window.Left = Math.Clamp(window.Left, limit.Left, limit.Right - window.Width);
        window.Top = Math.Clamp(window.Top, limit.Top, limit.Bottom - window.Height);
    }
}
