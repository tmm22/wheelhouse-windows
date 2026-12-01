using System.IO;
using System.Windows;
using Microsoft.Win32;
using Wheelhouse.Editor;

namespace Wheelhouse.Shell;

/// The app's Open, Save and folder dialogs, with the file types each one accepts.
public static class FileDialogs
{
    public const string DesignFilter = "Wheelhouse designs (*.wheelhouse)|*.wheelhouse";
    public const string ImageFilter =
        "Images and SVG (*.svg, *.png, *.jpg, *.heic, *.tif, *.gif, *.webp, *.bmp)|*.svg;*.svgz;*.png;*.jpg;*.jpeg;*.heic;*.heif;*.tif;*.tiff;*.gif;*.webp;*.bmp|All files (*.*)|*.*";
    public const string SvgFilter = "SVG vector graphic (*.svg)|*.svg";

    /// Designs to open (several can be chosen).
    public static IReadOnlyList<string> OpenDesigns(Window? owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Open",
            Filter = DesignFilter + "|Images and SVG (start a new design)|*.svg;*.png;*.jpg;*.jpeg;*.heic;*.tif;*.tiff;*.gif;*.webp;*.bmp",
            Multiselect = true,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileNames : [];
    }

    /// Images and SVGs to add to a design.
    public static IReadOnlyList<string> ChooseImages(Window? owner, string title = "Add Image or SVG", bool multiple = true)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = ImageFilter, Multiselect = multiple };
        return dialog.ShowDialog(owner) == true ? dialog.FileNames : [];
    }

    /// Where to save a design, or null if cancelled.
    public static string? SaveDesign(Window? owner, DesignDocument document)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save As",
            Filter = DesignFilter,
            DefaultExt = DesignDocument.FileExtension,
            AddExtension = true,
            FileName = document.DisplayName,
            InitialDirectory = document.FilePath is { } path
                ? Path.GetDirectoryName(path)
                : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    /// Where to save the selection as an SVG, starting in the logo folder.
    public static string? SaveLogo(Window? owner, string folder, string suggestedName)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save Selection to Logo Library",
            Filter = SvgFilter,
            DefaultExt = ".svg",
            AddExtension = true,
            FileName = suggestedName,
            InitialDirectory = Directory.Exists(folder) ? folder : null,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FileName : null;
    }

    /// The folder holding the logo library, or null if cancelled.
    public static string? ChooseLogoFolder(Window? owner, string current)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Choose the folder that holds your logo files (SVG or PNG)",
            InitialDirectory = Directory.Exists(current) ? current : null,
        };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }
}
