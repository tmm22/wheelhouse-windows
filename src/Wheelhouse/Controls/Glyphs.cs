using Wheelhouse.Core;
using Wheelhouse.Editor;

namespace Wheelhouse.Controls;

/// Icon characters from Segoe Fluent Icons (with the same code points in Segoe MDL2 Assets on
/// Windows 10), standing in for the Mac version's SF Symbols.
public static class Glyphs
{
    public const string Text = "";
    public const string Shape = "";
    public const string Image = "";
    public const string Logo = "";
    public const string RemoveBackground = "";
    public const string CutoutStudio = "";
    public const string Crop = "";
    public const string Arrange = "";
    public const string Zoom = "";
    public const string Export = "";
    public const string Snapping = "";
    public const string Sidebar = "";
    public const string Inspector = "";
    public const string Layers = "";
    public const string Lock = "";
    public const string Unlock = "";
    public const string Show = "";
    public const string Hide = "";
    public const string Delete = "";
    public const string Duplicate = "";
    public const string Undo = "";
    public const string Redo = "";
    public const string Print = "";
    public const string Folder = "";
    public const string Settings = "";
    public const string AlignLeft = "";
    public const string AlignCenter = "";
    public const string AlignRight = "";
    public const string BringForward = "";
    public const string SendBackward = "";
    public const string RotateLeft = "";
    public const string RotateRight = "";
    public const string FlipHorizontal = "";
    public const string FlipVertical = "";
    public const string History = "";
    public const string Document = "";
    /// A picture in a frame (frames and the Frames tab).
    public const string Frame = "";
    public const string Cut = "";
    public const string Shuffle = "";
    public const string ZoomIn = "";
    public const string ZoomOut = "";

    public static string For(SidebarTab tab) => tab switch
    {
        SidebarTab.Brand => Logo,
        SidebarTab.Elements => Shape,
        SidebarTab.Frames => Frame,
        SidebarTab.Text => Text,
        _ => Layers,
    };

    public static string For(ElementKind kind) => kind switch
    {
        ElementKind.Text => Text,
        ElementKind.Shape => Shape,
        ElementKind.Image => Image,
        ElementKind.Frame => Frame,
        _ => Logo,
    };
}
