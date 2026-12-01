using Wheelhouse.Core;

namespace Wheelhouse.Editor;

/// Font facts the editor needs: text box sizes, installed families and face styles.
public interface ITextMetrics
{
    /// Width × height used by the text laid out in a box <paramref name="width"/> wide.
    SizeD LayoutSize(TextContent content, double width);

    /// Size of the text without wrapping (longest line × total height).
    SizeD NaturalSize(TextContent content);

    bool IsInstalled(string family);

    /// CSS weight (100…900) and italic flag of the face the text is drawn with.
    FontFaceTraits Traits(TextContent content);

    /// Best matching face in a family as a PostScript name, or null if the family is not installed.
    string? PostScriptName(string family, int weight, bool italic);
}

/// Weight and slant of a font face.
public readonly record struct FontFaceTraits(int Weight, bool Italic)
{
    public bool IsBold => Weight >= 600;
}

/// <see cref="ITextMetrics"/> backed by the Core text layout and font resolver, so text boxes are
/// sized exactly as the renderer draws them.
public sealed class CoreTextMetrics : ITextMetrics
{
    public static CoreTextMetrics Shared { get; } = new();

    public SizeD LayoutSize(TextContent content, double width) => new TextLayout(content, width).Size;
    public SizeD NaturalSize(TextContent content) => TextLayout.NaturalSize(content);
    public bool IsInstalled(string family) => FontResolver.IsInstalled(family);

    public FontFaceTraits Traits(TextContent content)
    {
        var typeface = FontResolver.Typeface(content);
        return new FontFaceTraits(FontResolver.CssWeight(typeface), FontResolver.IsItalic(typeface));
    }

    public string? PostScriptName(string family, int weight, bool italic) => FontResolver.PostScriptName(family, weight, italic);
}

/// Everything an <see cref="EditorModel"/> depends on outside the model itself. The defaults are the
/// real implementations; tests substitute their own.
public sealed class EditorServices
{
    Preferences? _preferences;
    IAssetImporter? _importer;
    ILogoFolderService? _logoFolders;
    IBackgroundRemover? _backgroundRemover;
    ITextMetrics? _textMetrics;
    TimeProvider? _time;

    public static EditorServices Default { get; } = new();

    public Preferences Preferences { get => _preferences ??= Preferences.Shared; init => _preferences = value; }
    public IAssetImporter Importer { get => _importer ??= AssetImportService.Shared; init => _importer = value; }
    public ILogoFolderService LogoFolders { get => _logoFolders ??= LogoFolderService.Shared; init => _logoFolders = value; }
    public IBackgroundRemover BackgroundRemover { get => _backgroundRemover ??= BackgroundRemovalService.Shared; init => _backgroundRemover = value; }
    public ITextMetrics TextMetrics { get => _textMetrics ??= CoreTextMetrics.Shared; init => _textMetrics = value; }
    /// Clock used for undo coalescing and toasts.
    public TimeProvider Time { get => _time ??= TimeProvider.System; init => _time = value; }
}
