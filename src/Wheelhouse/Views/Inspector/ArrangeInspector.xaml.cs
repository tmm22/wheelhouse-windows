using System.ComponentModel;
using System.Windows.Controls;
using Wheelhouse.Controls;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Inspector;

/// The Position & size, Align, Nudge and Layer order sections (the Mac's ArrangeInspector).
public partial class ArrangeInspector : UserControl
{
    ArrangeViewModel? _viewModel;

    public ArrangeInspector()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_viewModel is not null) _viewModel.PropertyChanged -= ViewModelChanged;
            _viewModel = e.NewValue as ArrangeViewModel;
            if (_viewModel is not null) _viewModel.PropertyChanged += ViewModelChanged;
            UpdateLockGlyph();
        };
    }

    void ViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(ArrangeViewModel.IsLocked)) UpdateLockGlyph();
    }

    /// A closed padlock while everything selected is locked (the button then unlocks).
    void UpdateLockGlyph() => LockButton.Glyph = _viewModel?.IsLocked == true ? Glyphs.Lock : Glyphs.Unlock;
}
