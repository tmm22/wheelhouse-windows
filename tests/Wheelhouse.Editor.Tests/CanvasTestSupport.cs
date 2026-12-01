using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Tests;

/// A canvas controller over a test model, with helpers that take design coordinates and send the
/// pointer and keyboard events a user would (in view coordinates, like the WPF canvas does).
sealed class CanvasHarness : IDisposable
{
    /// Roughly the canvas area of a 1440 × 900 window with the sidebar and inspector open (the size
    /// the Mac walkthrough uses).
    public static readonly SizeD DefaultViewSize = new(820, 760);

    public CanvasHarness(Design? design = null, SizeD? viewSize = null, bool realText = false)
    {
        Env = new TestEnvironment();
        var services = realText
            ? new EditorServices
            {
                Preferences = Env.Preferences,
                Importer = Env.Importer,
                LogoFolders = Env.LogoFolders,
                BackgroundRemover = Env.Remover,
                TextMetrics = CoreTextMetrics.Shared,
                Time = Env.Clock,
            }
            : Env.Services;
        Model = new EditorModel(design ?? new Design(new SizeD(1080, 1080)), services);
        Canvas = new CanvasController(Model);
        Canvas.Viewport.SetViewSize(viewSize ?? DefaultViewSize);
    }

    public TestEnvironment Env { get; }
    public EditorModel Model { get; }
    public CanvasController Canvas { get; }
    public CanvasViewport Viewport => Canvas.Viewport;
    public UndoManager Undo => Model.UndoManager;

    /// Shows the design at 100% with design point (-100, -100) at the view's top-left, so
    /// view = design + 100.
    public CanvasHarness AtActualSize()
    {
        Viewport.ZoomTo(1);
        Viewport.SetOrigin(new PointD(-100, -100));
        return this;
    }

    public PointD V(PointD design) => Canvas.DesignToView(design);

    public Element E(Guid id) => Model.Design.FindElement(id)!;

    public Element Add(Element element)
    {
        Model.Add([element], null, "Add");
        Model.DeselectAll();
        return element;
    }

    public void Down(PointD design, CanvasModifiers modifiers = CanvasModifiers.None, int clicks = 1, PointerKind kind = PointerKind.Mouse,
                     CanvasPointerButton button = CanvasPointerButton.Primary) =>
        Canvas.PointerDown(V(design), modifiers, clicks, kind, button);

    public void Move(PointD design, CanvasModifiers modifiers = CanvasModifiers.None, PointerKind kind = PointerKind.Mouse) =>
        Canvas.PointerMove(V(design), modifiers, kind);

    public void Up(PointD design, CanvasModifiers modifiers = CanvasModifiers.None, PointerKind kind = PointerKind.Mouse) =>
        Canvas.PointerUp(V(design), modifiers, kind);

    public void Click(PointD design, CanvasModifiers modifiers = CanvasModifiers.None, int clicks = 1, PointerKind kind = PointerKind.Mouse)
    {
        Down(design, modifiers, clicks, kind);
        Up(design, modifiers, kind);
    }

    /// Presses at <paramref name="from"/>, moves there in 12 steps (as the Mac walkthrough does) and
    /// releases unless <paramref name="release"/> is false.
    public void Drag(PointD from, PointD to, CanvasModifiers modifiers = CanvasModifiers.None, PointerKind kind = PointerKind.Mouse,
                     bool release = true, int steps = 12)
    {
        Down(from, modifiers, 1, kind);
        DragTo(from, to, modifiers, kind, steps);
        if (release) Up(to, modifiers, kind);
    }

    public void DragTo(PointD from, PointD to, CanvasModifiers modifiers = CanvasModifiers.None, PointerKind kind = PointerKind.Mouse, int steps = 12)
    {
        for (int i = 1; i <= steps; i++)
        {
            double t = (double)i / steps;
            Move(new PointD(from.X + (to.X - from.X) * t, from.Y + (to.Y - from.Y) * t), modifiers, kind);
        }
    }

    public bool Key(CanvasKey key, CanvasModifiers modifiers = CanvasModifiers.None) => Canvas.KeyDown(key, modifiers);

    public void Dispose()
    {
        Canvas.Dispose();
        Env.Dispose();
    }
}

static class CanvasSnapshots
{
    /// Where snapshot PNGs go: $WHEELHOUSE_CANVAS_SNAPSHOTS, or CanvasSnapshots next to the tests.
    public static string Folder
    {
        get
        {
            var folder = Environment.GetEnvironmentVariable("WHEELHOUSE_CANVAS_SNAPSHOTS") is { Length: > 0 } custom
                ? custom
                : Path.Combine(AppContext.BaseDirectory, "CanvasSnapshots");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    public static string Save(SKImage image, string name)
    {
        var path = Path.Combine(Folder, name);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
        return path;
    }

    /// Colour of one pixel of an image.
    public static SKColor Pixel(SKImage image, int x, int y)
    {
        using var bitmap = SKBitmap.FromImage(image);
        return bitmap.GetPixel(x, y);
    }

    /// A PNG of a blue-to-orange gradient with a white circle, <paramref name="width"/> × <paramref name="height"/>.
    public static byte[] Photo(int width, int height)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height));
        var canvas = surface.Canvas;
        using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height),
            [CanvasTheme.BrandBlue, CanvasTheme.BrandOrange], SKShaderTileMode.Clamp);
        using var paint = new SKPaint { Shader = shader };
        canvas.DrawRect(0, 0, width, height, paint);
        using var white = new SKPaint { Color = SKColors.White, IsAntialias = true };
        canvas.DrawCircle(width / 2f, height / 2f, Math.Min(width, height) / 3f, white);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    /// A cut-out mask (PNG) keeping an ellipse in the middle, or the right half when <paramref name="rightHalf"/>.
    public static byte[] Mask(int width, int height, bool rightHalf = false)
    {
        var mask = new MaskBitmap(width, height);
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                double dx = (x + 0.5 - width / 2.0) / (width / 2.0), dy = (y + 0.5 - height / 2.0) / (height / 2.0);
                bool keep = rightHalf ? x >= width / 2 : dx * dx + dy * dy <= 0.8;
                mask.Pixels[y * width + x] = keep ? (byte)255 : (byte)0;
            }
        }
        return mask.PngData()!;
    }
}
