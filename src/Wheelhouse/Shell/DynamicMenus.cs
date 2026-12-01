using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SkiaSharp;
using Wheelhouse.Controls;
using Wheelhouse.Core;
using Wheelhouse.Editor;
using Wheelhouse.Imaging;
using Wheelhouse.Views.Sidebar;

namespace Wheelhouse.Shell;

/// Menus whose items come from data: shapes, the logo library, recent files and open windows.
/// Items are rebuilt when the data changes (not when a menu opens), so keyboard navigation into
/// a submenu always finds its items.
public static class DynamicMenus
{
    /// WPF copies of logo thumbnails, made once per thumbnail.
    static readonly ConditionalWeakTable<SKImage, BitmapSource> Thumbnails = new();

    static MenuItem Item(string header, ICommand command, object? parameter = null, string? glyph = null, ImageSource? image = null)
    {
        var item = new MenuItem { Header = header, Command = command, CommandParameter = parameter };
        AutomationProperties.SetName(item, header.Replace("_", "", StringComparison.Ordinal));
        if (image is not null)
        {
            item.Icon = new Image { Source = image, Width = 32, Height = 16, Stretch = Stretch.Uniform };
        }
        else if (glyph is not null)
        {
            item.Icon = new TextBlock { Text = glyph, Style = (Style)Application.Current.FindResource("MenuGlyph") };
        }
        return item;
    }

    /// One item per shape kind (Insert ▸ Shape and the toolbar's Shape menu), each with a picture
    /// of its shape: the Shapes panel's preview, drawn by Core and following the theme.
    public static void FillShapes(ItemsControl menu)
    {
        menu.Items.Clear();
        foreach (var kind in Enum.GetValues<ShapeKind>())
        {
            var item = Item(kind.DisplayName(), EditorCommands.InsertShape, kind);
            var preview = new Viewbox
            {
                Width = 28,
                Height = 20,
                Stretch = Stretch.Uniform,
                Child = new ShapeTilePreview { Kind = kind },
            };
            System.Windows.Media.RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
            item.Icon = preview;
            menu.Items.Add(item);
        }
    }

    /// Keeps <paramref name="menu"/> listing the logo library (Insert ▸ Logo and the toolbar's Logo menu).
    /// Returns an action that stops updating it.
    public static Action BindLogos(ItemsControl menu, LogoLibraryModel library)
    {
        void Rebuild()
        {
            menu.Items.Clear();
            if (library.Items.Count == 0)
            {
                menu.Items.Add(new MenuItem { Header = library.FolderMissing ? "Logo folder not found" : "No logos found", IsEnabled = false });
            }
            foreach (var logo in library.Items)
            {
                var thumbnail = logo.Thumbnail is { } image ? Thumbnails.GetValue(image, BitmapConversion.ToBitmapSource) : null;
                menu.Items.Add(Item($"{logo.Name} ({logo.File.FileExtension})", EditorCommands.PlaceLogo, logo.File, Glyphs.Logo, thumbnail));
            }
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Show Logo Folder", EditorCommands.ShowLogoFolder, glyph: Glyphs.Folder));
            menu.Items.Add(Item("Choose Logo Folder…", EditorCommands.ChooseLogoFolder));
            menu.Items.Add(Item("Reload Logos", EditorCommands.ReloadLogos));
        }

        var subscribed = new List<LogoLibraryItem>();
        void ThumbnailChanged(object? sender, PropertyChangedEventArgs e) => Rebuild();
        void LibraryChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(LogoLibraryModel.Items) or nameof(LogoLibraryModel.FolderMissing))) return;
            foreach (var item in subscribed) item.PropertyChanged -= ThumbnailChanged;
            subscribed.Clear();
            foreach (var item in library.Items)
            {
                item.PropertyChanged += ThumbnailChanged;
                subscribed.Add(item);
            }
            Rebuild();
        }

        library.PropertyChanged += LibraryChanged;
        LibraryChanged(library, new PropertyChangedEventArgs(nameof(LogoLibraryModel.Items)));
        return () =>
        {
            library.PropertyChanged -= LibraryChanged;
            foreach (var item in subscribed) item.PropertyChanged -= ThumbnailChanged;
        };
    }

    /// Keeps File ▸ Open Recent up to date. Returns an action that stops updating it.
    public static Action BindRecentDocuments(MenuItem menu, Preferences preferences)
    {
        void Rebuild()
        {
            menu.Items.Clear();
            int number = 1;
            foreach (var path in preferences.RecentDocuments)
            {
                var header = number <= 9 ? $"_{number} {Path.GetFileName(path)}" : Path.GetFileName(path);
                var item = Item(header, EditorCommands.OpenRecent, path);
                item.ToolTip = path;
                menu.Items.Add(item);
                number++;
            }
            if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "No recent designs", IsEnabled = false });
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("_Clear Menu", EditorCommands.ClearRecent));
        }

        void Changed(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Preferences.RecentDocuments)) Rebuild();
        }

        preferences.PropertyChanged += Changed;
        Rebuild();
        return () => preferences.PropertyChanged -= Changed;
    }

    /// Lists the open design windows at the end of the Window menu, after <paramref name="fixedItems"/> items.
    public static Action BindWindows(MenuItem menu, int fixedItems, DocumentController controller, Window current)
    {
        void Rebuild()
        {
            while (menu.Items.Count > fixedItems) menu.Items.RemoveAt(menu.Items.Count - 1);
            if (controller.Windows.Count == 0) return;
            menu.Items.Add(new Separator());
            int number = 1;
            foreach (var window in controller.Windows)
            {
                var header = number <= 9 ? $"_{number} {window.ViewModel.Document.DisplayName}" : window.ViewModel.Document.DisplayName;
                var item = Item(header, EditorCommands.ActivateWindow, window);
                item.IsCheckable = false;
                item.IsChecked = ReferenceEquals(window, current);
                menu.Items.Add(item);
                number++;
            }
        }

        void Changed(object? sender, EventArgs e) => Rebuild();
        controller.WindowsChanged += Changed;
        Rebuild();
        return () => controller.WindowsChanged -= Changed;
    }
}
