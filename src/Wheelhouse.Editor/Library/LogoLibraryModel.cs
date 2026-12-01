using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using SkiaSharp;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// One file in the logo library, with its preview once rendered.
public sealed class LogoLibraryItem(LogoFile file) : ObservableObject
{
    SKImage? _thumbnail;
    bool _thumbnailFailed;

    public LogoFile File { get; } = file;
    public string Id => File.Id;
    public string Name => File.Name;

    /// Preview image (null while it is being rendered, or if the file can't be drawn).
    public SKImage? Thumbnail
    {
        get => _thumbnail;
        internal set => SetProperty(ref _thumbnail, value);
    }

    /// The preview couldn't be drawn (a damaged file, or a HEIC photo without Windows' HEIF extension).
    public bool ThumbnailFailed
    {
        get => _thumbnailFailed;
        internal set => SetProperty(ref _thumbnailFailed, value);
    }
}

/// The user's logo folder: lists files, renders thumbnails, extracts brand colours and watches the
/// folder so new or edited logos show up straight away (changes are gathered for a moment first,
/// so saving a file from another app causes one reload, not several).
public sealed class LogoLibraryModel : ObservableObject, IDisposable
{
    const int ThumbnailSide = 360;

    static readonly Lazy<LogoLibraryModel> SharedInstance = new(() => new LogoLibraryModel(Preferences.Shared, LogoFolderService.Shared));

    readonly Preferences _preferences;
    readonly ILogoFolderService _service;
    readonly TimeProvider _time;
    readonly SynchronizationContext? _uiContext;
    readonly object _watchGate = new();

    string _folder;
    IReadOnlyList<LogoLibraryItem> _items = [];
    IReadOnlyList<RGBAColor> _brandColors = [];
    bool _isLoading;
    bool _folderMissing;
    FileSystemWatcher? _watcher;
    ITimer? _debounce;
    CancellationTokenSource? _reload;
    bool _disposed;

    /// The app's library, for the folder in <see cref="Preferences.Shared"/>. Create it on the UI thread.
    public static LogoLibraryModel Shared => SharedInstance.Value;

    public LogoLibraryModel(Preferences preferences, ILogoFolderService service, TimeProvider? time = null, bool loadNow = true)
    {
        _preferences = preferences;
        _service = service;
        _time = time ?? TimeProvider.System;
        _uiContext = SynchronizationContext.Current;
        _folder = preferences.LogoFolder;
        _preferences.PropertyChanged += PreferencesChanged;
        if (loadNow) _ = Reload();
    }

    /// How long to wait after the last change in the folder before reloading.
    public TimeSpan DebounceInterval { get; set; } = TimeSpan.FromMilliseconds(300);

    public string Folder
    {
        get => _folder;
        private set => SetProperty(ref _folder, value);
    }

    public IReadOnlyList<LogoLibraryItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    /// Non-neutral colours used in the SVG logos, most used first.
    public IReadOnlyList<RGBAColor> BrandColors
    {
        get => _brandColors;
        private set => SetProperty(ref _brandColors, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public bool FolderMissing
    {
        get => _folderMissing;
        private set => SetProperty(ref _folderMissing, value);
    }

    /// Raised after every reload.
    public event EventHandler? Reloaded;

    /// Rescans the folder, keeping thumbnails of files that haven't changed, then renders the missing ones.
    public async Task Reload()
    {
        if (_disposed) return;
        Folder = _preferences.LogoFolder;
        StartWatching();
        _reload?.Cancel();
        var cancellation = _reload = new CancellationTokenSource();
        var token = cancellation.Token;
        var folder = Folder;
        IsLoading = true;
        var (files, colors) = await Task.Run(() =>
        {
            var found = _service.Scan(folder);
            return (found, _service.BrandColors(found));
        });
        if (token.IsCancellationRequested) return;
        FolderMissing = !System.IO.Directory.Exists(folder);
        var previous = _items.ToDictionary(i => i.Id);
        Items = files.Select(file =>
        {
            var item = new LogoLibraryItem(file);
            if (previous.TryGetValue(file.Id, out var old) && old.File.Modified == file.Modified) item.Thumbnail = old.Thumbnail;
            return item;
        }).ToList();
        BrandColors = colors;
        IsLoading = false;
        Reloaded?.Invoke(this, EventArgs.Empty);
        foreach (var item in _items.Where(i => i.Thumbnail is null).ToList())
        {
            var image = await Task.Run(() => _service.Thumbnail(item.File, ThumbnailSide));
            if (token.IsCancellationRequested)
            {
                image?.Dispose();
                return;
            }
            item.Thumbnail = image;
            item.ThumbnailFailed = image is null;
        }
    }

    /// Reloads only if files were added, removed or changed (called when the app becomes active).
    public Task ReloadIfChanged()
    {
        var current = _service.Scan(Folder).Select(f => $"{f.Id}|{f.Modified?.UtcTicks ?? 0}");
        var known = _items.Select(i => $"{i.File.Id}|{i.File.Modified?.UtcTicks ?? 0}");
        return current.SequenceEqual(known) ? Task.CompletedTask : Reload();
    }

    /// Finds the library item for a file path.
    public LogoLibraryItem? Find(string path) => _items.FirstOrDefault(i => string.Equals(i.File.Path, path,
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));

    void PreferencesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Preferences.LogoFolder)) RunOnUi(() => _ = Reload());
    }

    /// Watches the folder for added, removed, renamed or saved files.
    void StartWatching()
    {
        lock (_watchGate)
        {
            _watcher?.Dispose();
            _watcher = null;
            if (!System.IO.Directory.Exists(Folder)) return;
            try
            {
                var watcher = new FileSystemWatcher(Folder)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    IncludeSubdirectories = false,
                };
                watcher.Created += FolderChanged;
                watcher.Deleted += FolderChanged;
                watcher.Changed += FolderChanged;
                watcher.Renamed += FolderChanged;
                watcher.Error += (_, _) => RunOnUi(() => _ = Reload());
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            }
            catch (Exception e) when (e is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // Without a watcher the library still refreshes when the app becomes active.
            }
        }
    }

    void FolderChanged(object sender, FileSystemEventArgs e)
    {
        lock (_watchGate)
        {
            if (_disposed) return;
            _debounce?.Dispose();
            _debounce = _time.CreateTimer(_ => RunOnUi(() => _ = Reload()), null, DebounceInterval, Timeout.InfiniteTimeSpan);
        }
    }

    void RunOnUi(Action action)
    {
        if (_uiContext is { } context) context.Post(_ => action(), null);
        else action();
    }

    public void Dispose()
    {
        lock (_watchGate)
        {
            _disposed = true;
            _watcher?.Dispose();
            _watcher = null;
            _debounce?.Dispose();
            _debounce = null;
        }
        _reload?.Cancel();
        _preferences.PropertyChanged -= PreferencesChanged;
    }
}

/// Brand palette shared by colour pickers.
public static class BrandPalette
{
    /// Colours used in the logo library, with the Wheelie Mods defaults first.
    public static IReadOnlyList<RGBAColor> Colors(IEnumerable<RGBAColor> libraryColors)
    {
        var result = new List<RGBAColor> { RGBAColor.BrandBlue, RGBAColor.BrandOrange };
        foreach (var color in libraryColors)
        {
            if (!result.Any(c => c.SwatchKey == color.SwatchKey)) result.Add(color);
        }
        return result;
    }

    public static IReadOnlyList<RGBAColor> Neutrals { get; } =
        [RGBAColor.White, RGBAColor.FromWhite(0.85), RGBAColor.FromWhite(0.5), RGBAColor.FromWhite(0.2), RGBAColor.Black];

    /// Brand colours then neutrals, without duplicates (the swatch strip under every colour control).
    public static IReadOnlyList<RGBAColor> SwatchStrip(IEnumerable<RGBAColor> libraryColors)
    {
        var seen = new HashSet<uint>();
        return Colors(libraryColors).Concat(Neutrals).Where(c => seen.Add(c.WithAlpha(1).SwatchKey)).ToList();
    }
}
