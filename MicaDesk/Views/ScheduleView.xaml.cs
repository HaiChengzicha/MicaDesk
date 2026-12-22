using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MicaDesk.Helpers;
using MicaDesk.ViewModels;

namespace MicaDesk.Views;

public partial class ScheduleView : UserControl
{
    private const string OverdueDragFormat = "MicaDesk.OverdueScheduleId";

    private IPopupGuardHost? _activeGuardHost;
    private int _openPopupCount;
    private Point _dragStartPoint;
    private ScheduleEntryViewModel? _pendingDragEntry;

    public ScheduleView()
    {
        InitializeComponent();
        Unloaded += (_, _) => ReleaseAllPopupGuards();
    }

    private void OnTitleInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is ScheduleViewModel vm)
        {
            vm.AddScheduleCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnCustomTimeKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ScheduleViewModel vm) return;
        if (e.Key == Key.Enter)
        {
            vm.ApplyCustomTimeInputCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.IsTimePickerOpen = false;
            e.Handled = true;
        }
    }

    private void OnTimePopupOpened(object? sender, EventArgs e)
    {
        OnAnyPopupOpened(sender, e);
        Dispatcher.InvokeAsync(() =>
        {
            if (TimePickerPopup.IsOpen)
            {
                CustomTimeTextBox.Focus();
                CustomTimeTextBox.SelectAll();
            }
        });
    }

    private void OnSubTaskInputKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScheduleEntryViewModel entry })
        {
            if (e.Key == Key.Enter)
            {
                entry.AddSubTaskCommand.Execute(null);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                entry.IsExpanded = false;
                e.Handled = true;
            }
        }
    }

    private void OnToggleExpandSubTaskClicked(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject btn)
        {
            Dispatcher.InvokeAsync(() =>
            {
                if (btn is FrameworkElement { DataContext: ScheduleEntryViewModel { IsExpanded: true } })
                {
                    var card = FindAncestor<Border>(btn, "RowBorder");
                    var input = card != null ? FindDescendant<TextBox>(card, "SubTaskInputBox") : null;
                    input?.Focus();
                }
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void OnScheduleRowMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pendingDragEntry = null;
        if (e.OriginalSource is DependencyObject dep && IsInteractiveChild(dep))
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ScheduleEntryViewModel entry } && entry.IsOverduePastDay)
        {
            _dragStartPoint = e.GetPosition(this);
            _pendingDragEntry = entry;
        }
    }

    private void OnScheduleRowMouseMove(object sender, MouseEventArgs e)
    {
        if (_pendingDragEntry == null || e.LeftButton != MouseButtonState.Pressed)
        {
            _pendingDragEntry = null;
            return;
        }

        var pos = e.GetPosition(this);
        if (Math.Abs(pos.X - _dragStartPoint.X) < 6 && Math.Abs(pos.Y - _dragStartPoint.Y) < 6)
        {
            return;
        }

        var entry = _pendingDragEntry;
        _pendingDragEntry = null;
        if (DataContext is not ScheduleViewModel vm || !entry.IsOverduePastDay) return;

        vm.IsDraggingOverdueItem = true;
        try
        {
            var data = new DataObject(OverdueDragFormat, entry.Id);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Move);
        }
        finally
        {
            vm.IsDraggingOverdueItem = false;
            vm.IsPlaceholderDropHighlighted = false;
            foreach (var g in vm.ScheduleGroups)
            {
                g.IsDropTargetHighlighted = false;
            }
        }
    }

    private void OnTodayGroupDragOver(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScheduleGroupViewModel { IsTodayGroup: true } group } &&
            e.Data.GetDataPresent(OverdueDragFormat))
        {
            e.Effects = DragDropEffects.Move;
            group.IsDropTargetHighlighted = true;
            e.Handled = true;
        }
    }

    private void OnTodayGroupDragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScheduleGroupViewModel group })
        {
            group.IsDropTargetHighlighted = false;
        }
    }

    private void OnTodayGroupDrop(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ScheduleGroupViewModel { IsTodayGroup: true } group })
        {
            group.IsDropTargetHighlighted = false;
            if (e.Data.GetDataPresent(OverdueDragFormat) &&
                e.Data.GetData(OverdueDragFormat) is string id &&
                DataContext is ScheduleViewModel vm)
            {
                vm.RescheduleToToday(id);
                e.Handled = true;
            }
        }
    }

    private void OnTodayPlaceholderDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(OverdueDragFormat) && DataContext is ScheduleViewModel vm)
        {
            e.Effects = DragDropEffects.Move;
            vm.IsPlaceholderDropHighlighted = true;
            e.Handled = true;
        }
    }

    private void OnTodayPlaceholderDragLeave(object sender, DragEventArgs e)
    {
        if (DataContext is ScheduleViewModel vm)
        {
            vm.IsPlaceholderDropHighlighted = false;
        }
    }

    private void OnTodayPlaceholderDrop(object sender, DragEventArgs e)
    {
        if (DataContext is ScheduleViewModel vm)
        {
            vm.IsPlaceholderDropHighlighted = false;
            if (e.Data.GetDataPresent(OverdueDragFormat) &&
                e.Data.GetData(OverdueDragFormat) is string id)
            {
                vm.RescheduleToToday(id);
                e.Handled = true;
            }
        }
    }

    private static bool IsInteractiveChild(DependencyObject source)
    {
        var cur = source;
        while (cur != null)
        {
            if (cur is ButtonBase or TextBoxBase)
            {
                return true;
            }
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    private static T? FindAncestor<T>(DependencyObject start, string name) where T : FrameworkElement
    {
        var current = start;
        while (current != null)
        {
            if (current is T match && match.Name == name)
            {
                return match;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root, string name) where T : FrameworkElement
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && match.Name == name)
            {
                return match;
            }
            var nested = FindDescendant<T>(child, name);
            if (nested != null)
            {
                return nested;
            }
        }
        return null;
    }

    private void OnAnyPopupOpened(object? sender, EventArgs e)
    {
        if (_activeGuardHost == null)
        {
            _activeGuardHost = Window.GetWindow(this) as IPopupGuardHost;
        }
        if (_activeGuardHost != null)
        {
            _openPopupCount++;
            _activeGuardHost.BeginPopupGuard();
        }
    }

    private void OnAnyPopupClosed(object? sender, EventArgs e)
    {
        if (_activeGuardHost != null && _openPopupCount > 0)
        {
            _openPopupCount--;
            _activeGuardHost.EndPopupGuard();
            if (_openPopupCount == 0) _activeGuardHost = null;
        }
    }

    private void ReleaseAllPopupGuards()
    {
        while (_activeGuardHost != null && _openPopupCount > 0)
        {
            _openPopupCount--;
            _activeGuardHost.EndPopupGuard();
        }
        _activeGuardHost = null;
    }
}
