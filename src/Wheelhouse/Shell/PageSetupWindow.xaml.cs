using System.Globalization;
using System.Printing;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Shell;

/// A printer in Page Setup's list.
public sealed record PrinterChoice(string Name, PrintQueue Queue);

/// A paper size in Page Setup's list: "A4 — 210 × 297 mm".
public sealed record PaperChoice(PageMediaSize Size, string Description)
{
    /// Portrait width and height in 1/96 inch.
    public SizeD Dimensions => new(Size.Width ?? 0, Size.Height ?? 0);
}

/// File ▸ Page Setup… (the Mac's page layout panel, plus margins and the size on paper): printer,
/// paper size from that printer's own list, orientation, margins in millimetres or inches (as the
/// region uses), and whether the design prints at actual size, shrunk to fit or fitted to the page,
/// with a live preview. OK keeps the choices for this window's prints; Print uses them.
public partial class PageSetupWindow : Window
{
    readonly Design _design;
    readonly PrintSetup _setup;
    readonly bool _metric = RegionInfo.CurrentRegion.IsMetric;
    bool _loading;

    public PageSetupWindow(Design design, PrintSetup setup)
    {
        _design = design;
        _setup = setup;
        InitializeComponent();
        _loading = true;
        MarginUnit.Text = _metric ? "mm" : "in";
        MarginBox.Text = PrintLayout.FormatMargin(setup.Options.Margin, _metric);
        AutomationProperties.SetName(MarginBox, _metric ? "Margin on every side, in millimetres" : "Margin on every side, in inches");
        (setup.Options.Orientation switch
        {
            PrintOrientation.Portrait => PortraitOrientation,
            PrintOrientation.Landscape => LandscapeOrientation,
            _ => AutomaticOrientation,
        }).IsChecked = true;
        (setup.Options.Scaling switch
        {
            PrintScaling.ActualSize => ActualSizeScaling,
            PrintScaling.FitToPage => FitToPageScaling,
            _ => ShrinkToFitScaling,
        }).IsChecked = true;
        Preview.Thumbnail = Thumbnail(design);
        FillPrinters();
        _loading = false;
        FillPapers();

        PrinterBox.SelectionChanged += (_, _) => FillPapers();
        PaperBox.SelectionChanged += (_, _) => UpdatePreview();
        foreach (var radio in new[] { AutomaticOrientation, PortraitOrientation, LandscapeOrientation, ShrinkToFitScaling, ActualSizeScaling, FitToPageScaling })
        {
            radio.Checked += (_, _) => UpdatePreview();
        }
        MarginBox.TextChanged += (_, _) => UpdatePreview();
        OkButton.Click += (_, _) => Accept();
        Loaded += (_, _) => PrinterBox.Focus();
    }

    PrinterChoice? Printer => PrinterBox.SelectedItem as PrinterChoice;
    PaperChoice? Paper => PaperBox.SelectedItem as PaperChoice;

    PrintOrientation Orientation =>
        PortraitOrientation.IsChecked == true ? PrintOrientation.Portrait :
        LandscapeOrientation.IsChecked == true ? PrintOrientation.Landscape : PrintOrientation.Automatic;

    PrintScaling Scaling =>
        ActualSizeScaling.IsChecked == true ? PrintScaling.ActualSize :
        FitToPageScaling.IsChecked == true ? PrintScaling.FitToPage : PrintScaling.ShrinkToFit;

    // MARK: - Printers and paper

    /// Every printer on this PC (and shared ones it's connected to), the current one selected.
    void FillPrinters()
    {
        var printers = new List<PrinterChoice>();
        PrintQueue? preferred = _setup.Queue;
        try
        {
            var server = new LocalPrintServer();
            foreach (var queue in server.GetPrintQueues([EnumeratedPrintQueueTypes.Local, EnumeratedPrintQueueTypes.Connections]))
            {
                printers.Add(new PrinterChoice(queue.FullName, queue));
            }
            preferred ??= LocalPrintServer.GetDefaultPrintQueue();
        }
        catch (Exception e) when (e is PrintSystemException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            ErrorLog.Write("Listing printers for Page Setup", e);
        }
        PrinterBox.ItemsSource = printers;
        PrinterBox.SelectedItem = printers.FirstOrDefault(p => preferred is not null && p.Name == preferred.FullName) ?? printers.FirstOrDefault();
        bool none = printers.Count == 0;
        PrinterBox.IsEnabled = !none;
        NoPrinterText.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
    }

    /// The chosen printer's paper sizes (A4 and Letter when there's no printer), keeping the
    /// current paper when the new printer has it too.
    void FillPapers()
    {
        if (_loading) return;
        var current = Paper?.Size ?? _setup.Ticket?.PageMediaSize ?? UserTicket()?.PageMediaSize;
        var papers = new List<PaperChoice>();
        try
        {
            if (Printer?.Queue.GetPrintCapabilities() is { } capabilities)
            {
                foreach (var size in capabilities.PageMediaSizeCapability)
                {
                    if (size.Width is not > 0 || size.Height is not > 0) continue;
                    papers.Add(Choice(size));
                }
            }
        }
        catch (Exception e) when (e is PrintSystemException or InvalidOperationException)
        {
            ErrorLog.Write("Reading the printer's paper sizes", e);
        }
        if (papers.Count == 0)
        {
            papers.Add(Choice(new PageMediaSize(PageMediaSizeName.ISOA4, 793.7, 1122.5)));
            papers.Add(Choice(new PageMediaSize(PageMediaSizeName.NorthAmericaLetter, 816, 1056)));
        }
        PaperBox.ItemsSource = papers;
        PaperBox.SelectedItem = Match(papers, current) ?? Match(papers, UserTicket()?.PageMediaSize) ?? papers[0];
        UpdatePreview();
    }

    PrintTicket? UserTicket()
    {
        try
        {
            return Printer?.Queue.UserPrintTicket ?? Printer?.Queue.DefaultPrintTicket;
        }
        catch (Exception e) when (e is PrintSystemException or InvalidOperationException)
        {
            return null;
        }
    }

    PaperChoice Choice(PageMediaSize size)
    {
        var name = size.PageMediaSizeName is { } known && known != PageMediaSizeName.Unknown
            ? PrintLayout.PaperName(known.ToString())
            : "Custom";
        return new PaperChoice(size, PrintLayout.PaperDescription(name, new SizeD(size.Width ?? 0, size.Height ?? 0), _metric));
    }

    static PaperChoice? Match(IReadOnlyList<PaperChoice> papers, PageMediaSize? size)
    {
        if (size is null) return null;
        if (size.PageMediaSizeName is { } name && name != PageMediaSizeName.Unknown &&
            papers.FirstOrDefault(p => p.Size.PageMediaSizeName == name) is { } named)
        {
            return named;
        }
        return papers.FirstOrDefault(p => Math.Abs((p.Size.Width ?? 0) - (size.Width ?? -9)) < 1 && Math.Abs((p.Size.Height ?? 0) - (size.Height ?? -9)) < 1);
    }

    // MARK: - Preview

    /// Redraws the preview and its description for the current choices.
    void UpdatePreview()
    {
        if (_loading || Paper is not { } paper) return;
        double? margin = PrintLayout.ParseMargin(MarginBox.Text, _metric);
        MarginProblem.Visibility = margin is null ? Visibility.Visible : Visibility.Collapsed;
        MarginProblem.Text = margin is null ? (_metric ? "Type the margin in millimetres, for example 10." : "Type the margin in inches, for example 0.5.") : "";
        OkButton.IsEnabled = margin is not null;
        bool landscape = PrintLayout.IsLandscape(_design.Size, Orientation);
        var portrait = paper.Dimensions;
        var page = landscape ? new SizeD(Math.Max(portrait.Width, portrait.Height), Math.Min(portrait.Width, portrait.Height))
                             : new SizeD(Math.Min(portrait.Width, portrait.Height), Math.Max(portrait.Width, portrait.Height));
        var imageable = Imageable(paper, landscape);
        var placement = PrintLayout.Place(_design.Size, page, imageable, margin ?? 0, Scaling);
        Preview.Show(page, imageable, placement);
        var percent = Math.Round(placement.Scale * 100);
        bool cutOff = !placement.Area.Contains(placement.Design);
        PreviewText.Text = $"{paper.Description.Split(" — ")[0]}, {(landscape ? "landscape" : "portrait")}. " +
                           $"The design prints at {percent}% of its actual size{(cutOff ? " and is cut off at the edges" : "")}.";
        AutomationProperties.SetName(Preview, $"Preview: {PreviewText.Text}");
    }

    /// The printable part of the paper the printer reports for this paper and orientation.
    RectD? Imageable(PaperChoice paper, bool landscape)
    {
        if (Printer?.Queue is not { } queue) return null;
        try
        {
            var ticket = new PrintTicket { PageMediaSize = paper.Size, PageOrientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait };
            return queue.GetPrintCapabilities(ticket).PageImageableArea is { } area
                ? new RectD(area.OriginWidth, area.OriginHeight, area.ExtentWidth, area.ExtentHeight)
                : null;
        }
        catch (Exception e) when (e is PrintSystemException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }

    static BitmapSource? Thumbnail(Design design)
    {
        using var image = Renderer.Thumbnail(design, 480);
        return image is null ? null : BitmapConversion.ToBitmapSource(image);
    }

    // MARK: - OK

    /// Keeps the choices for this window's prints.
    void Accept()
    {
        if (PrintLayout.ParseMargin(MarginBox.Text, _metric) is not { } margin || Paper is not { } paper) return;
        var options = new PageSetupOptions { Orientation = Orientation, Margin = margin, Scaling = Scaling };
        bool landscape = PrintLayout.IsLandscape(_design.Size, options.Orientation);
        var queue = Printer?.Queue;
        var ticket = _setup.Ticket?.Clone() ?? UserTicket()?.Clone() ?? new PrintTicket();
        ticket.PageMediaSize = paper.Size;
        ticket.PageOrientation = landscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        if (queue is not null)
        {
            try
            {
                ticket = queue.MergeAndValidatePrintTicket(queue.UserPrintTicket ?? queue.DefaultPrintTicket, ticket).ValidatedPrintTicket;
            }
            catch (Exception e) when (e is PrintSystemException or InvalidOperationException or ArgumentException)
            {
                ErrorLog.Write("Checking Page Setup's choices with the printer", e);
            }
        }
        _setup.Queue = queue ?? _setup.Queue;
        _setup.Ticket = ticket;
        _setup.Options = options;
        DialogResult = true;
    }
}

/// Page Setup's picture of the page: the paper, the part the printer can print on (dashed) and the
/// design where it will print, cut off where it won't fit.
public sealed class PagePreview : FrameworkElement
{
    static readonly Pen PaperPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(90, 0, 0, 0)), 1));
    static readonly Pen AreaPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(140, 78, 136, 202)), 1) { DashStyle = DashStyles.Dash });
    static readonly Brush DesignFill = Frozen(new SolidColorBrush(Color.FromArgb(60, 78, 136, 202)));

    SizeD _page = new(793.7, 1122.5);
    RectD? _imageable;
    PrintPlacement? _placement;

    /// The design's picture.
    public BitmapSource? Thumbnail { get; set; }

    public PagePreview()
    {
        AutomationProperties.SetName(this, "Preview");
    }

    static T Frozen<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    public void Show(SizeD page, RectD? imageable, PrintPlacement placement)
    {
        _page = page;
        _imageable = imageable;
        _placement = placement;
        InvalidateVisual();
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PreviewPeer(this);

    protected override void OnRender(DrawingContext dc)
    {
        if (!(_page.Width > 0 && _page.Height > 0) || !(ActualWidth > 0 && ActualHeight > 0)) return;
        double scale = Math.Min(ActualWidth / _page.Width, ActualHeight / _page.Height);
        var origin = new Point((ActualWidth - _page.Width * scale) / 2, (ActualHeight - _page.Height * scale) / 2);
        Rect ToView(RectD r) => new(origin.X + r.X * scale, origin.Y + r.Y * scale, Math.Max(0, r.Width * scale), Math.Max(0, r.Height * scale));

        var paper = ToView(new RectD(0, 0, _page.Width, _page.Height));
        dc.DrawRectangle(Brushes.White, PaperPen, paper);
        if (_imageable is { IsNull: false } imageable) dc.DrawRectangle(null, AreaPen, ToView(imageable));
        if (_placement is not { } placement) return;
        dc.PushClip(new RectangleGeometry(ToView(placement.Area)));
        var design = ToView(placement.Design);
        if (Thumbnail is { } thumbnail) dc.DrawImage(thumbnail, design);
        else dc.DrawRectangle(DesignFill, null, design);
        dc.Pop();
    }

    /// Narrator reads the preview as an image with its description as the name.
    sealed class PreviewPeer(PagePreview owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Image;
    }
}
