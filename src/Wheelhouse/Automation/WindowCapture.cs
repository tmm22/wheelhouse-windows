using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wheelhouse.Imaging;

namespace Wheelhouse.Automation;

/// Screenshots of single windows for the automated walkthrough, as they look on screen: title bar,
/// Fluent backdrop and all (the Mac's <c>screencapture -l</c>). Copies the window's rectangle from
/// the screen; if that comes back blank (a locked or headless session), asks the window to draw
/// itself with PrintWindow, and as a last resort renders the WPF content without the title bar.
static partial class WindowCapture
{
    /// How the last screenshot was taken ("screen", "PrintWindow" or "WPF render"), for the log.
    public static string LastMethod { get; private set; } = "";

    /// Saves <paramref name="window"/> as a PNG. Returns the size captured, in pixels.
    public static (int Width, int Height) Save(Window window, string path)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        BitmapSource? image = null;
        if (hwnd != 0 && VisibleBounds(hwnd) is { } bounds)
        {
            image = FromScreen(bounds);
            LastMethod = "screen";
            if (image is null || IsBlank(image))
            {
                image = FromPrintWindow(hwnd, bounds);
                LastMethod = "PrintWindow";
            }
        }
        if (image is null || IsBlank(image))
        {
            image = FromWpf(window);
            LastMethod = "WPF render";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, BitmapConversion.ToPng(image));
        return (image.PixelWidth, image.PixelHeight);
    }

    /// Saves an open popup (such as the colour picker) as a PNG: as it looks on screen, or, when the
    /// screen can't be read, its WPF content drawn on the theme's background.
    public static (int Width, int Height) SavePopup(FrameworkElement content, string path)
    {
        BitmapSource? image = null;
        if (PresentationSource.FromVisual(content) is HwndSource { Handle: var hwnd } && hwnd != 0 && VisibleBounds(hwnd) is { } bounds)
        {
            image = FromScreen(bounds);
            LastMethod = "screen";
        }
        if (image is null || IsBlank(image))
        {
            var root = PresentationSource.FromVisual(content)?.RootVisual as FrameworkElement ?? content;
            image = Render(root, root.ActualWidth, root.ActualHeight,
                           Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White);
            LastMethod = "WPF render";
        }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, BitmapConversion.ToPng(image));
        return (image.PixelWidth, image.PixelHeight);
    }

    /// The window's rectangle on screen in physical pixels, without the invisible resize borders
    /// (DWM's extended frame bounds), clipped to the desktop.
    static Int32Rect? VisibleBounds(nint hwnd)
    {
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var rect, Marshal.SizeOf<RECT>()) != 0 &&
            !GetWindowRect(hwnd, out rect))
        {
            return null;
        }
        int screenLeft = GetSystemMetrics(SM_XVIRTUALSCREEN), screenTop = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int screenRight = screenLeft + GetSystemMetrics(SM_CXVIRTUALSCREEN), screenBottom = screenTop + GetSystemMetrics(SM_CYVIRTUALSCREEN);
        int left = Math.Max(rect.Left, screenLeft), top = Math.Max(rect.Top, screenTop);
        int right = Math.Min(rect.Right, screenRight), bottom = Math.Min(rect.Bottom, screenBottom);
        if (right - left < 8 || bottom - top < 8) return null;
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    /// Copies a rectangle of the screen (what DWM has composed, including other windows on top).
    static BitmapSource? FromScreen(Int32Rect bounds)
    {
        nint screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            return Copy(screen, bounds.Width, bounds.Height, (memory, _) =>
                BitBlt(memory, 0, 0, bounds.Width, bounds.Height, screen, bounds.X, bounds.Y, SRCCOPY | CAPTUREBLT));
        }
        finally
        {
            ReleaseDC(0, screen);
        }
    }

    /// Has the window draw itself (works when it's covered or the screen can't be read), then crops
    /// to the visible frame.
    static BitmapSource? FromPrintWindow(nint hwnd, Int32Rect bounds)
    {
        if (!GetWindowRect(hwnd, out var whole)) return null;
        int width = whole.Right - whole.Left, height = whole.Bottom - whole.Top;
        if (width <= 0 || height <= 0) return null;
        nint screen = GetDC(0);
        if (screen == 0) return null;
        try
        {
            var full = Copy(screen, width, height, (memory, _) => PrintWindow(hwnd, memory, PW_RENDERFULLCONTENT));
            if (full is null) return null;
            int x = Math.Clamp(bounds.X - whole.Left, 0, width - 1), y = Math.Clamp(bounds.Y - whole.Top, 0, height - 1);
            int w = Math.Min(bounds.Width, width - x), h = Math.Min(bounds.Height, height - y);
            return w > 0 && h > 0 ? Freeze(new CroppedBitmap(full, new Int32Rect(x, y, w, h))) : full;
        }
        finally
        {
            ReleaseDC(0, screen);
        }
    }

    /// The window's WPF content only (no title bar). Always works, so it's the last resort.
    static BitmapSource FromWpf(Window window)
    {
        var content = window.Content as FrameworkElement;
        var target = (Visual?)content ?? window;
        double width = content?.ActualWidth ?? window.ActualWidth, height = content?.ActualHeight ?? window.ActualHeight;
        // The Fluent window background can be see-through (Mica), so draw on the window's brush first.
        var background = window.Background is SolidColorBrush { Color.A: 255 } solid ? solid
            : SystemParameters.HighContrast ? SystemColors.WindowBrush
            : Application.Current.TryFindResource("SolidBackgroundFillColorBaseBrush") as Brush ?? Brushes.White;
        return Render(target, width, height, background);
    }

    /// Draws <paramref name="target"/> on <paramref name="background"/> at the screen's resolution.
    static BitmapSource Render(Visual target, double width, double height, Brush background)
    {
        var dpi = VisualTreeHelper.GetDpi(target);
        int pixelWidth = Math.Max(1, (int)Math.Ceiling(width * dpi.DpiScaleX));
        int pixelHeight = Math.Max(1, (int)Math.Ceiling(height * dpi.DpiScaleY));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(background, null, new Rect(0, 0, width, height));
            context.DrawRectangle(new VisualBrush(target) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top },
                                  null, new Rect(0, 0, width, height));
        }
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * dpi.DpiScaleX, 96 * dpi.DpiScaleY, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return Freeze(bitmap);
    }

    /// Runs a GDI drawing call into a fresh bitmap and returns the pixels (alpha ignored).
    static BitmapSource? Copy(nint referenceDc, int width, int height, Func<nint, nint, bool> draw)
    {
        nint memory = CreateCompatibleDC(referenceDc);
        if (memory == 0) return null;
        nint bitmap = CreateCompatibleBitmap(referenceDc, width, height);
        if (bitmap == 0)
        {
            DeleteDC(memory);
            return null;
        }
        nint previous = SelectObject(memory, bitmap);
        try
        {
            if (!draw(memory, bitmap)) return null;
            SelectObject(memory, previous);
            previous = 0;
            var info = new BITMAPINFOHEADER
            {
                biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
                biWidth = width,
                biHeight = -height, // top-down rows
                biPlanes = 1,
                biBitCount = 32,
                biCompression = BI_RGB,
            };
            var pixels = new byte[width * height * 4];
            int rows = GetDIBits(memory, bitmap, 0, (uint)height, pixels, ref info, DIB_RGB_COLORS);
            if (rows != height) return null;
            return Freeze(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, width * 4));
        }
        finally
        {
            if (previous != 0) SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
        }
    }

    /// True when every pixel has the same colour (nothing was captured).
    static bool IsBlank(BitmapSource image)
    {
        var source = image.Format == PixelFormats.Bgr32 || image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32
            ? image
            : new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = source.PixelWidth * 4;
        var pixels = new byte[stride * source.PixelHeight];
        source.CopyPixels(pixels, stride, 0);
        var span = MemoryMarshal.Cast<byte, uint>(pixels);
        uint first = span[0] & 0x00FFFFFF;
        foreach (uint pixel in span)
        {
            if ((pixel & 0x00FFFFFF) != first) return false;
        }
        return true;
    }

    static T Freeze<T>(T bitmap) where T : Freezable
    {
        if (bitmap.CanFreeze) bitmap.Freeze();
        return bitmap;
    }

    // MARK: - Win32

    const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    const uint SRCCOPY = 0x00CC0020;
    const uint CAPTUREBLT = 0x40000000;
    const uint PW_RENDERFULLCONTENT = 0x00000002;
    const uint BI_RGB = 0;
    const uint DIB_RGB_COLORS = 0;
    const int SM_XVIRTUALSCREEN = 76, SM_YVIRTUALSCREEN = 77, SM_CXVIRTUALSCREEN = 78, SM_CYVIRTUALSCREEN = 79;

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int biSize;
        public int biWidth;
        public int biHeight;
        public short biPlanes;
        public short biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [LibraryImport("dwmapi.dll")]
    private static partial int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT value, int size);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetrics(int index);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint hwnd, nint dc);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PrintWindow(nint hwnd, nint dc, uint flags);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint rop);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BITMAPINFOHEADER info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint gdiObject);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);
}
