using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Wheelhouse.Controls;
using Wheelhouse.Editor;
using Wheelhouse.Editor.Panels;

namespace Wheelhouse.Views.Sidebar;

/// The Layers panel (the Mac's LayersPanel): the list's selection is the editor's selection
/// (both ways), rows can be dragged to reorder or moved with Alt+arrows, renamed inline
/// (F2 or double-click), locked, hidden, duplicated and deleted.
public partial class LayersPanel : UserControl
{
    const string RowsFormat = "Wheelhouse.LayerRows";

    EditorModel? _model;
    LayersPanelModel? _layers;
    bool _syncing;
    Point? _pressPoint;
    LayerItem? _pressed;
    LayerItem? _selectOnRelease;
    InsertionAdorner? _insertion;

    public LayersPanel()
    {
        InitializeComponent();
        List.SelectionChanged += ListSelectionChanged;
        List.PreviewKeyDown += ListKeyDown;
        List.PreviewMouseLeftButtonDown += ListMouseDown;
        List.PreviewMouseMove += ListMouseMove;
        List.PreviewMouseLeftButtonUp += ListMouseUp;
        List.DragOver += ListDragOver;
        List.DragLeave += (_, _) => _insertion?.Hide();
        List.Drop += ListDrop;
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => Detach();
    }

    /// Connects the panel to a window's editor. Thumbnails are drawn off the UI thread.
    public void Setup(EditorModel model)
    {
        _model = model;
        _layers = new LayersPanelModel(model, image => SkiaBitmaps.ToFrozenBitmap(image, 192));
        DataContext = _layers;
        model.PropertyChanged += ModelChanged;
        SyncSelectionFromModel();
    }

    void Attach()
    {
        if (_layers is null || _model is null) return;
        _layers.Attach();
        _model.PropertyChanged -= ModelChanged;
        _model.PropertyChanged += ModelChanged;
        SyncSelectionFromModel();
    }

    /// Stops following the editor for good (the window closed).
    public void Release()
    {
        Detach();
        _layers?.Dispose();
    }

    void Detach()
    {
        _layers?.Detach();
        if (_model is not null) _model.PropertyChanged -= ModelChanged;
    }

    // MARK: - Selection (both ways)

    void ModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(EditorModel.Selection) or nameof(EditorModel.Design)) SyncSelectionFromModel();
    }

    void SyncSelectionFromModel()
    {
        if (_layers is null) return;
        var wanted = _layers.Items.Where(i => i.IsSelected).ToList();
        var current = List.SelectedItems.Cast<LayerItem>().ToList();
        if (wanted.Count == current.Count && wanted.All(current.Contains)) return;
        _syncing = true;
        try
        {
            List.SelectedItems.Clear();
            foreach (var item in wanted) List.SelectedItems.Add(item);
        }
        finally
        {
            _syncing = false;
        }
        if (wanted.FirstOrDefault() is { } first) List.ScrollIntoView(first);
    }

    void ListSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _layers is null) return;
        _layers.Select(List.SelectedItems.Cast<LayerItem>().Select(i => i.Id));
    }

    // MARK: - Keyboard

    void ListKeyDown(object sender, KeyEventArgs e)
    {
        if (_layers is null || _model is null || e.OriginalSource is TextBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        bool alt = Keyboard.Modifiers.HasFlag(ModifierKeys.Alt);
        ArrangeOrder? order = (alt, key) switch
        {
            (true, Key.Up) => ArrangeOrder.Forward,
            (true, Key.Down) => ArrangeOrder.Backward,
            (true, Key.Home) => ArrangeOrder.Front,
            (true, Key.End) => ArrangeOrder.Back,
            _ => null,
        };
        if (order is { } move)
        {
            _layers.MoveSelection(move);
            FocusSelectedRow();
            e.Handled = true;
            return;
        }
        switch (key)
        {
            case Key.F2 when FocusedItem() is { } item:
                _layers.BeginRename(item.Id);
                e.Handled = true;
                break;
            case Key.Delete or Key.Back when _model.HasSelection:
                DeleteKeepingFocus(() => _model.DeleteSelection());
                e.Handled = true;
                break;
        }
    }

    LayerItem? FocusedItem() =>
        (Keyboard.FocusedElement as DependencyObject is { } focused
            ? ItemsControl.ContainerFromElement(List, focused) as ListBoxItem
            : null)?.DataContext as LayerItem
        ?? List.SelectedItem as LayerItem;

    /// Deletes, then puts the keyboard on the row now where the first deleted one was (or on the
    /// canvas when no layers are left), so keyboard users don't lose their place.
    void DeleteKeepingFocus(Action delete)
    {
        int row = List.SelectedIndex;
        if (FocusedItem() is { } focused && _layers?.Items.IndexOf(focused) is int index and >= 0) row = Math.Min(row < 0 ? index : row, index);
        delete();
        int count = _layers?.Items.Count ?? 0;
        if (count == 0)
        {
            _model?.CanvasCommands.FocusCanvas?.Invoke();
            return;
        }
        var target = _layers!.Items[Math.Clamp(row, 0, count - 1)];
        List.ScrollIntoView(target);
        List.UpdateLayout();
        (List.ItemContainerGenerator.ContainerFromItem(target) as ListBoxItem)?.Focus();
    }

    void FocusSelectedRow()
    {
        if (List.SelectedItem is not { } item) return;
        List.ScrollIntoView(item);
        List.UpdateLayout();
        (List.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
    }

    // MARK: - Renaming

    void RowDoubleClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) is not null) return;
        if ((sender as FrameworkElement)?.DataContext is LayerItem item) _layers?.BeginRename(item.Id);
        e.Handled = true;
    }

    void RenameVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || e.NewValue is not true) return;
        // Wait for the box to be laid out before giving it the keyboard.
        Dispatcher.BeginInvoke(() =>
        {
            box.Focus();
            box.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    void RenameKeyDown(object sender, KeyEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not LayerItem item || _layers is null) return;
        switch (e.Key)
        {
            case Key.Enter:
                _layers.CommitRename(item.Id);
                RefocusRow(item);
                e.Handled = true;
                break;
            case Key.Escape:
                _layers.CancelRename(item.Id);
                RefocusRow(item);
                e.Handled = true;
                break;
        }
    }

    void RenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is LayerItem item) _layers?.CommitRename(item.Id);
    }

    void RefocusRow(LayerItem item) =>
        Dispatcher.BeginInvoke(() => (List.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus(),
                               System.Windows.Threading.DispatcherPriority.Input);

    // MARK: - Row buttons and menu

    /// Opens the menu for the row under the pointer (or the focused row, with Shift+F10 or the
    /// menu key); not on the empty space below the rows.
    void RowMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (e.OriginalSource is not DependencyObject source ||
            ItemsControl.ContainerFromElement(List, source) is not ListBoxItem { DataContext: LayerItem item } ||
            List.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        menu.DataContext = item;
    }

    static LayerItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as LayerItem;

    void LockButtonClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _layers?.ToggleLocked(item.Id);
    }

    void HideButtonClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _layers?.ToggleHidden(item.Id);
    }

    void RenameClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _layers?.BeginRename(item.Id);
    }

    void DuplicateClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) _layers?.Duplicate(item.Id);
    }

    void LockClicked(object sender, RoutedEventArgs e) => LockButtonClicked(sender, e);

    void HideClicked(object sender, RoutedEventArgs e) => HideButtonClicked(sender, e);

    void DeleteClicked(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item && _layers is { } layers) DeleteKeepingFocus(() => layers.Delete(item.Id));
    }

    void FrontClicked(object sender, RoutedEventArgs e) => MoveFromMenu(sender, ArrangeOrder.Front);
    void ForwardClicked(object sender, RoutedEventArgs e) => MoveFromMenu(sender, ArrangeOrder.Forward);
    void BackwardClicked(object sender, RoutedEventArgs e) => MoveFromMenu(sender, ArrangeOrder.Backward);
    void BackClicked(object sender, RoutedEventArgs e) => MoveFromMenu(sender, ArrangeOrder.Back);

    void MoveFromMenu(object sender, ArrangeOrder order)
    {
        if (ItemOf(sender) is not { } item || _layers is null) return;
        _layers.Target(item.Id);
        _layers.MoveSelection(order);
    }

    // MARK: - Drag to reorder

    void ListMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressPoint = null;
        _pressed = null;
        _selectOnRelease = null;
        if (e.OriginalSource is not DependencyObject source) return;
        if (FindAncestor<ButtonBase>(source) is not null || FindAncestor<TextBox>(source) is not null) return;
        if (ItemsControl.ContainerFromElement(List, source) is not ListBoxItem { DataContext: LayerItem item } container) return;
        _pressPoint = e.GetPosition(List);
        _pressed = item;
        // Pressing a row that is part of a multiple selection keeps the selection, so it can be
        // dragged as a group; a plain click (no drag) selects just that row on release.
        if (container.IsSelected && List.SelectedItems.Count > 1 && Keyboard.Modifiers == ModifierKeys.None && e.ClickCount == 1)
        {
            _selectOnRelease = item;
            container.Focus();
            e.Handled = true;
        }
    }

    void ListMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_selectOnRelease is { } item)
        {
            // Change the list and the editor in one step (clearing first would briefly select nothing).
            _syncing = true;
            try
            {
                List.SelectedItems.Clear();
                List.SelectedItem = item;
            }
            finally
            {
                _syncing = false;
            }
            _layers?.Select([item.Id]);
        }
        _pressPoint = null;
        _pressed = null;
        _selectOnRelease = null;
    }

    void ListMouseMove(object sender, MouseEventArgs e)
    {
        if (_pressPoint is not { } start || _pressed is not { } pressed || _layers is null || e.LeftButton != MouseButtonState.Pressed) return;
        var delta = e.GetPosition(List) - start;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }
        _pressPoint = null;
        _selectOnRelease = null;
        var ids = pressed.IsSelected ? _layers.Items.Where(i => i.IsSelected).Select(i => i.Id) : [pressed.Id];
        var rows = _layers.RowsOf(ids).ToArray();
        var data = new DataObject(RowsFormat, rows);
        // A fresh insertion line for each drag (switching tabs removes adorners from the layer).
        var layer = AdornerLayer.GetAdornerLayer(List);
        _insertion = layer is null ? null : new InsertionAdorner(List);
        if (_insertion is not null) layer!.Add(_insertion);
        try
        {
            DragDrop.DoDragDrop(List, data, DragDropEffects.Move);
        }
        finally
        {
            if (_insertion is not null) layer?.Remove(_insertion);
            _insertion = null;
            _pressed = null;
        }
    }

    /// The insertion row under the pointer, and where to draw the insertion line (in list coordinates).
    (int Row, double LineY) DropTarget(DragEventArgs e)
    {
        int count = _layers?.Items.Count ?? 0;
        var point = e.GetPosition(List);
        if (List.InputHitTest(point) is DependencyObject hit &&
            ItemsControl.ContainerFromElement(List, hit) is ListBoxItem container)
        {
            int index = List.ItemContainerGenerator.IndexFromContainer(container);
            var local = e.GetPosition(container);
            bool lower = local.Y > container.ActualHeight / 2;
            var top = container.TranslatePoint(new Point(0, 0), List).Y;
            return (LayersPanelModel.DropRow(index, lower, count), lower ? top + container.ActualHeight : top);
        }
        // Past the last row: the bottom of the stack.
        var last = count > 0 ? List.ItemContainerGenerator.ContainerFromIndex(count - 1) as ListBoxItem : null;
        double y = last is not null ? last.TranslatePoint(new Point(0, last.ActualHeight), List).Y : 0;
        return (count, y);
    }

    void ListDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(RowsFormat))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
            return;
        }
        e.Effects = DragDropEffects.Move;
        var (_, y) = DropTarget(e);
        _insertion?.Show(y);
        AutoScroll(e.GetPosition(List).Y);
        e.Handled = true;
    }

    void ListDrop(object sender, DragEventArgs e)
    {
        _insertion?.Hide();
        if (_layers is null || e.Data.GetData(RowsFormat) is not int[] rows) return;
        var (row, _) = DropTarget(e);
        _layers.Move(rows, row);
        e.Handled = true;
    }

    /// Scrolls while dragging near the top or bottom edge, so rows out of sight can be reached.
    void AutoScroll(double y)
    {
        if (FindDescendant<ScrollViewer>(List) is not { } scroller) return;
        if (y < 28) scroller.LineUp();
        else if (y > List.ActualHeight - 28) scroller.LineDown();
    }

    static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null)
        {
            if (element is T match) return match;
            element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
        }
        return null;
    }

    static T? FindDescendant<T>(DependencyObject element) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is T match) return match;
            if (FindDescendant<T>(child) is { } found) return found;
        }
        return null;
    }

    /// The line showing where dragged rows will land.
    sealed class InsertionAdorner : Adorner
    {
        double _y;
        bool _visible;

        public InsertionAdorner(UIElement adorned) : base(adorned) => IsHitTestVisible = false;

        public void Show(double y)
        {
            if (_visible && Math.Abs(_y - y) < 0.5) return;
            _y = y;
            _visible = true;
            InvalidateVisual();
        }

        public void Hide()
        {
            if (!_visible) return;
            _visible = false;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (!_visible) return;
            var brush = TryFindResource("AccentFillColorDefaultBrush") as Brush ?? SystemColors.HighlightBrush;
            var pen = new Pen(brush, 2.5);
            double width = AdornedElement.RenderSize.Width;
            dc.DrawLine(pen, new Point(14, _y), new Point(width - 8, _y));
            dc.DrawEllipse(null, pen, new Point(10, _y), 4, 4);
        }
    }
}
