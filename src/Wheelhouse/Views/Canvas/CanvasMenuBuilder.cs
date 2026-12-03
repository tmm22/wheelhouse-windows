using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Wheelhouse.Editor;
using Wheelhouse.Shell;

namespace Wheelhouse.Views.Canvas;

/// Turns the canvas menu (<see cref="CanvasMenu"/>) into WPF menu items bound to the window's
/// commands, so they show the same shortcuts and enable themselves like the menu bar.
static class CanvasMenuBuilder
{
    public static Control Build(CanvasMenuItem item, IInputElement target)
    {
        if (item.IsSeparator) return new Separator();
        var menuItem = new MenuItem { Header = AccessKeyTitle(item) };
        if (item.Submenu is { } submenu)
        {
            foreach (var child in submenu) menuItem.Items.Add(Build(child, target));
            return menuItem;
        }
        if (item.Command is { } command)
        {
            menuItem.Command = CommandFor(command);
            menuItem.CommandTarget = target;
        }
        return menuItem;
    }

    static ICommand CommandFor(CanvasMenuCommand command) => command switch
    {
        CanvasMenuCommand.EditText => EditorCommands.EditText,
        CanvasMenuCommand.Crop => EditorCommands.Crop,
        CanvasMenuCommand.ChoosePhotoForFrame => EditorCommands.ChoosePhotoForFrame,
        CanvasMenuCommand.DetachPhoto => EditorCommands.DetachPhoto,
        CanvasMenuCommand.AddCutLine => EditorCommands.AddCutLine,
        CanvasMenuCommand.TurnIntoFrame => EditorCommands.TurnIntoFrame,
        CanvasMenuCommand.PutPhotoInFrame => EditorCommands.PutPhotoInFrame,
        CanvasMenuCommand.RemoveBackground => EditorCommands.RemoveBackground,
        CanvasMenuCommand.OpenCutoutStudio => EditorCommands.CutoutStudio,
        CanvasMenuCommand.Cut => ApplicationCommands.Cut,
        CanvasMenuCommand.Copy => ApplicationCommands.Copy,
        CanvasMenuCommand.Paste => ApplicationCommands.Paste,
        CanvasMenuCommand.Duplicate => EditorCommands.Duplicate,
        CanvasMenuCommand.Delete => ApplicationCommands.Delete,
        CanvasMenuCommand.BringToFront => EditorCommands.BringToFront,
        CanvasMenuCommand.BringForward => EditorCommands.BringForward,
        CanvasMenuCommand.SendBackward => EditorCommands.SendBackward,
        CanvasMenuCommand.SendToBack => EditorCommands.SendToBack,
        CanvasMenuCommand.ToggleLock => EditorCommands.ToggleLock,
        CanvasMenuCommand.CopyAsPng => EditorCommands.CopyAsPng,
        _ => EditorCommands.SaveSelectionToLogoLibrary,
    };

    /// Windows menus underline an access key; these follow the Edit and Arrange menus.
    static string AccessKeyTitle(CanvasMenuItem item) => item.Command switch
    {
        CanvasMenuCommand.EditText => "Edit Te_xt",
        CanvasMenuCommand.Crop => "_" + item.Title,
        CanvasMenuCommand.ChoosePhotoForFrame => item.Title.StartsWith("Replace", StringComparison.Ordinal) ? "Re_place Photo…" : "C_hoose Photo…",
        CanvasMenuCommand.DetachPhoto => "D_etach Photo",
        CanvasMenuCommand.AddCutLine => "Add C_ut Line",
        CanvasMenuCommand.TurnIntoFrame => "Turn _into Frame",
        CanvasMenuCommand.PutPhotoInFrame => "Put P_hoto in Frame",
        CanvasMenuCommand.RemoveBackground => "_Remove Background",
        CanvasMenuCommand.OpenCutoutStudio => "Open C_ut-out Studio…",
        CanvasMenuCommand.Cut => "Cu_t",
        CanvasMenuCommand.Copy => "_Copy",
        CanvasMenuCommand.Paste => "_Paste",
        CanvasMenuCommand.Duplicate => "_Duplicate",
        CanvasMenuCommand.Delete => "De_lete",
        CanvasMenuCommand.BringToFront => "Bring to _Front",
        CanvasMenuCommand.BringForward => "Bring _Forward",
        CanvasMenuCommand.SendBackward => "Send _Backward",
        CanvasMenuCommand.SendToBack => "Send to Bac_k",
        CanvasMenuCommand.ToggleLock => "_" + item.Title,
        CanvasMenuCommand.CopyAsPng => "Copy as P_NG",
        CanvasMenuCommand.SaveToLogoLibrary => "_Save to Logo Library…",
        _ => item.Submenu is not null ? "_" + item.Title : item.Title,
    };
}

/// The few Win32 values WPF doesn't expose.
static partial class NativeCanvasMethods
{
    [LibraryImport("user32.dll")]
    private static partial uint GetDoubleClickTime();

    /// The user's double-click speed in milliseconds (also used for double taps).
    public static uint DoubleClickTime
    {
        get
        {
            try
            {
                return GetDoubleClickTime();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
            {
                return 500;
            }
        }
    }
}
