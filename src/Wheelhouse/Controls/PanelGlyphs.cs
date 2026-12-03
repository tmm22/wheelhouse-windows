using System.Windows.Media;

namespace Wheelhouse.Controls;

/// More Segoe Fluent Icons characters for the sidebar and inspector (the rest are in <see cref="Glyphs"/>),
/// standing in for the Mac version's SF Symbols.
public static class PanelGlyphs
{
    public const string Add = "";
    public const string Remove = "";
    public const string ArrowUp = "";
    public const string ArrowDown = "";
    public const string ArrowLeft = "";
    public const string ArrowRight = "";
    public const string Move = "";
    public const string Bold = "";
    public const string Italic = "";
    public const string Underline = "";
    public const string Strikethrough = "";
    public const string AllCaps = "";
    public const string Search = "";
    public const string CheckMark = "";
    public const string ChevronDown = "";
    public const string More = "";
    public const string Rename = "";
    public const string Reload = "";
    public const string Update = "";
    public const string OpenFolder = "";
    public const string Palette = "";
    public const string Pin = "";
    public const string Edit = "";
    public const string Keyboard = "";
    public const string Info = "";
    public const string Copy = "";
    public const string List = "";
    public const string Close = "";
    public const string Swap = "";
}

/// Small vector icons drawn on a 16 × 16 grid, for actions Segoe Fluent Icons has no clear
/// symbol for (alignment, distribution, text alignment, front/back). Frozen, so they can be shared.
public static class PanelIcons
{
    /// Parses path markup with the non-zero fill rule ("F1"), so overlapping parts stay solid and
    /// rings drawn in the opposite direction become holes.
    static Geometry Make(string data)
    {
        var geometry = Geometry.Parse("F1 " + data);
        geometry.Freeze();
        return geometry;
    }

    public static readonly Geometry AlignLeft = Make("M1,1 h1.5 v14 h-1.5 z M4,3 h10 v4 h-10 z M4,9 h6 v4 h-6 z");
    public static readonly Geometry AlignCenter = Make("M7.25,1 h1.5 v14 h-1.5 z M2,3 h12 v4 h-12 z M4,9 h8 v4 h-8 z");
    public static readonly Geometry AlignRight = Make("M13.5,1 h1.5 v14 h-1.5 z M2,3 h10 v4 h-10 z M6,9 h6 v4 h-6 z");
    public static readonly Geometry AlignTop = Make("M1,1 h14 v1.5 h-14 z M3,4 h4 v10 h-4 z M9,4 h4 v6 h-4 z");
    public static readonly Geometry AlignMiddle = Make("M1,7.25 h14 v1.5 h-14 z M3,2 h4 v12 h-4 z M9,4 h4 v8 h-4 z");
    public static readonly Geometry AlignBottom = Make("M1,13.5 h14 v1.5 h-14 z M3,2 h4 v10 h-4 z M9,6 h4 v6 h-4 z");
    public static readonly Geometry DistributeHorizontally = Make("M1,1 h1.5 v14 h-1.5 z M13.5,1 h1.5 v14 h-1.5 z M6,4 h4 v8 h-4 z");
    public static readonly Geometry DistributeVertically = Make("M1,1 h14 v1.5 h-14 z M1,13.5 h14 v1.5 h-14 z M4,6 h8 v4 h-8 z");

    public static readonly Geometry TextLeft = Make("M1,2 h14 v1.5 h-14 z M1,6 h9 v1.5 h-9 z M1,10 h14 v1.5 h-14 z M1,13.5 h9 v1.5 h-9 z");
    public static readonly Geometry TextCenter = Make("M1,2 h14 v1.5 h-14 z M3.5,6 h9 v1.5 h-9 z M1,10 h14 v1.5 h-14 z M3.5,13.5 h9 v1.5 h-9 z");
    public static readonly Geometry TextRight = Make("M1,2 h14 v1.5 h-14 z M6,6 h9 v1.5 h-9 z M1,10 h14 v1.5 h-14 z M6,13.5 h9 v1.5 h-9 z");
    public static readonly Geometry TextJustify = Make("M1,2 h14 v1.5 h-14 z M1,6 h14 v1.5 h-14 z M1,10 h14 v1.5 h-14 z M1,13.5 h9 v1.5 h-9 z");

    /// A filled square in front of an outlined one.
    public static readonly Geometry BringToFront = Make("M6,6 h9 v9 h-9 z M7.5,7.5 v6 h6 v-6 z M1,1 h9 v9 h-9 z");
    /// An outlined square in front of a filled one.
    public static readonly Geometry SendToBack = Make("M10,6 h5 v9 h-9 v-5 h4 z M1,1 h9 v9 h-9 z M2.5,2.5 v6 h6 v-6 z");
}
