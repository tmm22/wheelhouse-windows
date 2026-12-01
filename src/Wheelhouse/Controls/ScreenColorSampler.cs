using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Wheelhouse.Core;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Controls;

/// "Pick colour from screen": a magnifier that follows the pointer anywhere on any screen (the
/// canvas, a photo in another app, a web page) and picks the colour of the pixel under it.
///
/// • Click picks; right-click or Esc cancels. The click is kept from reaching whatever is under the
///   pointer (a low-level mouse hook swallows it), so picking never clicks into another app.
/// • For anyone who can't click precisely: the arrow keys move the pointer by one pixel (Shift: ten)
///   and Enter or Space picks.
/// • Pixels are read in physical screen pixels (the app is per-monitor DPI aware), so it is exact on
///   every monitor whatever its scaling. The magnifier keeps itself out of what it samples (it is
///   excluded from screen capture, and sits beside the pointer, never under it).
/// • Narrator hears the colour under the pointer as it changes.
sealed partial class ScreenColorSampler : Window
{
    /// Screen pixels across the magnifier (odd, so one sits in the middle).
    const int Cells = 11;
    /// Size of one magnified pixel, in DIPs.
    const double CellSize = 12;
    /// Gap between the pointer and the magnifier, in physical pixels.
    const int PointerGap = 28;

    static ScreenColorSampler? s_active;

    readonly TaskCompletionSource<RGBAColor?> _result = new();
    readonly WriteableBitmap _pixels = new(Cells, Cells, 96, 96, PixelFormats.Bgra32, null);
    readonly Border _swatch = new() { Width = 28, Height = 28, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1) };
    readonly TextBlock _hex = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
    /// The colour in words ("Colour #4E88CA, …"), read out by Narrator as the pointer moves.
    readonly TextBlock _announcement = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, MaxWidth = Cells * CellSize, Margin = new Thickness(0, 6, 0, 0) };
    nint _hook;
    nint _handle;
    Point32 _pointer;
    RGBAColor _color = RGBAColor.Black;
    bool _updateQueued;
    bool _finishing;
    bool _done;

    ScreenColorSampler()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Title = "Pick a colour from the screen";
        AutomationProperties.SetName(this, Title);
        AutomationProperties.SetHelpText(this, "Move the pointer, or use the arrow keys (Shift for 10 pixels). Click, or press Enter, to pick. Esc cancels.");
        Content = BuildContent();
        _swatch.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");
        SourceInitialized += (_, _) => Start();
        Deactivated += (_, _) => Finish(null);
        PreviewKeyDown += KeyPressed;
    }

    /// Lets the user pick a colour anywhere on screen. Null if they cancelled.
    public static Task<RGBAColor?> PickAsync()
    {
        if (s_active is { } running) return running._result.Task;
        var sampler = new ScreenColorSampler();
        s_active = sampler;
        sampler.Left = -10_000; // placed beside the pointer once it has a window handle
        sampler.Top = -10_000;
        sampler.Show();
        sampler.Activate();
        sampler.Focus();
        return sampler._result.Task;
    }

    FrameworkElement BuildContent()
    {
        var magnified = new Image { Source = _pixels, Width = Cells * CellSize, Height = Cells * CellSize, Stretch = Stretch.Fill };
        System.Windows.Media.RenderOptions.SetBitmapScalingMode(magnified, BitmapScalingMode.NearestNeighbor);
        // The pixel that gets picked, outlined in black and white so it shows on any colour.
        double middle = (Cells - 1) / 2 * CellSize;
        var outer = new Rectangle { Width = CellSize + 2, Height = CellSize + 2, Stroke = Brushes.Black, StrokeThickness = 1.5 };
        var inner = new Rectangle { Width = CellSize, Height = CellSize, Stroke = Brushes.White, StrokeThickness = 1 };
        var marks = new Canvas { Width = Cells * CellSize, Height = Cells * CellSize, IsHitTestVisible = false };
        Canvas.SetLeft(outer, middle - 1);
        Canvas.SetTop(outer, middle - 1);
        Canvas.SetLeft(inner, middle);
        Canvas.SetTop(inner, middle);
        marks.Children.Add(outer);
        marks.Children.Add(inner);
        var lens = new Grid { ClipToBounds = true };
        lens.Children.Add(magnified);
        lens.Children.Add(marks);
        var lensFrame = new Border { Child = lens, CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), ClipToBounds = true };
        lensFrame.SetResourceReference(Border.BorderBrushProperty, "ControlStrongStrokeColorDefaultBrush");

        var colorRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        colorRow.Children.Add(_swatch);
        colorRow.Children.Add(_hex);
        var help = new TextBlock
        {
            Text = "Click or press Enter to pick.\nArrow keys move 1 pixel (Shift: 10).\nEsc cancels.",
            Margin = new Thickness(0, 8, 0, 0),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap,
            MaxWidth = Cells * CellSize,
        };
        help.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");

        var stack = new StackPanel();
        stack.Children.Add(lensFrame);
        stack.Children.Add(colorRow);
        stack.Children.Add(_announcement);
        stack.Children.Add(help);
        LiveRegion.SetAnnouncesChanges(_announcement, true);
        var chrome = new Border
        {
            Child = stack,
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(8),
            Focusable = true,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 3, Opacity = 0.25 },
        };
        chrome.SetResourceReference(Border.BackgroundProperty, "SolidBackgroundFillColorBaseBrush");
        chrome.SetResourceReference(Border.BorderBrushProperty, "SurfaceStrokeColorDefaultBrush");
        chrome.SetResourceReference(TextElement.ForegroundProperty, "TextFillColorPrimaryBrush");
        return chrome;
    }

    unsafe void Start()
    {
        _handle = new WindowInteropHelper(this).Handle;
        // Keep the magnifier itself out of screen reads (Windows 10 2004 and later).
        SetWindowDisplayAffinity(_handle, ExcludeFromCapture);
        _hook = SetWindowsHookExW(MouseLowLevel, (nint)(delegate* unmanaged<int, nint, nint, nint>)&HookCallback, GetModuleHandleW(null), 0);
        if (_hook == 0)
        {
            // Clicks then reach whatever is under the pointer (which ends picking); the keyboard still works.
            Wheelhouse.Shell.ErrorLog.Write("Screen colour picker", new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError()));
        }
        if (GetCursorPos(out var pointer)) Update(pointer);
    }

    // MARK: - Pointer

    /// Runs on the UI thread for every mouse event anywhere on the desktop; returns quickly.
    [UnmanagedCallersOnly]
    static nint HookCallback(int code, nint message, nint data)
    {
        var sampler = s_active;
        if (code < 0 || sampler is null || sampler._done) return CallNextHookEx(0, code, message, data);
        try
        {
            var info = Marshal.PtrToStructure<MouseHookInfo>(data);
            switch ((int)message)
            {
                case PointerMoved:
                    sampler.QueueUpdate(info.Point);
                    break;
                case LeftButtonDown when !sampler._finishing:
                    sampler._finishing = true;
                    sampler.Dispatcher.BeginInvoke(() => sampler.PickAt(info.Point), DispatcherPriority.Input);
                    return 1;
                case LeftButtonUp:
                    return 1; // the other half of the picking click
                case RightButtonDown:
                    sampler._finishing = true;
                    sampler.Dispatcher.BeginInvoke(() => sampler.Finish(null), DispatcherPriority.Input);
                    return 1;
                case RightButtonUp:
                    return 1;
            }
        }
        catch (Exception e)
        {
            // An exception can't leave a hook (it would end the process); the click goes through instead.
            Wheelhouse.Shell.ErrorLog.Write("Screen colour picker", e);
        }
        return CallNextHookEx(0, code, message, data);
    }

    void QueueUpdate(Point32 pointer)
    {
        _pointer = pointer;
        if (_updateQueued) return;
        _updateQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _updateQueued = false;
            if (!_done) Update(_pointer);
        }, DispatcherPriority.Input);
    }

    /// Reads the pixels around <paramref name="pointer"/>, shows them magnified and moves the
    /// magnifier beside the pointer, on the same monitor.
    void Update(Point32 pointer)
    {
        _pointer = pointer;
        var pixels = ReadScreen(pointer.X - Cells / 2, pointer.Y - Cells / 2);
        if (pixels is not null)
        {
            _pixels.WritePixels(new Int32Rect(0, 0, Cells, Cells), pixels, Cells * 4, 0);
            int middle = (Cells / 2 * Cells + Cells / 2) * 4;
            _color = new RGBAColor(pixels[middle + 2] / 255.0, pixels[middle + 1] / 255.0, pixels[middle] / 255.0);
            _swatch.Background = new SolidColorBrush(Color.FromRgb(pixels[middle + 2], pixels[middle + 1], pixels[middle]));
            _hex.Text = ColorText.Hex(_color);
            _announcement.Text = ColorText.AccessibleName(_color);
        }
        Place(pointer);
    }

    void Place(Point32 pointer)
    {
        if (_handle == 0 || !GetWindowRect(_handle, out var bounds)) return;
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        var monitor = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        var area = GetMonitorInfoW(MonitorFromPoint(pointer, MonitorDefaultToNearest), ref monitor) ? monitor.Work : new Rect32 { Right = int.MaxValue, Bottom = int.MaxValue };
        int x = pointer.X + PointerGap, y = pointer.Y + PointerGap;
        if (x + width > area.Right) x = pointer.X - PointerGap - width;
        if (y + height > area.Bottom) y = pointer.Y - PointerGap - height;
        x = Math.Max(area.Left, x);
        y = Math.Max(area.Top, y);
        SetWindowPos(_handle, TopMost, x, y, 0, 0, NoSize | NoActivate);
    }

    // MARK: - Keyboard

    void KeyPressed(object sender, KeyEventArgs e)
    {
        int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left: MovePointer(-step, 0); break;
            case Key.Right: MovePointer(step, 0); break;
            case Key.Up: MovePointer(0, -step); break;
            case Key.Down: MovePointer(0, step); break;
            case Key.Enter or Key.Space: PickAt(_pointer); break;
            case Key.Escape: Finish(null); break;
            default: return;
        }
        e.Handled = true;
    }

    void MovePointer(int dx, int dy)
    {
        if (!GetCursorPos(out var pointer)) pointer = _pointer;
        SetCursorPos(pointer.X + dx, pointer.Y + dy);
        Update(GetCursorPos(out var moved) ? moved : new Point32 { X = pointer.X + dx, Y = pointer.Y + dy });
    }

    // MARK: - Finishing

    void PickAt(Point32 pointer)
    {
        Update(pointer);
        Finish(_color);
    }

    void Finish(RGBAColor? color)
    {
        if (_done) return;
        _done = true;
        if (_hook != 0) UnhookWindowsHookEx(_hook);
        _hook = 0;
        if (ReferenceEquals(s_active, this)) s_active = null;
        _result.TrySetResult(color);
        Close();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        Finish(null);
    }

    // MARK: - Reading the screen

    /// The Cells × Cells pixels from (left, top), in physical screen pixels, as BGRA (alpha 255).
    static byte[]? ReadScreen(int left, int top)
    {
        nint screen = GetDC(0);
        if (screen == 0) return null;
        nint memory = CreateCompatibleDC(screen);
        nint bitmap = CreateCompatibleBitmap(screen, Cells, Cells);
        try
        {
            nint previous = SelectObject(memory, bitmap);
            bool copied = BitBlt(memory, 0, 0, Cells, Cells, screen, left, top, SourceCopy | CaptureBlt);
            SelectObject(memory, previous);
            if (!copied) return null;
            var info = new BitmapInfo
            {
                Size = BitmapInfoHeaderSize,
                Width = Cells,
                Height = -Cells, // top-down
                Planes = 1,
                BitCount = 32,
            };
            var pixels = new byte[Cells * Cells * 4];
            if (GetDIBits(memory, bitmap, 0, Cells, pixels, ref info, 0) == 0) return null;
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            return pixels;
        }
        finally
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(0, screen);
        }
    }

    // MARK: - Win32

    const int MouseLowLevel = 14;
    const int PointerMoved = 0x0200, LeftButtonDown = 0x0201, LeftButtonUp = 0x0202, RightButtonDown = 0x0204, RightButtonUp = 0x0205;
    const uint ExcludeFromCapture = 0x11;
    const uint NoSize = 0x0001, NoActivate = 0x0010;
    const uint MonitorDefaultToNearest = 2;
    const uint SourceCopy = 0x00CC0020, CaptureBlt = 0x40000000;
    static readonly nint TopMost = -1;

    [StructLayout(LayoutKind.Sequential)]
    struct Point32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect32
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MouseHookInfo
    {
        public Point32 Point;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public Rect32 Monitor;
        public Rect32 Work;
        public uint Flags;
    }

    /// BITMAPINFOHEADER's size; <see cref="BitmapInfo"/> is that header plus one colour entry.
    const int BitmapInfoHeaderSize = 40;

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
        public uint Colors;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetWindowsHookExW(int hookType, nint callback, nint module, uint threadId);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnhookWindowsHookEx(nint hook);

    [LibraryImport("user32.dll")]
    private static partial nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out Point32 point);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetCursorPos(int x, int y);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowDisplayAffinity(nint window, uint affinity);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint window, out Rect32 rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromPoint(Point32 point, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    private static partial nint GetDC(nint window);

    [LibraryImport("user32.dll")]
    private static partial int ReleaseDC(nint window, nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleDC(nint dc);

    [LibraryImport("gdi32.dll")]
    private static partial nint CreateCompatibleBitmap(nint dc, int width, int height);

    [LibraryImport("gdi32.dll")]
    private static partial nint SelectObject(nint dc, nint item);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool BitBlt(nint destination, int x, int y, int width, int height, nint source, int sourceX, int sourceY, uint operation);

    [LibraryImport("gdi32.dll")]
    private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, [Out] byte[] bits, ref BitmapInfo info, uint usage);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteObject(nint item);

    [LibraryImport("gdi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeleteDC(nint dc);
}
