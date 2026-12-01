using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// The canvas section of the inspector (the Mac's CanvasInspector).
public partial class CanvasInspector : UserControl
{
    public CanvasInspector()
    {
        InitializeComponent();
        BuildSizeMenu();
    }

    /// "Choose a size…": the presets in groups (Print, Product, Shop, Social), each group's name
    /// shown as a heading the keyboard skips, as in the Mac's sectioned menu.
    void BuildSizeMenu()
    {
        foreach (var group in CanvasInspectorViewModel.PresetGroups)
        {
            if (SizeMenu.Items.Count > 0) SizeMenu.Items.Add(new Separator());
            var heading = new MenuItem { Header = group.Name, IsEnabled = false, FontWeight = FontWeights.SemiBold };
            SizeMenu.Items.Add(heading);
            foreach (var option in group.Presets)
            {
                var item = new MenuItem { Header = option.Title };
                AutomationProperties.SetName(item, option.Title);
                item.Click += (_, _) => (DataContext as CanvasInspectorViewModel)?.ApplyPresetCommand.Execute(option.Preset);
                SizeMenu.Items.Add(item);
            }
        }
    }
}
