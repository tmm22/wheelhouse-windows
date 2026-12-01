using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Xps.Packaging;
using SkiaSharp;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Shell;

/// The printer, paper and Page Setup choices of one window, kept for the next Print.
public sealed class PrintSetup
{
    public PrintQueue? Queue { get; set; }
    /// Paper size and orientation (and anything else chosen in the printer's own dialogs).
    public PrintTicket? Ticket { get; set; }
    public PageSetupOptions Options { get; set; } = PageSetupOptions.Default;
}

/// The paper as the printer will use it, in 1/96 inch: its size turned to the ticket's orientation,
/// and the part the printer can print on (null when the driver doesn't say).
public readonly record struct PrintPage(SizeD Size, RectD? Imageable, int Dpi)
{
    /// Highest resolution used for the parts drawn as images; more only costs memory.
    const int MaxDpi = 600;

    /// The page <paramref name="queue"/> prints with <paramref name="ticket"/>.
    public static PrintPage For(PrintQueue queue, PrintTicket ticket, Size fallbackSize)
    {
        var capabilities = queue.GetPrintCapabilities(ticket);
        double width = capabilities.OrientedPageMediaWidth ?? fallbackSize.Width;
        double height = capabilities.OrientedPageMediaHeight ?? fallbackSize.Height;
        RectD? imageable = capabilities.PageImageableArea is { } area
            ? new RectD(area.OriginWidth, area.OriginHeight, area.ExtentWidth, area.ExtentHeight)
            : null;
        int dpi = Math.Clamp(ticket.PageResolution?.X ?? 300, 150, MaxDpi);
        return new PrintPage(new SizeD(width, height), imageable, dpi);
    }
}

/// Prints the artboard as vectors, like the Mac: Core's renderer draws into an XPS document through
/// Skia's XPS back end, which is sent to the printer with the Print dialog's ticket (printer,
/// copies, paper, orientation). Translucent elements, shadows and colour emoji, which XPS can't
/// express the way Core draws them, go in as images at the printer's resolution. If the XPS route
/// fails, the reason goes to the error log and the page is printed as one high-resolution image.
///
/// The design is placed by Page Setup's choices (<see cref="PrintLayout"/>): actual size (96 design
/// pixels = 1 inch, which is also WPF's unit) shrunk to fit by default, centred on the paper.
public static class DesignPrinter
{
    /// File ▸ Page Setup…: paper, orientation, margins and scaling for this window's prints.
    public static void PageSetup(Window owner, DesignDocument document, PrintSetup setup)
    {
        document.Model.EndTextEditing(commit: true);
        new PageSetupWindow(document.Model.Design, setup) { Owner = owner }.ShowDialog();
    }

    /// Shows the Print dialog and prints. Errors are reported to the user.
    public static void Print(Window owner, DesignDocument document, PrintSetup setup)
    {
        document.Model.EndTextEditing(commit: true);
        var design = document.Model.Design;
        var dialog = CreateDialog(design, setup);
        if (dialog.ShowDialog() != true) return;
        setup.Queue = dialog.PrintQueue;
        setup.Ticket = dialog.PrintTicket;
        try
        {
            var page = PrintPage.For(dialog.PrintQueue, dialog.PrintTicket, new Size(dialog.PrintableAreaWidth, dialog.PrintableAreaHeight));
            var placement = PrintLayout.Place(design.Size, page.Size, page.Imageable, setup.Options.Margin, setup.Options.Scaling);
            if (!PrintVectors(dialog.PrintQueue, dialog.PrintTicket, design, page, placement, document.DisplayName))
            {
                PrintImage(dialog.PrintQueue, dialog.PrintTicket, design, page, placement, document.DisplayName);
            }
        }
        catch (PrintingCanceledException)
        {
            // Cancelled from the printer's own dialog.
        }
        catch (Exception error) when (error is PrintSystemException or InvalidOperationException or ExportException or IOException)
        {
            MessageBox.Show(owner, error.Message, "The design couldn't be printed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// The Print dialog, starting from Page Setup's printer and paper (or the design's orientation).
    static PrintDialog CreateDialog(Design design, PrintSetup setup)
    {
        var dialog = new PrintDialog { UserPageRangeEnabled = false };
        if (setup.Queue is { } queue) dialog.PrintQueue = queue;
        if (setup.Ticket is { } ticket) dialog.PrintTicket = ticket.Clone();
        dialog.PrintTicket.PageOrientation = PrintLayout.IsLandscape(design.Size, setup.Options.Orientation)
            ? PageOrientation.Landscape
            : PageOrientation.Portrait;
        return dialog;
    }

    // MARK: - Vectors (XPS)

    /// Prints through an XPS document drawn by Skia. False (with the reason in the error log) when
    /// that isn't possible here, so the caller prints an image instead.
    static bool PrintVectors(PrintQueue queue, PrintTicket ticket, Design design, PrintPage page, PrintPlacement placement, string title)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Wheelhouse print {Guid.NewGuid():N}.xps");
        try
        {
            if (!WriteXps(path, design, page, placement))
            {
                ErrorLog.Write("Printing as vectors", new NotSupportedException("SkiaSharp couldn't create an XPS document; printing an image instead."));
                return false;
            }
            using var xps = new XpsDocument(path, FileAccess.Read);
            var sequence = xps.GetFixedDocumentSequence() ?? throw new InvalidDataException("The XPS document has no pages.");
            queue.CurrentJobSettings.Description = title;
            PrintQueue.CreateXpsDocumentWriter(queue).Write(sequence, ticket);
            return true;
        }
        catch (Exception error) when (error is not (PrintingCanceledException or OutOfMemoryException))
        {
            ErrorLog.Write("Printing as vectors failed; printing an image instead", error);
            return false;
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // A leftover file in the temporary folder is harmless.
            }
        }
    }

    /// Draws one page: the artboard at its place, clipped to the printable area and the artboard.
    static bool WriteXps(string path, Design design, PrintPage page, PrintPlacement placement)
    {
        const float pointsPerPixel = 72f / 96f;
        using var stream = File.Create(path);
        using (var document = SKDocument.CreateXps(stream, page.Dpi))
        {
            if (document is null) return false;
            var canvas = document.BeginPage((float)(page.Size.Width * pointsPerPixel), (float)(page.Size.Height * pointsPerPixel));
            canvas.Scale(pointsPerPixel);
            canvas.ClipRect(placement.Area.ToSKRect());
            canvas.Translate((float)placement.Design.X, (float)placement.Design.Y);
            canvas.Scale((float)placement.Scale);
            canvas.ClipRect(design.Bounds.ToSKRect());
            Renderer.Draw(design, canvas, new Core.RenderOptions { FlattenEffectsScale = page.Dpi / 96.0 * placement.Scale });
            document.EndPage();
            document.Close();
        }
        return stream.Length > 0;
    }

    // MARK: - Image (fallback)

    /// Prints the artboard as one image at the printer's resolution (at most 600 DPI).
    static void PrintImage(PrintQueue queue, PrintTicket ticket, Design design, PrintPage page, PrintPlacement placement, string title)
    {
        var size = design.Size;
        double scale = placement.Scale * page.Dpi / 96;
        // Stay within the renderer's limit on very large artboards.
        scale = Math.Min(scale, Renderer.MaxImageSide / Math.Max(size.Width, size.Height));
        using var image = Renderer.MakeImage(design, design.Bounds, scale) ?? throw new ExportException();
        var bitmap = BitmapConversion.ToBitmapSource(image);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            var area = placement.Area;
            context.PushClip(new RectangleGeometry(new Rect(area.X, area.Y, area.Width, area.Height)));
            var drawn = placement.Design;
            context.DrawImage(bitmap, new Rect(drawn.X, drawn.Y, drawn.Width, drawn.Height));
            context.Pop();
        }
        queue.CurrentJobSettings.Description = title;
        PrintQueue.CreateXpsDocumentWriter(queue).Write(visual, ticket);
    }
}
