using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;

namespace Wheelhouse.Shell;

/// One saved version in the list.
public sealed class VersionItem(DocumentVersion version) : ObservableObject
{
    BitmapSource? _thumbnail;

    public DocumentVersion Version { get; } = version;

    /// "Today at 14:05", "Yesterday at 09:12" or the full date.
    public string Title
    {
        get
        {
            var local = Version.SavedAt.ToLocalTime();
            var day = local.Date == DateTime.Today ? "Today" : local.Date == DateTime.Today.AddDays(-1) ? "Yesterday" : local.ToString("D");
            return $"{day} at {local:t}";
        }
    }

    public string Details => $"{Version.Length / 1024.0:N0} KB";

    public BitmapSource? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }
}

/// Browse Versions: the Windows counterpart of the Mac's Versions browser.
public partial class VersionsWindow : Window
{
    readonly DesignDocument _document;
    readonly DocumentController _controller;
    readonly List<VersionItem> _items;

    public VersionsWindow(DesignDocument document, DocumentController controller)
    {
        _document = document;
        _controller = controller;
        InitializeComponent();
        Title = $"Versions of “{document.DisplayName}”";
        Heading.Text = Title;
        var versions = document.FilePath is { } path && document.Versions is { } store ? store.Versions(path) : [];
        _items = versions.Select(v => new VersionItem(v)).ToList();
        VersionList.ItemsSource = _items;
        bool any = _items.Count > 0;
        EmptyText.Visibility = any ? Visibility.Collapsed : Visibility.Visible;
        RestoreButton.IsEnabled = OpenCopyButton.IsEnabled = any;
        if (any) VersionList.SelectedIndex = 0;
        Loaded += (_, _) =>
        {
            VersionList.Focus();
            _ = LoadThumbnails();
        };
    }

    VersionItem? Selected => VersionList.SelectedItem as VersionItem;

    async Task LoadThumbnails()
    {
        foreach (var item in _items)
        {
            var image = await Task.Run(() =>
            {
                try
                {
                    return Renderer.Thumbnail(item.Version.Load(), 240);
                }
                catch (Exception)
                {
                    return null; // the list shows a document icon instead
                }
            });
            if (image is null) continue;
            using (image)
            {
                item.Thumbnail = BitmapConversion.ToBitmapSource(image);
            }
        }
    }

    Design? LoadSelected()
    {
        if (Selected is not { } item) return null;
        try
        {
            return item.Version.Load();
        }
        catch (Exception e) when (e is IOException or DesignFormatException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, e.Message, "This version couldn't be opened", MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
    }

    void Restore(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item || LoadSelected() is not { } design) return;
        _document.Model.ReplaceDesign(design, "Restore Version");
        _document.Model.ShowToast($"Restored the version from {item.Title.ToLowerInvariant()}");
        DialogResult = true;
    }

    void OpenCopy(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } item || LoadSelected() is not { } design) return;
        _controller.OpenCopy(design, $"{_document.DisplayName} ({item.Version.SavedAt.ToLocalTime():g})");
        DialogResult = true;
    }
}
