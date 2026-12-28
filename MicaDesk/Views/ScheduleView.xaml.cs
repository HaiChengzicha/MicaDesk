using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MicaDesk.Helpers;
using MicaDesk.ViewModels;

namespace MicaDesk.Views;

public partial class ScheduleView : UserControl
{
    private const string ScheduleDragFormat = "MicaDesk.ScheduleItemId";

    private enum WeekNavHoverAction
    {
        None,
        PrevWeek,
        NextWeek,
        CurrentWeek
    }

    private readonly DispatcherTimer _weekNavHoverTimer;
    private readonly DispatcherTimer _feedbackHideTimer;

    private IPopupGuardHost? _activeGuardHost;
    private int _openPopupCount;
    private Point _dragStartPoint;
    private ScheduleEntryViewModel? _pendingDragEntry;
    private WeekNavHoverAction _pendingNavAction;

    public ScheduleView()
    {
        InitializeComponent();

        _weekNavHoverTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(420)
        };
        _weekNavHoverTimer.Tick += OnWeekNavHoverTimerTick;

        _feedbackHideTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(2400)
        };
        _feedbackHideTimer.Tick += (_, _) =>
        {
            _feedbackHideTimer.Stop();
            if (DataContext is ScheduleViewModel vm)
            {
                vm.ClearRescheduleFeedback();
            }
        };

        Unloaded += (_, _) =>
        {
            _weekNavHoverTimer.Stop();
            _feedbackHideTimer.Stop();
            DragPreviewLayer.Visibility = Visibility.Collapsed;
            ReleaseAllPopupGuards();
        };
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

        if (sender is FrameworkElement { DataContext: ScheduleEntryViewModel entry } && entry.CanDragReschedule)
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
        if (DataContext is not ScheduleViewModel vm || !entry.CanDragReschedule) return;
        if (!vm.BeginDragReschedule(entry)) return;

        var dragSource = (DependencyObject)sender;
        BeginDragPopupGuard();
        DragDrop.AddGiveFeedbackHandler(dragSource, OnScheduleGiveFeedback);
        DragPreviewLayer.Visibility = Visibility.Visible;
        UpdateDragPreviewPosition();

        try
        {
            var data = new DataObject(ScheduleDragFormat, entry.Id);
            DragDrop.DoDragDrop(dragSource, data, DragDropEffects.Move);
        }
        finally
        {
            StopWeekNavHoverTimer(vm);
            DragDrop.RemoveGiveFeedbackHandler(dragSource, OnScheduleGiveFeedback);
            DragPreviewLayer.Visibility = Visibility.Collapsed;
            vm.EndDragReschedule(entry);
            EndDragPopupGuard();
        }
    }

    private void OnScheduleGiveFeedback(object sender, GiveFeedbackEventArgs e)
    {
        UpdateDragPreviewPosition();
        e.UseDefaultCursors = true;
        e.Handled = true;
    }

    private void UpdateDragPreviewPosition()
    {
        if (DragPreviewLayer.Visibility != Visibility.Visible || PresentationSource.FromVisual(this) == null)
        {
            return;
        }

        try
        {
            if (!Win32WindowHelper.GetCursorPos(out var ptPx))
            {
                return;
            }

            var local = PointFromScreen(new Point(ptPx.X, ptPx.Y));
            double cardWidth = DragPreviewCard.ActualWidth > 0 ? DragPreviewCard.ActualWidth : 150;
            double cardHeight = DragPreviewCard.ActualHeight > 0 ? DragPreviewCard.ActualHeight : 28;
            double maxLeft = Math.Max(0, DragPreviewLayer.ActualWidth - cardWidth - 2);
            double maxTop = Math.Max(0, DragPreviewLayer.ActualHeight - cardHeight - 2);

            double x = Math.Clamp(local.X + 12, 0, maxLeft);
            double y = Math.Clamp(local.Y - 28, 0, maxTop);
            Canvas.SetLeft(DragPreviewCard, x);
            Canvas.SetTop(DragPreviewCard, y);
        }
        catch (InvalidOperationException)
        {
            // Window or visual tree detached mid-drag.
        }
    }

    private void OnCalendarDayDragOver(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: ThreeWeekDayViewModel day })
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        if (vm.CanRescheduleById(id, day.Date))
        {
            e.Effects = DragDropEffects.Move;
            vm.SetDragHover(ScheduleDragHoverZone.CalendarDay, day.Date);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            vm.ClearDragHover();
        }
        e.Handled = true;
    }

    private void OnCalendarDayDragLeave(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out _)) return;
        e.Handled = true;
    }

    private void OnCalendarDayDrop(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: ThreeWeekDayViewModel day })
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        if (vm.RescheduleToDate(id, day.Date))
        {
            RestartFeedbackTimer();
        }
        e.Handled = true;
    }

    private void OnPrevWeekNavDragOver(object sender, DragEventArgs e)
    {
        HandleWeekPagingNavDragOver(e, WeekNavHoverAction.PrevWeek);
    }

    private void OnNextWeekNavDragOver(object sender, DragEventArgs e)
    {
        HandleWeekPagingNavDragOver(e, WeekNavHoverAction.NextWeek);
    }

    private void HandleWeekPagingNavDragOver(DragEventArgs e, WeekNavHoverAction action)
    {
        if (!TryGetScheduleDragId(e, out _) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        vm.ClearDragHover();
        vm.IsHoveringPrevWeekNav = action == WeekNavHoverAction.PrevWeek;
        vm.IsHoveringNextWeekNav = action == WeekNavHoverAction.NextWeek;

        if (_pendingNavAction != action)
        {
            _pendingNavAction = action;
            _weekNavHoverTimer.Stop();
            _weekNavHoverTimer.Interval = TimeSpan.FromMilliseconds(420);
            _weekNavHoverTimer.Start();
        }

        e.Effects = DragDropEffects.Move;
        e.Handled = true;
    }

    private void OnTodayNavDragOver(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        vm.IsHoveringPrevWeekNav = false;
        vm.IsHoveringNextWeekNav = false;

        if (_pendingNavAction != WeekNavHoverAction.CurrentWeek)
        {
            _pendingNavAction = WeekNavHoverAction.CurrentWeek;
            _weekNavHoverTimer.Stop();
            _weekNavHoverTimer.Interval = TimeSpan.FromMilliseconds(420);
            _weekNavHoverTimer.Start();
        }

        if (vm.CanRescheduleById(id, today))
        {
            vm.SetDragHover(ScheduleDragHoverZone.TodayNavButton, today);
            e.Effects = DragDropEffects.Move;
        }
        else
        {
            vm.ClearDragHover();
            vm.IsHoveringTodayNav = true;
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void OnWeekNavDragLeave(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out _) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        e.Handled = true;
    }

    private void OnWeekNavDrop(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out _) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnTodayNavDrop(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (vm.RescheduleToDate(id, today, anchorCalendarToTarget: true))
        {
            RestartFeedbackTimer();
        }
        e.Handled = true;
    }

    private void OnWeekNavHoverTimerTick(object? sender, EventArgs e)
    {
        if (DataContext is not ScheduleViewModel vm || !vm.IsDraggingScheduleItem)
        {
            _weekNavHoverTimer.Stop();
            _pendingNavAction = WeekNavHoverAction.None;
            return;
        }

        switch (_pendingNavAction)
        {
            case WeekNavHoverAction.PrevWeek:
                vm.PreviousWeekCommand.Execute(null);
                _weekNavHoverTimer.Interval = TimeSpan.FromMilliseconds(650);
                break;
            case WeekNavHoverAction.NextWeek:
                vm.NextWeekCommand.Execute(null);
                _weekNavHoverTimer.Interval = TimeSpan.FromMilliseconds(650);
                break;
            case WeekNavHoverAction.CurrentWeek:
                vm.AnchorCalendarToCurrentWeek();
                _weekNavHoverTimer.Stop();
                break;
            default:
                _weekNavHoverTimer.Stop();
                break;
        }
    }

    private void StopWeekNavHoverTimer(ScheduleViewModel vm)
    {
        _weekNavHoverTimer.Stop();
        _pendingNavAction = WeekNavHoverAction.None;
        vm.IsHoveringPrevWeekNav = false;
        vm.IsHoveringNextWeekNav = false;
        vm.IsHoveringTodayNav = false;
    }

    private void OnScheduleGroupDragOver(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: ScheduleGroupViewModel group } ||
            !group.DropTargetDate.HasValue)
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        var targetDate = group.DropTargetDate.Value;
        if (vm.CanRescheduleById(id, targetDate))
        {
            e.Effects = DragDropEffects.Move;
            vm.SetDragHover(ScheduleDragHoverZone.ScheduleGroup, targetDate);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            vm.ClearDragHover();
        }
        e.Handled = true;
    }

    private void OnScheduleGroupDragLeave(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out _) || DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ScheduleGroupViewModel group })
        {
            group.IsDropTargetHighlighted = false;
        }
        vm.ClearDragHover();
        e.Handled = true;
    }

    private void OnScheduleGroupDrop(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: ScheduleGroupViewModel group } ||
            !group.DropTargetDate.HasValue)
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        if (vm.RescheduleToDate(id, group.DropTargetDate.Value))
        {
            RestartFeedbackTimer();
        }
        e.Handled = true;
    }

    private void OnQuickDropOptionDragOver(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: QuickDropOptionViewModel option })
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        if (vm.CanRescheduleById(id, option.TargetDate))
        {
            e.Effects = DragDropEffects.Move;
            vm.SetDragHover(ScheduleDragHoverZone.QuickDropOption, option.TargetDate);
        }
        else
        {
            e.Effects = DragDropEffects.None;
            vm.ClearDragHover();
        }
        e.Handled = true;
    }

    private void OnQuickDropOptionDragLeave(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out _)) return;
        if (sender is FrameworkElement { DataContext: QuickDropOptionViewModel option })
        {
            option.IsDropTargetHighlighted = false;
        }
        e.Handled = true;
    }

    private void OnQuickDropOptionDrop(object sender, DragEventArgs e)
    {
        if (!TryGetScheduleDragId(e, out var id) ||
            DataContext is not ScheduleViewModel vm ||
            sender is not FrameworkElement { DataContext: QuickDropOptionViewModel option })
        {
            return;
        }

        StopWeekNavHoverTimer(vm);
        vm.ClearDragHover();
        if (vm.RescheduleToDate(id, option.TargetDate))
        {
            RestartFeedbackTimer();
        }
        e.Handled = true;
    }

    private void OnRootGridDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ScheduleDragFormat))
        {
            return;
        }

        if (DataContext is ScheduleViewModel vm)
        {
            StopWeekNavHoverTimer(vm);
            vm.ClearDragHover();
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnRootGridDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(ScheduleDragFormat))
        {
            return;
        }

        if (DataContext is ScheduleViewModel vm)
        {
            StopWeekNavHoverTimer(vm);
            vm.ClearDragHover();
        }
        e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnRowContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ScheduleEntryViewModel entry } || entry.Done)
        {
            e.Handled = true;
        }
    }

    private void OnRowContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu ||
            menu.PlacementTarget is not FrameworkElement { DataContext: ScheduleEntryViewModel entry } ||
            DataContext is not ScheduleViewModel vm)
        {
            return;
        }

        menu.Items.Clear();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var baseDate = entry.Model.Date < today ? today : entry.Model.Date;
        var candidates = new (string Prefix, DateOnly Date)[]
        {
            ("续期至今天", today),
            ("续期至明天", today.AddDays(1)),
            ("延后 3 天", baseDate.AddDays(3)),
            ("延后 7 天", baseDate.AddDays(7))
        };

        var seen = new HashSet<DateOnly>();
        foreach (var (prefix, date) in candidates)
        {
            if (!seen.Add(date) || !vm.CanRescheduleById(entry.Id, date))
            {
                continue;
            }

            var targetDate = date;
            var item = new MenuItem
            {
                Header = $"{prefix} ({date.ToString("MM/dd", CultureInfo.InvariantCulture)})",
                Tag = (entry.Id, targetDate)
            };
            item.Click += OnQuickRenewMenuItemClick;
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.IsOpen = false;
            return;
        }

        OnAnyPopupOpened(sender, e);
    }

    private void OnQuickRenewMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: ValueTuple<string, DateOnly> payload } &&
            DataContext is ScheduleViewModel vm &&
            vm.RescheduleToDate(payload.Item1, payload.Item2))
        {
            RestartFeedbackTimer();
        }
    }

    private void RestartFeedbackTimer()
    {
        _feedbackHideTimer.Stop();
        _feedbackHideTimer.Start();
    }

    private static bool TryGetScheduleDragId(DragEventArgs e, out string id)
    {
        if (e.Data.GetDataPresent(ScheduleDragFormat) &&
            e.Data.GetData(ScheduleDragFormat) is string rawId &&
            !string.IsNullOrEmpty(rawId))
        {
            id = rawId;
            return true;
        }

        id = string.Empty;
        return false;
    }

    private void BeginDragPopupGuard()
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

    private void EndDragPopupGuard()
    {
        if (_activeGuardHost != null && _openPopupCount > 0)
        {
            _openPopupCount--;
            _activeGuardHost.EndPopupGuard();
            if (_openPopupCount == 0) _activeGuardHost = null;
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
