using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// User settings, stored as JSON in <c>%APPDATA%\Wheelhouse\settings.json</c> (the Mac version keeps
/// the same values in UserDefaults, under the same key names). Every change is written straight
/// away; keys this version doesn't know are preserved.
public sealed class Preferences : ObservableObject
{
    static class Key
    {
        public const string LogoFolder = "LogoFolderPath";
        public const string SvgTextAsOutlines = "SVGTextAsOutlines";
        public const string Snapping = "SnappingEnabled";
        public const string RecentFonts = "RecentFontFamilies";
        public const string LastExportFormat = "LastExportFormat";
        public const string LastExportScale = "LastExportScale";
        public const string LastExportFolder = "LastExportFolder";
        public const string RecentDocuments = "RecentDocuments";
        public const string RecentColors = "RecentColors";
        public const string ReopenDocuments = "ReopenDocumentsAtLaunch";
        public const string OpenDocuments = "OpenDocuments";
    }

    /// How many font families "Recent" keeps.
    public const int MaxRecentFonts = 8;
    /// How many files File ▸ Open Recent keeps.
    public const int MaxRecentDocuments = 10;
    /// How many colours the colour picker's "Recent" row keeps.
    public const int MaxRecentColors = 12;

    static readonly Lazy<Preferences> SharedInstance = new(() => new Preferences(DefaultFilePath));

    readonly object _gate = new();
    readonly JsonObject _values;
    readonly string _defaultLogoFolder;

    /// The app's settings (<see cref="DefaultFilePath"/>).
    public static Preferences Shared => SharedInstance.Value;

    public static string DefaultFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Wheelhouse", "settings.json");

    /// Loads settings from <paramref name="filePath"/> (missing or damaged files give the defaults).
    /// A null path keeps settings in memory only.
    public Preferences(string? filePath, string? defaultLogoFolder = null)
    {
        FilePath = filePath;
        _defaultLogoFolder = defaultLogoFolder ?? LogoFolderService.Shared.DefaultFolder;
        _values = Load(filePath);
    }

    /// Where the settings are saved (null = not saved).
    public string? FilePath { get; }

    /// The folder holding the logo library.
    public string LogoFolder
    {
        get => GetString(Key.LogoFolder) ?? _defaultLogoFolder;
        set
        {
            if (value == LogoFolder && GetString(Key.LogoFolder) is not null) return;
            Set(Key.LogoFolder, JsonValue.Create(value));
            OnPropertyChanged();
        }
    }

    public string DefaultLogoFolder => _defaultLogoFolder;

    /// SVG export (and the SVG put on the clipboard) converts text to outlines.
    public bool SvgTextAsOutlines
    {
        get => GetBool(Key.SvgTextAsOutlines) ?? true;
        set => SetBool(Key.SvgTextAsOutlines, value);
    }

    public bool SnappingEnabled
    {
        get => GetBool(Key.Snapping) ?? true;
        set => SetBool(Key.Snapping, value);
    }

    /// Font families used recently, most recent first.
    public IReadOnlyList<string> RecentFonts
    {
        get => GetStrings(Key.RecentFonts);
        set => SetStrings(Key.RecentFonts, value.Take(MaxRecentFonts));
    }

    /// Moves <paramref name="family"/> to the front of <see cref="RecentFonts"/>.
    public void NoteFontUsed(string family) => RecentFonts = [family, .. RecentFonts.Where(f => f != family)];

    /// Colours chosen recently in the colour picker, most recent first (Windows only: the Mac's
    /// system colour panel keeps its own). Stored as "#rrggbbaa".
    public IReadOnlyList<RGBAColor> RecentColors
    {
        get => GetStrings(Key.RecentColors).Select(hex => RGBAColor.FromHex(hex)).OfType<RGBAColor>().ToList();
        set => SetStrings(Key.RecentColors, value.Take(MaxRecentColors).Select(c => $"{c.HexString}{RGBAColor.Byte(c.Alpha):x2}"));
    }

    /// Moves <paramref name="color"/> to the front of <see cref="RecentColors"/>.
    public void NoteColorUsed(RGBAColor color) =>
        RecentColors = [color, .. RecentColors.Where(c => c.SwatchKey != color.SwatchKey)];

    /// Format last used in the export dialog ("png", "jpeg", "pdf" or "svg").
    public string LastExportFormat
    {
        get => GetString(Key.LastExportFormat) ?? "png";
        set
        {
            if (value == LastExportFormat) return;
            Set(Key.LastExportFormat, JsonValue.Create(value));
            OnPropertyChanged();
        }
    }

    /// Export scale last used (pixels per design pixel; 300 DPI = 3.125).
    public double LastExportScale
    {
        get => GetDouble(Key.LastExportScale) ?? 2;
        set
        {
            if (value == LastExportScale) return;
            Set(Key.LastExportScale, JsonValue.Create(value));
            OnPropertyChanged();
        }
    }

    /// Folder the last export was saved in (the Mac's save panel remembers this by itself), or null.
    public string? LastExportFolder
    {
        get => GetString(Key.LastExportFolder);
        set
        {
            if (value == LastExportFolder) return;
            Set(Key.LastExportFolder, value is null ? null : JsonValue.Create(value));
            OnPropertyChanged();
        }
    }

    /// Documents opened or saved recently, most recent first (File ▸ Open Recent).
    public IReadOnlyList<string> RecentDocuments
    {
        get => GetStrings(Key.RecentDocuments);
        private set => SetStrings(Key.RecentDocuments, value.Take(MaxRecentDocuments));
    }

    public void NoteDocumentOpened(string path)
    {
        var full = Path.GetFullPath(path);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        RecentDocuments = [full, .. RecentDocuments.Where(p => !string.Equals(p, full, comparison))];
    }

    public void RemoveRecentDocument(string path) => RecentDocuments = RecentDocuments.Where(p => p != path).ToList();

    /// Keeps a renamed file's place in <see cref="RecentDocuments"/> (and <see cref="OpenDocuments"/>).
    public void RenameDocument(string oldPath, string newPath)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.GetFullPath(newPath);
        IReadOnlyList<string> Renamed(IReadOnlyList<string> paths) =>
            paths.Select(p => string.Equals(p, oldPath, comparison) ? full : p).Distinct(StringComparer.Ordinal).ToList();
        RecentDocuments = Renamed(RecentDocuments);
        OpenDocuments = Renamed(OpenDocuments);
    }

    public void ClearRecentDocuments() => RecentDocuments = [];

    /// Reopen the designs that were open when Wheelhouse last closed (Settings; on by default, as
    /// the Mac restores its windows).
    public bool ReopenDocumentsAtLaunch
    {
        get => GetBool(Key.ReopenDocuments) ?? true;
        set => SetBool(Key.ReopenDocuments, value);
    }

    /// Saved designs open in Wheelhouse, oldest window first: kept up to date while it runs and left
    /// as they were when it quits, so the next launch can reopen them.
    public IReadOnlyList<string> OpenDocuments
    {
        get => GetStrings(Key.OpenDocuments);
        set => SetStrings(Key.OpenDocuments, value);
    }

    // MARK: - Storage

    string? GetString(string key) => Read(key) is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    bool? GetBool(string key) => Read(key) is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    double? GetDouble(string key)
    {
        if (Read(key) is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        return v.TryGetValue<long>(out var l) ? l : null;
    }

    IReadOnlyList<string> GetStrings(string key) =>
        Read(key) is JsonArray array
            ? array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList()
            : [];

    void SetBool(string key, bool value, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (GetBool(key) == value) return;
        Set(key, JsonValue.Create(value));
        OnPropertyChanged(property);
    }

    void SetStrings(string key, IEnumerable<string> values, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        var list = values.ToList();
        if (GetStrings(key).SequenceEqual(list)) return;
        Set(key, new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray()));
        OnPropertyChanged(property);
    }

    JsonNode? Read(string key)
    {
        lock (_gate) return _values[key]?.DeepClone();
    }

    void Set(string key, JsonNode? value)
    {
        lock (_gate)
        {
            _values[key] = value;
            Save();
        }
    }

    void Save()
    {
        if (FilePath is null) return;
        try
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(_values, new JsonSerializerOptions { WriteIndented = true });
            AtomicFile.Write(FilePath, bytes);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Settings are a convenience: keep working with the in-memory values.
        }
    }

    static JsonObject Load(string? path)
    {
        if (path is null || !File.Exists(path)) return [];
        try
        {
            return JsonNode.Parse(File.ReadAllBytes(path)) as JsonObject ?? [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }
}
