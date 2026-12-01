using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Shell;

/// The printer and paper chosen with Page Setup, kept per window for the next Print.
public sealed class PrintSetup
{
    public PrintQueue? Queue { get; set; }
    public PrintTicket? Ticket { get; set; }
}

/// Prints the artboard at its physical size (96 design pixels = 1 inch, which is also WPF's unit),
/// scaled down to fit the paper if needed and centred, in landscape for wide designs, like the Mac.
/// The design is drawn by the same renderer as the canvas and exports, at the printer's resolution.
public static class DesignPrinter
{
    /// Highest resolution rendered for printing; more only costs memory.
    const int MaxDpi = 600;

    /// Lets the user choose the printer, paper and orientation without printing.
    public static void PageSetup(Window owner, DesignDocument document, PrintSetup setup)
    {
        var dialog = CreateDialog(document, setup);
        if (dialog.ShowDialog() != true) return;
        setup.Queue = dialog.PrintQueue;
        setup.Ticket = dialog.PrintTicket;
    }

    /// Shows the Print dialog and prints. Errors are reported to the user.
    public static void Print(Window owner, DesignDocument document, PrintSetup setup)
    {
        document.Model.EndTextEditing(commit: true);
        var dialog = CreateDialog(document, setup);
        if (dialog.ShowDialog() != true) return;
        setup.Queue = dialog.PrintQueue;
        setup.Ticket = dialog.PrintTicket;
        try
        {
            var visual = PageVisual(document.Model.Design, dialog);
            dialog.PrintVisual(visual, document.DisplayName);
        }
        catch (Exception error) when (error is PrintingCanceledException)
        {
            // Cancelled from the printer's own dialog.
        }
        catch (Exception error) when (error is PrintSystemException or InvalidOperationException or ExportException)
        {
            MessageBox.Show(owner, error.Message, "The design couldn't be printed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    static PrintDialog CreateDialog(DesignDocument document, PrintSetup setup)
    {
        var dialog = new PrintDialog { UserPageRangeEnabled = false };
        if (setup.Queue is { } queue) dialog.PrintQueue = queue;
        if (setup.Ticket is { } ticket)
        {
            dialog.PrintTicket = ticket;
        }
        else
        {
            var size = document.Model.Design.Size;
            dialog.PrintTicket.PageOrientation = size.Width > size.Height ? PageOrientation.Landscape : PageOrientation.Portrait;
        }
        return dialog;
    }

    static DrawingVisual PageVisual(Design design, PrintDialog dialog)
    {
        // The printable part of the page, in 1/96 inch.
        var area = dialog.PrintQueue.GetPrintCapabilities(dialog.PrintTicket).PageImageableArea;
        double originX = area?.OriginWidth ?? 0, originY = area?.OriginHeight ?? 0;
        double width = area?.ExtentWidth ?? dialog.PrintableAreaWidth, height = area?.ExtentHeight ?? dialog.PrintableAreaHeight;

        var size = design.Size;
        double fit = Math.Min(1, Math.Min(width / size.Width, height / size.Height));
        int dpi = Math.Clamp(dialog.PrintTicket.PageResolution?.X ?? 300, 150, MaxDpi);
        double scale = fit * dpi / 96;
        // Stay within the renderer's limit on very large artboards.
        scale = Math.Min(scale, 20_000 / Math.Max(size.Width, size.Height));

        using var image = Renderer.MakeImage(design, design.Bounds, scale) ?? throw new ExportException();
        var bitmap = BitmapConversion.ToBitmapSource(image);
        var drawn = new Size(size.Width * fit, size.Height * fit);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawImage(bitmap, new Rect(new Point(originX + (width - drawn.Width) / 2, originY + (height - drawn.Height) / 2), drawn));
        }
        return visual;
    }
}
