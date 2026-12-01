using System.ComponentModel;
using System.Windows.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Wheelhouse.Core;

namespace Wheelhouse.Editor.Panels;

/// The Brand panel's logo section: the library's files plus the derived text the panel shows.
public sealed class LogoPanelViewModel : ObservableObject
{
    readonly LogoLibraryModel _library;
    IReadOnlyList<LogoTile> _tiles = [];
    IReadOnlyList<LogoLibraryItem>? _tilesSource;
    bool _attached;

    public LogoPanelViewModel(EditorModel model, LogoLibraryModel library)
    {
        Model = model;
        _library = library;
        PlaceCommand = new RelayCommand<LogoTile>(tile => { if (tile is not null) Model.PlaceLogo(tile.Item.File); });
        Attach();
    }

    public EditorModel Model { get; }
    public LogoLibraryModel Library => _library;
    public ICommand PlaceCommand { get; }

    public IReadOnlyList<LogoLibraryItem> Items => _library.Items;

    /// One tile per logo file (rebuilt when the library's files change; thumbnails update in place).
    public IReadOnlyList<LogoTile> Tiles
    {
        get
        {
            if (!ReferenceEquals(_tilesSource, _library.Items))
            {
                var previous = _tiles.ToDictionary(t => t.Item);
                _tiles = _library.Items.Select(item => previous.TryGetValue(item, out var tile) ? tile : new LogoTile(item)).ToList();
                _tilesSource = _library.Items;
            }
            return _tiles;
        }
    }

    /// "Folder: Logo".
    public string FolderTitle => $"Folder: {FolderName(_library.Folder)}";

    public string FolderPath => _library.Folder;

    public bool FolderMissing => _library.FolderMissing;

    /// "No SVG or image files in this folder yet." shows once loading finishes with nothing found.
    public bool IsEmpty => !_library.FolderMissing && _library.Items.Count == 0 && !_library.IsLoading;

    public bool HasItems => _library.Items.Count > 0;

    public void Reload() => _ = _library.Reload();

    /// Follows the library again (the Brand tab is shown). Everything is refreshed, since logos may
    /// have been added or the folder changed in Settings while another tab was showing.
    public void Attach()
    {
        if (_attached) return;
        _attached = true;
        _library.PropertyChanged += LibraryChanged;
        OnPropertyChanged(string.Empty);
    }

    public void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _library.PropertyChanged -= LibraryChanged;
    }

    void LibraryChanged(object? sender, PropertyChangedEventArgs e) => OnPropertyChanged(string.Empty);

    /// The last part of a folder path ("C:\Users\me\Desktop\Production Designs\Logo" → "Logo").
    public static string FolderName(string folder)
    {
        var trimmed = folder.TrimEnd('/', '\\');
        int slash = trimmed.LastIndexOfAny(['/', '\\']);
        return slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
    }

    /// "Add Stacked Logo (stacked-logo.svg)" — the tile's tooltip, which also says why there's no
    /// preview when a HEIC photo can't be read without Microsoft's HEIF extension.
    public static string TileHelp(LogoLibraryItem item)
    {
        var help = $"Add {item.Name} ({item.File.FileName})";
        if (!item.ThumbnailFailed) return help;
        return HeifSupport.IsHeifFile(item.File.Path) ? $"{help}. {HeifSupport.Explanation}" : $"{help}. Wheelhouse can't show a preview of this file.";
    }

    /// "Add logo Stacked Logo" — the tile's Narrator name (the Mac's VoiceOver label).
    public static string TileLabel(LogoLibraryItem item) => $"Add logo {item.Name}";
}

/// A logo in the Brand panel's grid. Click to add it; drag its file onto the canvas.
public sealed class LogoTile : ObservableObject
{
    public LogoTile(LogoLibraryItem item)
    {
        Item = item;
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(LogoLibraryItem.ThumbnailFailed)) OnPropertyChanged(nameof(Help));
        };
    }

    public LogoLibraryItem Item { get; }

    public string Name => Item.Name;

    /// "SVG", "PNG"… (the badge next to the name).
    public string Extension => Item.File.FileExtension;

    /// The file, for dragging onto the canvas (it stays linked when it's an SVG).
    public string FilePath => Item.File.Path;

    /// "Add Stacked Logo (stacked-logo.svg)", plus why there's no preview when there isn't one.
    public string Help => LogoPanelViewModel.TileHelp(Item);

    /// "Add logo Stacked Logo".
    public string Label => LogoPanelViewModel.TileLabel(Item);
}

/// The Brand panel's colour section: brand colours, the design's palette and colours in use.
/// Clicking a swatch applies it to the selection (or the background when nothing is selected).
public sealed class BrandColorsViewModel : ObservableObject
{
    RGBAColor _newColor = RGBAColor.BrandBlue;

    public BrandColorsViewModel(ColorSources colors)
    {
        Colors = colors;
        colors.PropertyChanged += (_, _) => OnPropertyChanged(string.Empty);
        ApplyCommand = new RelayCommand<RGBAColor>(Colors.Model.ApplySwatch);
        PinCommand = new RelayCommand<RGBAColor>(Colors.AddToPalette);
        RemoveCommand = new RelayCommand<RGBAColor>(Colors.RemoveFromPalette);
        AddNewColorCommand = new RelayCommand(() => Colors.AddToPalette(_newColor));
    }

    public ColorSources Colors { get; }

    public ICommand ApplyCommand { get; }
    public ICommand PinCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand AddNewColorCommand { get; }

    public IReadOnlyList<RGBAColor> Brand => Colors.Brand;
    public IReadOnlyList<RGBAColor> DesignPalette => Colors.DocumentPalette;
    public bool HasDesignPalette => Colors.DocumentPalette.Count > 0;
    public IReadOnlyList<RGBAColor> InUse => Colors.InUse;
    public bool HasInUse => Colors.InUse.Count > 0;

    /// The colour "Add" pins to the design's palette.
    public RGBAColor NewColor
    {
        get => _newColor;
        set => SetProperty(ref _newColor, value.WithAlpha(1));
    }
}

/// A tile in the Shapes panel.
public sealed record ShapeTile(ShapeKind Kind)
{
    public static IReadOnlyList<ShapeTile> All { get; } = Enum.GetValues<ShapeKind>().Select(k => new ShapeTile(k)).ToList();

    public string Title => Kind.DisplayName();

    /// "Add Speech Bubble" (Narrator).
    public string AccessibleName => $"Add {Kind.DisplayName()}";

    /// "Add speech bubble" (tooltip).
    public string Help => $"Add {Kind.DisplayName().ToLowerInvariant()}";

    /// What a drag onto the canvas carries.
    public string Payload => DragPayload.Shape(Kind);

    public bool IsOpen => Kind.IsOpen();
}

/// A tile in the Text panel: a preset shown in its own style.
public sealed record TextStyleTile(TextPreset Preset, double PreviewSize)
{
    /// Heading, subheading and body at 30, 20 and 14 pt (the Mac's sizes).
    public static IReadOnlyList<TextStyleTile> Basic { get; } =
        TextPreset.All.Select((preset, i) => new TextStyleTile(preset, i switch { 0 => 30, 1 => 20, _ => 14 })).ToList();

    /// Brand combinations at 20 pt.
    public static IReadOnlyList<TextStyleTile> Combinations { get; } =
        TextPreset.BrandCombos.Select(preset => new TextStyleTile(preset, 20)).ToList();

    /// The title as the tile shows it (upper case for all-caps presets).
    public string Title => Preset.Content.Uppercase ? Preset.Title.ToUpperInvariant() : Preset.Title;

    /// "Add text: Add a heading" (the Mac's VoiceOver label).
    public string AccessibleName => $"Add text: {Preset.Title}";

    public string Payload => DragPayload.Text(Preset.Id);

    /// Centred presets are centred in their tile too.
    public bool IsCentered => Preset.Content.Alignment == TextAlignment.Center;
}
