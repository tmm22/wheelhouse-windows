using System.Globalization;
using System.Windows.Controls;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// The Text, Font, Colour & spacing, Text effects and Curve sections for one text element (the
/// Mac's TextInspector).
public partial class TextInspector : UserControl
{
    public TextInspector()
    {
        InitializeComponent();
        // "Common sizes": one click sets the size (its own undo step, as on the Mac).
        foreach (var size in TextInspectorViewModel.CommonSizes)
        {
            var item = new MenuItem { Header = size.ToString(CultureInfo.CurrentCulture) };
            item.Click += (_, _) => (DataContext as TextInspectorViewModel)?.CommonSizeCommand.Execute(size);
            SizesMenu.Items.Add(item);
        }
    }
}
