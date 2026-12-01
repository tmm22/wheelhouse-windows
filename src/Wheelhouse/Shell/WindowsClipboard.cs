using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Shell;

/// Moves <see cref="ElementClipboard"/> contents to and from the Windows clipboard: Wheelhouse's
/// own "Wheelhouse Elements" format (fully editable), PNG with transparency plus a plain bitmap
/// for apps that only read that, SVG markup (image/svg+xml) and the text of copied text boxes.
public static class WindowsClipboard
{
    /// Puts copied elements on the clipboard. Returns false if another app is holding it.
    public static bool Copy(ElementClipboard.Contents contents)
    {
        var data = new DataObject();
        data.SetData(ElementClipboard.ElementsFormat, new MemoryStream(contents.Elements));
        if (contents.Png is { } png) AddPng(data, png);
        if (contents.Svg is { } svg) data.SetData(ElementClipboard.SvgFormat, new MemoryStream(svg));
        if (contents.Text is { } text) data.SetText(text, TextDataFormat.UnicodeText);
        return Set(data);
    }

    /// Puts just a PNG on the clipboard (Copy as PNG).
    public static bool CopyPng(byte[] png)
    {
        var data = new DataObject();
        AddPng(data, png);
        return Set(data);
    }

    static void AddPng(DataObject data, byte[] png)
    {
        data.SetData(ElementClipboard.PngFormat, new MemoryStream(png));
        try
        {
            var decoder = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            data.SetImage(decoder.Frames[0]);
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or COMException)
        {
            // Apps that read PNG still get the image.
        }
    }

    static bool Set(DataObject data)
    {
        try
        {
            Clipboard.SetDataObject(data, copy: true);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    /// The clipboard as a pasteboard, or null if it can't be read right now.
    public static IPasteboard? Current()
    {
        try
        {
            return Clipboard.GetDataObject() is { } data ? new DataObjectPasteboard(data) : null;
        }
        catch (ExternalException)
        {
            return null;
        }
    }

    public static bool CanPaste() => Current() is { } board && ElementClipboard.CanPaste(board);
}

/// Reads clipboard or drag-and-drop data (<see cref="IDataObject"/>) for <see cref="ElementClipboard.Paste"/>.
public sealed class DataObjectPasteboard(IDataObject data) : IPasteboard
{
    bool Has(string format)
    {
        try
        {
            return data.GetDataPresent(format);
        }
        catch (ExternalException)
        {
            return false;
        }
    }

    object? Get(string format)
    {
        try
        {
            return data.GetDataPresent(format) ? data.GetData(format) : null;
        }
        catch (Exception e) when (e is ExternalException or OutOfMemoryException or InvalidOperationException)
        {
            return null;
        }
    }

    static byte[]? Bytes(object? value) => value switch
    {
        MemoryStream memory => memory.ToArray(),
        Stream stream => ReadAll(stream),
        byte[] bytes => bytes,
        string text => Encoding.UTF8.GetBytes(text),
        _ => null,
    };

    static byte[] ReadAll(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public bool HasElements => Has(ElementClipboard.ElementsFormat);
    public bool HasFiles => Has(DataFormats.FileDrop);
    public bool HasSvg => Has(ElementClipboard.SvgFormat);
    public bool HasImage => Has(ElementClipboard.PngFormat) || Has(DataFormats.Bitmap) || Has(DataFormats.Tiff);
    public bool HasText => Has(DataFormats.UnicodeText) || Has(DataFormats.Text);

    public byte[]? ElementsData() => Bytes(Get(ElementClipboard.ElementsFormat));

    public IReadOnlyList<string> FilePaths() => Get(DataFormats.FileDrop) as string[] ?? [];

    public byte[]? SvgData() => Bytes(Get(ElementClipboard.SvgFormat));

    public byte[]? ImageData()
    {
        if (Bytes(Get(ElementClipboard.PngFormat)) is { Length: > 0 } png) return png;
        if (Get(DataFormats.Bitmap) is BitmapSource bitmap) return BitmapConversion.ToPng(bitmap);
        return Bytes(Get(DataFormats.Tiff)) is { Length: > 0 } tiff ? WicImageDecoder.ToPng(tiff) : null;
    }

    public string? Text() => Get(DataFormats.UnicodeText) as string ?? Get(DataFormats.Text) as string;

    /// Text dragged from the sidebar (DragPayload strings).
    public string? DragPayloadText() => Text() is { } text && DragPayload.IsPayload(text) ? text : null;
}
