using System.Collections;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Wheelhouse.Core;
using Xunit;

namespace Wheelhouse.Editor.Tests;

/// WPF only runs on Windows, and a mistyped binding path or resource key in XAML fails silently
/// (or crashes) only at run time. These tests read the sidebar and inspector XAML and check every
/// binding path against the view-model types it binds to, every x:Static member, and every
/// resource key, so such mistakes fail the build on any platform.
public partial class PanelXamlBindingTests
{
    static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    static readonly XNamespace Design = "http://schemas.microsoft.com/expression/blend/2008";
    static readonly XNamespace Wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    /// Fluent theme resources the panels use (checked against the theme's Light, Dark and
    /// HighContrast dictionaries in dotnet/wpf, where every one of them is defined).
    static readonly HashSet<string> FluentKeys =
    [
        "TextFillColorPrimaryBrush", "TextFillColorSecondaryBrush", "TextFillColorTertiaryBrush",
        "AccentFillColorDefaultBrush", "AccentTextFillColorPrimaryBrush",
        "CardBackgroundFillColorDefaultBrush", "CardStrokeColorDefaultBrush",
        "SubtleFillColorSecondaryBrush", "SubtleFillColorTertiaryBrush",
        "ControlStrongStrokeColorDefaultBrush", "DividerStrokeColorDefaultBrush",
        "SolidBackgroundFillColorBaseBrush", "SurfaceStrokeColorDefaultBrush",
        "DefaultControlFocusVisualStyle", "DefaultButtonStyle", "AccentButtonStyle",
    ];

    static string RepoRoot()
    {
        var directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "Wheelhouse.slnx")))
        {
            directory = Path.GetDirectoryName(directory) ?? throw new DirectoryNotFoundException("Wheelhouse.slnx not found above the test folder.");
        }
        return directory;
    }

    static string AppFolder => Path.Combine(RepoRoot(), "src", "Wheelhouse");

    static IReadOnlyList<string> PanelXamlFiles() =>
        Directory.GetFiles(Path.Combine(AppFolder, "Views", "Sidebar"), "*.xaml")
            .Concat(Directory.GetFiles(Path.Combine(AppFolder, "Views", "Inspector"), "*.xaml"))
            .Append(Path.Combine(AppFolder, "Controls", "PanelStyles.xaml"))
            .Order(StringComparer.Ordinal)
            .ToList();

    static IReadOnlyList<string> PanelCodeFiles() =>
        Directory.GetFiles(Path.Combine(AppFolder, "Views", "Sidebar"), "*.cs")
            .Concat(Directory.GetFiles(Path.Combine(AppFolder, "Views", "Inspector"), "*.cs"))
            .Concat(Directory.GetFiles(Path.Combine(AppFolder, "Controls"), "*.cs"))
            .ToList();

    [Fact]
    public void EveryBindingPathExistsOnItsViewModel()
    {
        var checker = new XamlChecker();
        foreach (var file in PanelXamlFiles()) checker.Check(file);
        Assert.Empty(checker.Errors);
        Assert.Empty(checker.Unverified);
        Assert.True(checker.CheckedBindings > 250, $"Only {checker.CheckedBindings} bindings were checked.");
    }

    [Fact]
    public void EveryStaticMemberExists()
    {
        var checker = new XamlChecker();
        foreach (var file in PanelXamlFiles()) checker.Check(file);
        Assert.Empty(checker.StaticErrors);
        Assert.True(checker.CheckedStatics > 20, $"Only {checker.CheckedStatics} x:Static references were checked.");
    }

    [Fact]
    public void EveryResourceKeyExists()
    {
        var shared = Keys(Path.Combine(AppFolder, "Controls", "PanelStyles.xaml"))
            .Concat(Keys(Path.Combine(AppFolder, "App.xaml")))
            .Concat(FluentKeys)
            .ToHashSet();
        var errors = new List<string>();
        foreach (var file in PanelXamlFiles())
        {
            var known = shared.Concat(Keys(file)).ToHashSet();
            var text = File.ReadAllText(file);
            foreach (Match match in ResourceReference().Matches(text))
            {
                var key = match.Groups["key"].Value;
                if (!known.Contains(key)) errors.Add($"{Path.GetFileName(file)}: {match.Value}");
            }
        }
        foreach (var file in PanelCodeFiles())
        {
            foreach (Match match in CodeResourceReference().Matches(File.ReadAllText(file)))
            {
                var key = match.Groups["key"].Value;
                if (!shared.Contains(key)) errors.Add($"{Path.GetFileName(file)}: \"{key}\"");
            }
        }
        Assert.Empty(errors);
    }

    /// The Settings window binds to its own Preferences and Library properties (a WPF type the
    /// checker can't load), so its paths are checked against those two types directly.
    [Fact]
    public void SettingsWindowBindingsExist()
    {
        var text = File.ReadAllText(Path.Combine(AppFolder, "Views", "Settings", "SettingsWindow.xaml"));
        var targets = new Dictionary<string, Type> { ["Preferences"] = typeof(Preferences), ["Library"] = typeof(LogoLibraryModel) };
        var matches = SettingsBinding().Matches(text);
        Assert.True(matches.Count >= 5, $"Only {matches.Count} bindings found.");
        var errors = matches
            .Where(m => targets[m.Groups["owner"].Value].GetProperty(m.Groups["property"].Value, BindingFlags.Public | BindingFlags.Instance) is null)
            .Select(m => m.Value)
            .ToList();
        Assert.Empty(errors);
        Assert.Contains(matches, m => m.Groups["property"].Value == nameof(Preferences.ReopenDocumentsAtLaunch));
    }

    [GeneratedRegex(@"\{Binding (?<owner>Preferences|Library)\.(?<property>[A-Za-z]+)")]
    private static partial Regex SettingsBinding();

    /// The Frames panel and frame inspector are checked like every other panel, including the
    /// grouped Shape menu's headings and the tiles' and position buttons' templates.
    [Fact]
    public void FramePanelBindingsAreChecked()
    {
        var inspector = new XamlChecker();
        inspector.Check(Path.Combine(AppFolder, "Views", "Inspector", "FrameInspector.xaml"));
        Assert.Empty(inspector.Errors);
        Assert.Empty(inspector.Unverified);
        Assert.True(inspector.CheckedBindings > 100, $"Only {inspector.CheckedBindings} frame inspector bindings were checked.");

        var panel = new XamlChecker();
        panel.Check(Path.Combine(AppFolder, "Views", "Sidebar", "FramesPanel.xaml"));
        Assert.Empty(panel.Errors);
        Assert.Empty(panel.Unverified);
        Assert.True(panel.CheckedBindings >= 12, $"Only {panel.CheckedBindings} Frames panel bindings were checked.");
    }

    /// Every button, toggle, slider, field and menu in the frame views has a name Narrator reads
    /// (its own text, a title, or AutomationProperties.Name).
    [Fact]
    public void FrameControlsHaveNarratorNames()
    {
        string[] named = ["Content", "Title", "Label", "AutomationProperties.Name"];
        string[] controls = ["Button", "ToggleButton", "CheckBox", "ComboBox", "TextBox", "ChoiceToggle", "ToolButton", "IconButton",
                             "ValueSlider", "NumberField", "ColorRow", "FontPickerButton"];
        var missing = new List<string>();
        foreach (var file in new[] { Path.Combine("Inspector", "FrameInspector.xaml"), Path.Combine("Sidebar", "FramesPanel.xaml") })
        {
            var document = XDocument.Load(Path.Combine(AppFolder, "Views", file), LoadOptions.SetLineInfo);
            foreach (var element in document.Descendants().Where(e => controls.Contains(e.Name.LocalName)))
            {
                bool hasName = named.Any(n => element.Attribute(n) is not null) ||
                               element.Name.LocalName == "IconButton" && element.Attribute("Help") is not null;
                if (!hasName) missing.Add($"{Path.GetFileName(file)}: <{element.Name.LocalName}> on line {((System.Xml.IXmlLineInfo)element).LineNumber}");
            }
        }
        Assert.Empty(missing);
    }

    [Fact]
    public void TheCheckerCatchesMistakes()
    {
        using var env = new TestEnvironment();
        var file = env.PathFor("Broken.xaml");
        File.WriteAllText(file, """
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                         xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
                         xmlns:d="http://schemas.microsoft.com/expression/blend/2008"
                         xmlns:panels="clr-namespace:Wheelhouse.Editor.Panels;assembly=Wheelhouse.Editor"
                         xmlns:editor="clr-namespace:Wheelhouse.Editor;assembly=Wheelhouse.Editor"
                         d:DataContext="{d:DesignInstance Type=panels:InspectorViewModel}">
                <StackPanel>
                    <TextBlock Text="{Binding SelectionTitel}" />
                    <StackPanel DataContext="{Binding Arrange}">
                        <TextBlock Text="{Binding SizeCaption}" />
                        <TextBlock Text="{Binding Element.Name}" />
                        <ListBox ItemsSource="{x:Static panels:ArrangeViewModel.NudgeSteps}" />
                        <Button CommandParameter="{x:Static editor:AlignEdge.Middle}" />
                    </StackPanel>
                    <ItemsControl ItemsSource="{Binding Vector.Colors}">
                        <ItemsControl.ItemTemplate>
                            <DataTemplate>
                                <TextBlock Text="{Binding Label}" ToolTip="{Binding Colour}" />
                            </DataTemplate>
                        </ItemsControl.ItemTemplate>
                    </ItemsControl>
                </StackPanel>
            </UserControl>
            """);
        var checker = new XamlChecker();
        checker.Check(file);
        Assert.Equal(3, checker.Errors.Count);
        Assert.Contains(checker.Errors, e => e.Contains("'SelectionTitel'", StringComparison.Ordinal));
        Assert.Contains(checker.Errors, e => e.Contains("ArrangeViewModel has no public instance property 'Element'", StringComparison.Ordinal));
        Assert.Contains(checker.Errors, e => e.Contains("VectorColorItem has no public instance property 'Colour'", StringComparison.Ordinal));
        Assert.Equal(["Broken.xaml: {x:Static editor:AlignEdge.Middle} — no public static member"], checker.StaticErrors);
        Assert.Empty(checker.Unverified);
    }

    static IEnumerable<string> Keys(string file) =>
        XDocument.Load(file).Descendants().Select(e => e.Attribute(Xaml + "Key")?.Value).OfType<string>();

    [GeneratedRegex(@"\{(?:StaticResource|DynamicResource) (?<key>[A-Za-z][A-Za-z0-9]*)\}")]
    private static partial Regex ResourceReference();

    [GeneratedRegex(@"(?:SetResourceReference\([^,]+,\s*|TryFindResource\()""(?<key>[^""]+)""")]
    private static partial Regex CodeResourceReference();

    /// Walks a XAML file, tracking the data context type of every element.
    sealed class XamlChecker
    {
        static readonly Assembly EditorAssembly = typeof(EditorModel).Assembly;
        static readonly Assembly CoreAssembly = typeof(RGBAColor).Assembly;

        Dictionary<string, string> _prefixes = [];
        string _file = "";

        public List<string> Errors { get; } = [];
        public List<string> Unverified { get; } = [];
        public List<string> StaticErrors { get; } = [];
        public int CheckedBindings { get; private set; }
        public int CheckedStatics { get; private set; }

        public void Check(string file)
        {
            _file = Path.GetFileName(file);
            var document = XDocument.Load(file);
            _prefixes = document.Root!.Attributes()
                .Where(a => a.IsNamespaceDeclaration && a.Name.Namespace == XNamespace.Xmlns)
                .ToDictionary(a => a.Name.LocalName, a => a.Value);
            Visit(document.Root!, null, null);
        }

        /// The type a XAML type name ("panels:LayerItem") refers to, or null for types in the WPF
        /// app itself (which these tests can't load).
        Type? ResolveType(string qualified)
        {
            var parts = qualified.Split(':', 2);
            if (parts.Length != 2 || !_prefixes.TryGetValue(parts[0], out var ns)) return null;
            var match = Regex.Match(ns, @"^clr-namespace:(?<ns>[^;]+)(;assembly=(?<asm>.+))?$");
            if (!match.Success) return null;
            var assembly = match.Groups["asm"].Value switch
            {
                "Wheelhouse.Editor" => EditorAssembly,
                "Wheelhouse.Core" => CoreAssembly,
                _ => null,
            };
            return assembly?.GetType($"{match.Groups["ns"].Value}.{parts[1]}", throwOnError: true);
        }

        void Visit(XElement element, Type? context, Type? itemType)
        {
            bool isPropertyElement = element.Name.LocalName.Contains('.');
            // A grouped list's headings bind to WPF's CollectionViewGroup.
            if (element.Name == Wpf + "GroupStyle.HeaderTemplate") itemType = typeof(CollectionViewGroupStandIn);
            if (element.Name == Wpf + "DataTemplate" && element.Attribute("DataType") is { } dataType)
            {
                context = TypeFromMarkup(dataType.Value) ?? context;
            }
            else if (element.Attribute(Design + "DataContext") is { } design)
            {
                var name = Regex.Match(design.Value, @"Type=(?<type>[\w:]+)").Groups["type"].Value;
                context = ResolveType(name);
                if (context is null) Unverified.Add($"{_file}: design type {design.Value}");
            }
            else if ((element.Name == Wpf + "DataTemplate" || element.Name == Wpf + "Style") && itemType is not null)
            {
                context = itemType;
            }

            if (element.Attribute("DataContext") is { } dataContext && dataContext.Value.StartsWith("{Binding", StringComparison.Ordinal))
            {
                context = CheckBinding(dataContext.Value, context, "DataContext");
            }

            Type? childItems = isPropertyElement ? itemType : null;
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration || attribute.Name.LocalName == "DataContext" && attribute.Name.Namespace == XNamespace.None) continue;
                var value = attribute.Value;
                if (value.StartsWith("{x:Static ", StringComparison.Ordinal)) CheckStatic(value);
                if (value.StartsWith("{Binding", StringComparison.Ordinal))
                {
                    var resolved = CheckBinding(value, context, attribute.Name.LocalName);
                    if (attribute.Name.LocalName == "ItemsSource") childItems = ElementType(resolved);
                }
                else if (attribute.Name.LocalName == "ItemsSource" && value.StartsWith("{x:Static ", StringComparison.Ordinal))
                {
                    childItems = ElementType(StaticType(value));
                }
            }

            foreach (var child in element.Elements())
            {
                bool itemsProperty = child.Name.LocalName.EndsWith(".ItemTemplate", StringComparison.Ordinal) ||
                                     child.Name.LocalName.EndsWith(".ItemContainerStyle", StringComparison.Ordinal);
                Visit(child, context, itemsProperty ? childItems : isPropertyElement ? itemType : null);
            }
        }

        Type? TypeFromMarkup(string markup)
        {
            var match = Regex.Match(markup, @"^\{x:Type (?<type>[\w:]+)\}$");
            return match.Success ? ResolveType(match.Groups["type"].Value) : null;
        }

        /// Checks "{Binding Path, …}" against <paramref name="context"/> and returns the bound type.
        Type? CheckBinding(string markup, Type? context, string attribute)
        {
            var body = markup["{Binding".Length..^1].Trim();
            var parts = SplitTopLevel(body);
            string path = "";
            foreach (var part in parts)
            {
                var trimmed = part.Trim();
                if (trimmed.Length == 0) continue;
                int equals = trimmed.IndexOf('=');
                if (equals < 0)
                {
                    path = trimmed;
                    continue;
                }
                var name = trimmed[..equals].Trim();
                if (name is "RelativeSource" or "ElementName" or "Source") return null; // not the data context
                if (name == "Path") path = trimmed[(equals + 1)..].Trim();
            }
            if (path.Length == 0 || path == ".") return context;
            if (path.StartsWith('(')) return null; // attached property
            if (context is null)
            {
                Unverified.Add($"{_file}: {attribute}=\"{markup}\" has no known data context");
                return null;
            }
            CheckedBindings++;
            var type = context;
            foreach (var segment in path.Split('.'))
            {
                var name = segment.Split('[')[0];
                var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.FlattenHierarchy);
                if (property is null)
                {
                    Errors.Add($"{_file}: {attribute}=\"{markup}\" — {type.Name} has no public instance property '{name}'");
                    return null;
                }
                type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
                if (segment.Contains('[')) return null;
            }
            return type;
        }

        void CheckStatic(string markup)
        {
            var match = Regex.Match(markup, @"^\{x:Static (?<type>[\w:]+)\.(?<member>\w+)\}$");
            if (!match.Success)
            {
                StaticErrors.Add($"{_file}: unreadable {markup}");
                return;
            }
            var type = ResolveType(match.Groups["type"].Value);
            if (type is null) return; // a type in the WPF app (compiled with it)
            CheckedStatics++;
            var member = type.GetMember(match.Groups["member"].Value, BindingFlags.Public | BindingFlags.Static);
            if (member.Length == 0) StaticErrors.Add($"{_file}: {markup} — no public static member");
        }

        Type? StaticType(string markup)
        {
            var match = Regex.Match(markup, @"^\{x:Static (?<type>[\w:]+)\.(?<member>\w+)\}$");
            if (!match.Success || ResolveType(match.Groups["type"].Value) is not { } type) return null;
            var member = type.GetMember(match.Groups["member"].Value, BindingFlags.Public | BindingFlags.Static).FirstOrDefault();
            return member switch
            {
                PropertyInfo p => p.PropertyType,
                FieldInfo f => f.FieldType,
                _ => null,
            };
        }

        /// T for a type implementing IEnumerable&lt;T&gt;.
        static Type? ElementType(Type? collection)
        {
            if (collection is null || collection == typeof(string)) return null;
            var enumerable = collection.IsGenericType && collection.GetGenericTypeDefinition() == typeof(IEnumerable<>)
                ? collection
                : collection.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
            return enumerable?.GetGenericArguments()[0] ?? (typeof(IEnumerable).IsAssignableFrom(collection) ? typeof(object) : null);
        }

        /// The public properties of WPF's CollectionViewGroup (which these tests can't load), for
        /// group heading templates.
        sealed class CollectionViewGroupStandIn
        {
            public object? Name { get; init; }
            public int ItemCount { get; init; }
            public IList Items { get; init; } = Array.Empty<object>();
        }

        /// Splits "a, b='x, y', c={d, e}" at the commas that aren't inside quotes or braces.
        static List<string> SplitTopLevel(string text)
        {
            var parts = new List<string>();
            int depth = 0, start = 0;
            bool quoted = false;
            for (int i = 0; i < text.Length; i++)
            {
                switch (text[i])
                {
                    case '\'': quoted = !quoted; break;
                    case '{' when !quoted: depth++; break;
                    case '}' when !quoted: depth--; break;
                    case ',' when !quoted && depth == 0:
                        parts.Add(text[start..i]);
                        start = i + 1;
                        break;
                }
            }
            parts.Add(text[start..]);
            return parts;
        }
    }
}
