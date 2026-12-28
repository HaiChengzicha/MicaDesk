using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public enum ScheduleDragHoverZone
{
    None,
    CalendarDay,
    ScheduleGroup,
    QuickDropOption,
    TodayNavButton
}

public sealed partial class QuickDropOptionViewModel : ObservableObject
{
    public string Label { get; init; } = string.Empty;
    public string DateHint { get; init; } = string.Empty;
    public DateOnly TargetDate { get; init; }

    [ObservableProperty]
    private bool _isDropTargetHighlighted;
}

public sealed partial class ThreeWeekDayViewModel : ObservableObject
{
    public DateOnly Date { get; init; }
    public string DisplayText { get; init; } = string.Empty;
    public bool IsMonthLabel { get; init; }
    public bool IsToday { get; init; }
    public bool IsPast { get; init; }
    public bool IsSelected { get; init; }
    public bool HasPendingDdl { get; init; }
    public bool HasPendingNormal { get; init; }
    public string TooltipText { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isValidDropTarget;

    [ObservableProperty]
    private bool _isDropTargetHighlighted;
}

public sealed partial class PickerDayViewModel : ObservableObject
{
    public DateOnly Date { get; init; }
    public string DayText { get; init; } = string.Empty;
    public bool IsCurrentMonth { get; init; }
    public bool IsToday { get; init; }
    public bool IsSelected { get; init; }
    public bool HasPendingEvent { get; init; }
}

public sealed partial class ScheduleSubTaskViewModel : ObservableObject
{
    private readonly Action<ScheduleSubTaskViewModel> _onToggleDone;
    private readonly Action<ScheduleSubTaskViewModel> _onDelete;

    public ScheduleSubTask Model { get; }
    public string Id => Model.Id;
    public string Title => Model.Title;

    [ObservableProperty]
    private bool _done;

    public ScheduleSubTaskViewModel(
        ScheduleSubTask model,
        Action<ScheduleSubTaskViewModel> onToggleDone,
        Action<ScheduleSubTaskViewModel> onDelete)
    {
        Model = model;
        _done = model.Done;
        _onToggleDone = onToggleDone;
        _onDelete = onDelete;
    }

    partial void OnDoneChanged(bool value)
    {
        if (Model.Done != value)
        {
            Model.Done = value;
            _onToggleDone(this);
        }
    }

    [RelayCommand]
    private void Delete()
    {
        _onDelete(this);
    }
}

public sealed partial class ScheduleEntryViewModel : ObservableObject
{
    private readonly Action<ScheduleEntryViewModel> _onToggleDone;
    private readonly Action<ScheduleEntryViewModel> _onToggleDdl;
    private readonly Action<ScheduleEntryViewModel> _onDelete;
    private readonly Action<ScheduleEntryViewModel> _onSubTasksChanged;
    private readonly Action<string, bool> _onExpandedChanged;

    public ScheduleItem Model { get; }

    public string Id => Model.Id;
    public string Title => Model.Title;
    public bool IsDdl => Model.IsDdl;
    public bool IsPendingDdl => Model.IsDdl && !Done;
    public bool CanDragReschedule => !Done;
    public string ToggleDdlTooltip => Model.IsDdl ? "取消 DDL 标记" : "设为重要 DDL";
    public bool IsOverduePastDay => !Done && Model.Date < DateOnly.FromDateTime(DateTime.Today);
    public bool IsOverduePending { get; }
    public string CountdownText { get; }
    public string TooltipText { get; }

    public ObservableCollection<ScheduleSubTaskViewModel> SubTasks { get; } = [];

    public bool HasSubTasks => SubTasks.Count > 0;
    public string SubTaskProgressText => $"{SubTasks.Count(s => s.Done)}/{SubTasks.Count}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPendingDdl))]
    [NotifyPropertyChangedFor(nameof(CanDragReschedule))]
    [NotifyPropertyChangedFor(nameof(IsOverduePastDay))]
    private bool _done;

    [ObservableProperty]
    private bool _isDragging;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private string _newSubTaskTitle = string.Empty;

    public ScheduleEntryViewModel(
        ScheduleItem model,
        DateTime now,
        bool isExpanded,
        Action<ScheduleEntryViewModel> onToggleDone,
        Action<ScheduleEntryViewModel> onToggleDdl,
        Action<ScheduleEntryViewModel> onDelete,
        Action<ScheduleEntryViewModel> onSubTasksChanged,
        Action<string, bool> onExpandedChanged)
    {
        Model = model;
        _done = model.Done;
        _isExpanded = isExpanded;
        _onToggleDone = onToggleDone;
        _onToggleDdl = onToggleDdl;
        _onDelete = onDelete;
        _onSubTasksChanged = onSubTasksChanged;
        _onExpandedChanged = onExpandedChanged;

        Model.SubTasks ??= [];
        foreach (var sub in Model.SubTasks)
        {
            SubTasks.Add(new ScheduleSubTaskViewModel(sub, OnSubTaskToggleDone, OnSubTaskDelete));
        }

        (CountdownText, IsOverduePending) = FormatCountdown(model, now);
        TooltipText = BuildTooltip(model, IsOverduePending);
    }

    partial void OnDoneChanged(bool value)
    {
        if (Model.Done != value)
        {
            Model.Done = value;
            _onToggleDone(this);
        }
    }

    partial void OnIsExpandedChanged(bool value)
    {
        _onExpandedChanged(Id, value);
    }

    [RelayCommand]
    private void ToggleExpand()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    private void AddSubTask()
    {
        var title = NewSubTaskTitle?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var sub = new ScheduleSubTask
        {
            Title = title,
            Done = false,
            CreatedAt = DateTime.Now
        };

        Model.SubTasks.Add(sub);
        SubTasks.Add(new ScheduleSubTaskViewModel(sub, OnSubTaskToggleDone, OnSubTaskDelete));
        NewSubTaskTitle = string.Empty;

        NotifySubTaskSummaryChanged();
        _onSubTasksChanged(this);
    }

    private void OnSubTaskToggleDone(ScheduleSubTaskViewModel subVm)
    {
        NotifySubTaskSummaryChanged();
        _onSubTasksChanged(this);
    }

    private void OnSubTaskDelete(ScheduleSubTaskViewModel subVm)
    {
        Model.SubTasks.RemoveAll(x => x.Id == subVm.Id);
        SubTasks.Remove(subVm);
        NotifySubTaskSummaryChanged();
        _onSubTasksChanged(this);
    }

    private void NotifySubTaskSummaryChanged()
    {
        OnPropertyChanged(nameof(HasSubTasks));
        OnPropertyChanged(nameof(SubTaskProgressText));
    }

    [RelayCommand]
    private void ToggleDdl()
    {
        _onToggleDdl(this);
    }

    [RelayCommand]
    private void Delete()
    {
        _onDelete(this);
    }

    private static (string Text, bool IsOverdue) FormatCountdown(ScheduleItem item, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        int dayDiff = item.Date.DayNumber - today.DayNumber;

        if (dayDiff == 0)
        {
            if (item.Time.HasValue)
            {
                var target = item.Date.ToDateTime(item.Time.Value);
                if (!item.Done && target < now)
                {
                    var elapsed = now - target;
                    if (elapsed.TotalHours >= 1)
                    {
                        return ($"已过 {(int)elapsed.TotalHours} 时", true);
                    }
                    return ($"已过 {Math.Max(1, (int)elapsed.TotalMinutes)} 分", true);
                }

                return ($"今天 {item.Time.Value:HH:mm}", false);
            }

            return ("今天", false);
        }

        if (dayDiff == 1)
        {
            return item.Time.HasValue
                ? ($"明天 {item.Time.Value:HH:mm}", false)
                : ("明天", false);
        }

        if (dayDiff > 1)
        {
            return ($"剩 {dayDiff} 天", false);
        }

        int overdueDays = -dayDiff;
        return ($"已过 {overdueDays} 天", !item.Done);
    }

    private static string BuildTooltip(ScheduleItem item, bool isOverduePending)
    {
        string datePart = item.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string timePart = item.Time.HasValue ? $" {item.Time.Value:HH:mm}" : " 全天";
        string tagPart = item.IsDdl ? " · 重要 DDL" : string.Empty;
        string hint = isOverduePending
            ? "\n拖拽至上方日历或下方快捷区可续期"
            : (!item.Done ? "\n拖拽至上方日历可调整日期" : string.Empty);
        return $"{item.Title}\n{datePart}{timePart}{tagPart}{hint}";
    }
}

public sealed partial class ScheduleGroupViewModel : ObservableObject
{
    public string Header { get; init; } = string.Empty;
    public bool ShowHeader { get; init; } = true;
    public bool IsTodayGroup { get; init; }
    public DateOnly? DropTargetDate { get; init; }
    public bool CanAcceptDrop => DropTargetDate.HasValue;
    public ObservableCollection<ScheduleEntryViewModel> Items { get; } = [];

    [ObservableProperty]
    private bool _isDropTargetHighlighted;
}

public partial class ScheduleViewModel : ObservableObject
{
    private readonly ScheduleStorageService _storageService;
    private readonly List<ScheduleItem> _allItems;
    private readonly HashSet<string> _expandedItemIds = [];

    private DateOnly _today;
    private DateOnly _anchorMonday;
    private DateOnly _pickerDisplayMonth;
    private string? _draggingItemId;
    private ScheduleDragHoverZone _dragHoverZone = ScheduleDragHoverZone.None;
    private DateOnly? _dragHoverDate;

    public static readonly string[] WeekdayHeaders = ["一", "二", "三", "四", "五", "六", "日"];

    public event Action? SchedulesMutated;

    public ObservableCollection<ThreeWeekDayViewModel> ThreeWeekDays { get; } = [];
    public ObservableCollection<PickerDayViewModel> PickerDays { get; } = [];
    public ObservableCollection<ScheduleGroupViewModel> ScheduleGroups { get; } = [];
    public ObservableCollection<QuickDropOptionViewModel> QuickDropOptions { get; } = [];

    [ObservableProperty]
    private string _headerRangeTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CalendarBadgeText))]
    private string _rangeBadgeText = "未来三周";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDateFiltered))]
    [NotifyPropertyChangedFor(nameof(FilterBannerText))]
    private DateOnly? _selectedFilterDate;

    [ObservableProperty]
    private string _draftTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftDateDisplayText))]
    private DateOnly _draftDate;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftTimeDisplayText))]
    [NotifyPropertyChangedFor(nameof(HasDraftTime))]
    private TimeOnly? _draftTime;

    [ObservableProperty]
    private string _draftTimeInput = string.Empty;

    [ObservableProperty]
    private bool _draftIsDdl;

    [ObservableProperty]
    private bool _isDatePickerOpen;

    [ObservableProperty]
    private bool _isTimePickerOpen;

    [ObservableProperty]
    private string _pickerMonthTitle = string.Empty;

    [ObservableProperty]
    private bool _isEmptyList;

    [ObservableProperty]
    private string _emptyStateText = "未来三周暂无日程，在上方输入后按回车添加";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CalendarBadgeText))]
    private bool _isDraggingScheduleItem;

    [ObservableProperty]
    private string _draggingItemTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CalendarBadgeText))]
    [NotifyPropertyChangedFor(nameof(HasDragHoverTarget))]
    private string _dragHoverTargetLabel = string.Empty;

    [ObservableProperty]
    private bool _isHoveringPrevWeekNav;

    [ObservableProperty]
    private bool _isHoveringNextWeekNav;

    [ObservableProperty]
    private bool _isHoveringTodayNav;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRescheduleFeedback))]
    private string _rescheduleFeedbackText = string.Empty;

    public bool HasDragHoverTarget => !string.IsNullOrEmpty(DragHoverTargetLabel);

    public bool HasRescheduleFeedback => !string.IsNullOrEmpty(RescheduleFeedbackText);

    public string CalendarBadgeText => IsDraggingScheduleItem
        ? (_dragHoverDate.HasValue ? $"→{_dragHoverDate.Value:MM/dd}" : "拖至日期")
        : RangeBadgeText;

    public bool IsDateFiltered => SelectedFilterDate.HasValue;

    public string FilterBannerText => SelectedFilterDate.HasValue
        ? $"已筛选：{SelectedFilterDate.Value:yyyy-MM-dd}"
        : string.Empty;

    public bool HasDraftTime => DraftTime.HasValue;

    public string DraftDateDisplayText => FormatCompactDateLabel(DraftDate, _today);

    public string DraftTimeDisplayText => DraftTime.HasValue
        ? DraftTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
        : "全天";

    public ScheduleViewModel(ScheduleStorageService storageService)
    {
        _storageService = storageService;
        _allItems = _storageService.LoadAll();

        _today = DateOnly.FromDateTime(DateTime.Today);
        _anchorMonday = GetMondayOfWeek(_today);
        _draftDate = _today;
        _pickerDisplayMonth = new DateOnly(_today.Year, _today.Month, 1);

        RebuildAll();
    }

    partial void OnIsDatePickerOpenChanged(bool value)
    {
        if (value)
        {
            IsTimePickerOpen = false;
            _pickerDisplayMonth = new DateOnly(DraftDate.Year, DraftDate.Month, 1);
            RebuildPickerMonthGrid();
        }
    }

    partial void OnIsTimePickerOpenChanged(bool value)
    {
        if (value)
        {
            IsDatePickerOpen = false;
            DraftTimeInput = DraftTime?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty;
        }
    }

    partial void OnDraftDateChanged(DateOnly value)
    {
        if (IsDatePickerOpen)
        {
            RebuildPickerMonthGrid();
        }
    }

    [RelayCommand]
    private void PreviousWeek()
    {
        _anchorMonday = _anchorMonday.AddDays(-7);
        RebuildThreeWeekGrid();
    }

    [RelayCommand]
    private void NextWeek()
    {
        _anchorMonday = _anchorMonday.AddDays(7);
        RebuildThreeWeekGrid();
    }

    [RelayCommand]
    private void GoToday()
    {
        _today = DateOnly.FromDateTime(DateTime.Today);
        _anchorMonday = GetMondayOfWeek(_today);
        SelectedFilterDate = null;
        DraftDate = _today;
        RebuildAll();
    }

    [RelayCommand]
    private void SelectCalendarDay(ThreeWeekDayViewModel? day)
    {
        if (day == null)
        {
            return;
        }

        if (SelectedFilterDate == day.Date)
        {
            // Clicking the same day toggles filter off and resets draft date to today
            SelectedFilterDate = null;
            DraftDate = _today;
        }
        else
        {
            SelectedFilterDate = day.Date;
            DraftDate = day.Date;
        }

        RebuildAll();
    }

    [RelayCommand]
    private void ClearDateFilter()
    {
        SelectedFilterDate = null;
        DraftDate = _today;
        RebuildAll();
    }

    [RelayCommand]
    private void ToggleDatePicker()
    {
        IsDatePickerOpen = !IsDatePickerOpen;
    }

    [RelayCommand]
    private void PickerPrevMonth()
    {
        _pickerDisplayMonth = _pickerDisplayMonth.AddMonths(-1);
        RebuildPickerMonthGrid();
    }

    [RelayCommand]
    private void PickerNextMonth()
    {
        _pickerDisplayMonth = _pickerDisplayMonth.AddMonths(1);
        RebuildPickerMonthGrid();
    }

    [RelayCommand]
    private void PickerSelectToday()
    {
        _today = DateOnly.FromDateTime(DateTime.Today);
        DraftDate = _today;
        IsDatePickerOpen = false;
    }

    [RelayCommand]
    private void PickDraftDate(PickerDayViewModel? day)
    {
        if (day == null)
        {
            return;
        }

        DraftDate = day.Date;
        IsDatePickerOpen = false;
    }

    [RelayCommand]
    private void ToggleTimePicker()
    {
        IsTimePickerOpen = !IsTimePickerOpen;
    }

    [RelayCommand]
    private void ApplyCustomTimeInput()
    {
        if (string.IsNullOrWhiteSpace(DraftTimeInput))
        {
            DraftTime = null;
            IsTimePickerOpen = false;
            return;
        }

        if (TryParseFlexibleTime(DraftTimeInput, out var parsed))
        {
            DraftTime = parsed;
            DraftTimeInput = parsed.ToString("HH:mm", CultureInfo.InvariantCulture);
            IsTimePickerOpen = false;
        }
    }

    [RelayCommand]
    private void ClearDraftTime()
    {
        DraftTime = null;
        DraftTimeInput = string.Empty;
        IsTimePickerOpen = false;
    }

    [RelayCommand]
    private void ToggleDraftDdl()
    {
        DraftIsDdl = !DraftIsDdl;
    }

    [RelayCommand]
    private void AddSchedule()
    {
        var title = DraftTitle?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        var item = new ScheduleItem
        {
            Title = title,
            Date = DraftDate,
            Time = DraftTime,
            IsDdl = DraftIsDdl,
            Done = false,
            CreatedAt = DateTime.Now
        };

        _allItems.Add(item);
        _storageService.SaveAll(_allItems);

        DraftTitle = string.Empty;
        DraftIsDdl = false;
        IsDatePickerOpen = false;
        IsTimePickerOpen = false;

        // If the user is filtering another day but explicitly picked a different date in the calendar popup,
        // clear the filter so the newly created item is immediately visible.
        if (SelectedFilterDate.HasValue && SelectedFilterDate.Value != item.Date)
        {
            SelectedFilterDate = null;
        }

        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    public void ClosePopups()
    {
        IsDatePickerOpen = false;
        IsTimePickerOpen = false;
    }

    public void RefreshTimeSensitiveViews()
    {
        var currentToday = DateOnly.FromDateTime(DateTime.Today);
        if (currentToday != _today)
        {
            bool wasAnchoredOnCurrentWeek = _anchorMonday == GetMondayOfWeek(_today);
            bool draftWasToday = DraftDate == _today;

            _today = currentToday;
            if (wasAnchoredOnCurrentWeek)
            {
                _anchorMonday = GetMondayOfWeek(_today);
            }
            if (draftWasToday)
            {
                DraftDate = _today;
            }
            OnPropertyChanged(nameof(DraftDateDisplayText));
            RebuildAll();
            return;
        }

        // Refresh same-day timed items so overdue badges and elapsed minutes stay accurate
        if (_allItems.Any(x => !x.Done && x.Date == _today && x.Time.HasValue))
        {
            RebuildScheduleGroups();
        }
    }

    // Hooked by Stage 3 ReminderService
    public IReadOnlyList<ScheduleItem> GetAllItemsSnapshot() => _allItems.ToList();

    public void SaveExternalChanges()
    {
        _storageService.SaveAll(_allItems);
    }

    public void AddScheduleExternal(string title, DateOnly date, TimeOnly? time, bool isDdl)
    {
        var trimmed = title?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return;
        }

        var item = new ScheduleItem
        {
            Title = trimmed,
            Date = date,
            Time = time,
            IsDdl = isDdl,
            Done = false,
            CreatedAt = DateTime.Now
        };

        _allItems.Add(item);
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    public bool ToggleCompletedById(string id)
    {
        var target = _allItems.FirstOrDefault(x => x.Id == id);
        if (target == null)
        {
            return false;
        }

        target.Done = !target.Done;
        if (target.Done)
        {
            target.SnoozeUntil = null;
        }
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
        return true;
    }

    public bool DeleteById(string id)
    {
        _expandedItemIds.Remove(id);
        int removed = _allItems.RemoveAll(x => x.Id == id);
        if (removed == 0)
        {
            return false;
        }

        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
        return true;
    }

    public int ClearCompletedItems()
    {
        int removed = _allItems.RemoveAll(x => x.Done);
        if (removed == 0) return 0;
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
        return removed;
    }

    public void ReloadFromStorage()
    {
        _allItems.Clear();
        _allItems.AddRange(_storageService.LoadAll());
        _expandedItemIds.Clear();
        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    public bool MarkCompletedById(string id)
    {
        var target = _allItems.FirstOrDefault(x => x.Id == id);
        if (target == null)
        {
            return false;
        }

        target.Done = true;
        target.SnoozeUntil = null;
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
        return true;
    }

    public bool SnoozeById(string id, TimeSpan duration)
    {
        var target = _allItems.FirstOrDefault(x => x.Id == id);
        if (target == null)
        {
            return false;
        }

        target.SnoozeUntil = DateTime.Now.Add(duration);
        _storageService.SaveAll(_allItems);
        SchedulesMutated?.Invoke();
        return true;
    }

    public bool CanRescheduleItemToDate(ScheduleItem item, DateOnly targetDate, DateTime now)
    {
        if (item.Done)
        {
            return false;
        }

        var today = DateOnly.FromDateTime(now);
        if (targetDate < today || targetDate == item.Date)
        {
            return false;
        }

        return true;
    }

    public bool CanRescheduleById(string id, DateOnly targetDate)
    {
        var item = _allItems.FirstOrDefault(x => x.Id == id);
        return item != null && CanRescheduleItemToDate(item, targetDate, DateTime.Now);
    }

    public bool BeginDragReschedule(ScheduleEntryViewModel entry)
    {
        if (entry.Done)
        {
            return false;
        }

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        _today = today;
        _draggingItemId = entry.Id;
        DraggingItemTitle = entry.Title;
        entry.IsDragging = true;
        IsDraggingScheduleItem = true;
        ClearDragHover();

        var tomorrow = today.AddDays(1);
        var baseDate = entry.Model.Date < today ? today : entry.Model.Date;
        var candidates = new List<(string Label, DateOnly Date)>
        {
            ("今天", today),
            ("明天", tomorrow)
        };
        if (entry.Model.Date == today)
        {
            candidates.Add(("后天", today.AddDays(2)));
        }
        candidates.Add(("+3天", baseDate.AddDays(3)));
        candidates.Add(("+7天", baseDate.AddDays(7)));

        QuickDropOptions.Clear();
        var seenDates = new HashSet<DateOnly>();
        foreach (var (label, date) in candidates)
        {
            if (QuickDropOptions.Count >= 4)
            {
                break;
            }
            if (!seenDates.Add(date) || !CanRescheduleItemToDate(entry.Model, date, now))
            {
                continue;
            }

            QuickDropOptions.Add(new QuickDropOptionViewModel
            {
                Label = label,
                DateHint = date.ToString("MM/dd", CultureInfo.InvariantCulture),
                TargetDate = date
            });
        }

        RefreshCalendarDropTargetStates(now);
        return true;
    }

    public void EndDragReschedule(ScheduleEntryViewModel? entry)
    {
        if (entry != null)
        {
            entry.IsDragging = false;
        }

        _draggingItemId = null;
        DraggingItemTitle = string.Empty;
        IsDraggingScheduleItem = false;
        ClearDragHover();
        IsHoveringPrevWeekNav = false;
        IsHoveringNextWeekNav = false;
        IsHoveringTodayNav = false;
        QuickDropOptions.Clear();

        foreach (var day in ThreeWeekDays)
        {
            day.IsValidDropTarget = false;
            day.IsDropTargetHighlighted = false;
        }

        foreach (var group in ScheduleGroups)
        {
            group.IsDropTargetHighlighted = false;
        }
    }

    public void SetDragHover(ScheduleDragHoverZone zone, DateOnly? targetDate)
    {
        _dragHoverZone = zone;
        _dragHoverDate = targetDate;
        DragHoverTargetLabel = targetDate.HasValue ? FormatHoverTargetLabel(targetDate.Value, _today) : string.Empty;
        OnPropertyChanged(nameof(CalendarBadgeText));

        foreach (var day in ThreeWeekDays)
        {
            day.IsDropTargetHighlighted = zone == ScheduleDragHoverZone.CalendarDay &&
                                          targetDate.HasValue &&
                                          day.Date == targetDate.Value &&
                                          day.IsValidDropTarget;
        }

        foreach (var group in ScheduleGroups)
        {
            group.IsDropTargetHighlighted = zone == ScheduleDragHoverZone.ScheduleGroup &&
                                            targetDate.HasValue &&
                                            group.DropTargetDate == targetDate.Value;
        }

        foreach (var option in QuickDropOptions)
        {
            option.IsDropTargetHighlighted = zone == ScheduleDragHoverZone.QuickDropOption &&
                                             targetDate.HasValue &&
                                             option.TargetDate == targetDate.Value;
        }

        IsHoveringTodayNav = zone == ScheduleDragHoverZone.TodayNavButton;
    }

    public void ClearDragHover() => SetDragHover(ScheduleDragHoverZone.None, null);

    public void ClearRescheduleFeedback() => RescheduleFeedbackText = string.Empty;

    public void AnchorCalendarToCurrentWeek()
    {
        _today = DateOnly.FromDateTime(DateTime.Today);
        var currentWeekMonday = GetMondayOfWeek(_today);
        if (_anchorMonday != currentWeekMonday)
        {
            _anchorMonday = currentWeekMonday;
            RebuildThreeWeekGrid();
        }
    }

    public bool RescheduleToDate(string id, DateOnly targetDate, bool anchorCalendarToTarget = false)
    {
        var target = _allItems.FirstOrDefault(x => x.Id == id);
        if (target == null)
        {
            return false;
        }

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        _today = today;
        if (!CanRescheduleItemToDate(target, targetDate, now))
        {
            return false;
        }

        var oldDate = target.Date;
        bool wasOverdue = IsItemOverdue(target, now);

        target.Date = targetDate;
        target.SnoozeUntil = null;
        target.NotifiedOneDay = false;
        target.NotifiedOneHour = false;

        _storageService.SaveAll(_allItems);

        if (SelectedFilterDate.HasValue && SelectedFilterDate.Value == oldDate &&
            !_allItems.Any(x => x.Date == oldDate))
        {
            SelectedFilterDate = targetDate;
            DraftDate = targetDate;
        }

        if (anchorCalendarToTarget ||
            (SelectedFilterDate == targetDate &&
             (targetDate < _anchorMonday || targetDate > _anchorMonday.AddDays(20))))
        {
            _anchorMonday = GetMondayOfWeek(targetDate);
        }

        string targetLabel = FormatHoverTargetLabel(targetDate, _today);
        RescheduleFeedbackText = wasOverdue
            ? $"已续期至 {targetLabel}"
            : $"已改期至 {targetLabel}";

        RebuildAll();
        SchedulesMutated?.Invoke();
        return true;
    }

    public bool RescheduleToToday(string id) =>
        RescheduleToDate(id, DateOnly.FromDateTime(DateTime.Today), anchorCalendarToTarget: true);

    private void RefreshCalendarDropTargetStates(DateTime now)
    {
        var draggingItem = !string.IsNullOrEmpty(_draggingItemId)
            ? _allItems.FirstOrDefault(x => x.Id == _draggingItemId)
            : null;

        foreach (var day in ThreeWeekDays)
        {
            bool valid = draggingItem != null && CanRescheduleItemToDate(draggingItem, day.Date, now);
            day.IsValidDropTarget = valid;
            day.IsDropTargetHighlighted = valid &&
                                          _dragHoverZone == ScheduleDragHoverZone.CalendarDay &&
                                          _dragHoverDate == day.Date;
        }
    }

    private void OnEntryToggleDone(ScheduleEntryViewModel entry)
    {
        if (entry.Done)
        {
            entry.Model.SnoozeUntil = null;
        }
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    private void OnEntryToggleDdl(ScheduleEntryViewModel entry)
    {
        entry.Model.IsDdl = !entry.Model.IsDdl;
        if (entry.Model.IsDdl)
        {
            entry.Model.NotifiedOneDay = false;
            entry.Model.NotifiedOneHour = false;
        }
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    private void OnEntryDelete(ScheduleEntryViewModel entry)
    {
        _expandedItemIds.Remove(entry.Id);
        _allItems.RemoveAll(x => x.Id == entry.Id);
        _storageService.SaveAll(_allItems);
        RebuildAll();
        SchedulesMutated?.Invoke();
    }

    private void OnEntrySubTasksChanged(ScheduleEntryViewModel entry)
    {
        _storageService.SaveAll(_allItems);
    }

    private void OnEntryExpandedChanged(string itemId, bool isExpanded)
    {
        if (isExpanded)
        {
            _expandedItemIds.Add(itemId);
        }
        else
        {
            _expandedItemIds.Remove(itemId);
        }
    }

    private void RebuildAll()
    {
        RebuildThreeWeekGrid();
        RebuildScheduleGroups();
        if (IsDatePickerOpen)
        {
            RebuildPickerMonthGrid();
        }
    }

    private void RebuildThreeWeekGrid()
    {
        var start = _anchorMonday;
        var end = _anchorMonday.AddDays(20);
        var currentWeekMonday = GetMondayOfWeek(_today);

        HeaderRangeTitle = FormatRangeTitle(start, end, _today.Year);
        int weekDelta = (_anchorMonday.DayNumber - currentWeekMonday.DayNumber) / 7;
        RangeBadgeText = weekDelta switch
        {
            0 => "未来三周",
            > 0 => $"+{weekDelta}周起",
            < 0 => $"{weekDelta}周起"
        };

        var pendingByDate = _allItems
            .Where(x => !x.Done && x.Date >= start && x.Date <= end)
            .GroupBy(x => x.Date)
            .ToDictionary(
                g => g.Key,
                g => (
                    HasDdl: g.Any(x => x.IsDdl),
                    HasNormal: g.Any(x => !x.IsDdl),
                    Count: g.Count()
                ));

        var now = DateTime.Now;
        var draggingItem = IsDraggingScheduleItem && !string.IsNullOrEmpty(_draggingItemId)
            ? _allItems.FirstOrDefault(x => x.Id == _draggingItemId)
            : null;

        ThreeWeekDays.Clear();
        for (int i = 0; i < 21; i++)
        {
            var date = start.AddDays(i);
            bool isMonthLabel = i > 0 && date.Day == 1;
            pendingByDate.TryGetValue(date, out var info);

            string weekday = WeekdayHeaders[((int)date.DayOfWeek + 6) % 7];
            string countSuffix = info.Count > 0 ? $" · {info.Count} 项待办" : string.Empty;
            bool isValidDrop = draggingItem != null && CanRescheduleItemToDate(draggingItem, date, now);

            ThreeWeekDays.Add(new ThreeWeekDayViewModel
            {
                Date = date,
                DisplayText = isMonthLabel ? $"{date.Month}月" : date.Day.ToString(CultureInfo.InvariantCulture),
                IsMonthLabel = isMonthLabel,
                IsToday = date == _today,
                IsPast = date < _today,
                IsSelected = SelectedFilterDate == date,
                HasPendingDdl = info.HasDdl,
                HasPendingNormal = info.HasNormal,
                TooltipText = $"{date:yyyy年MM月dd日} 周{weekday}{countSuffix}",
                IsValidDropTarget = isValidDrop,
                IsDropTargetHighlighted = isValidDrop &&
                                          _dragHoverZone == ScheduleDragHoverZone.CalendarDay &&
                                          _dragHoverDate == date
            });
        }
    }

    private void RebuildPickerMonthGrid()
    {
        PickerMonthTitle = $"{_pickerDisplayMonth.Year}年{_pickerDisplayMonth.Month}月";

        var firstOfMonth = _pickerDisplayMonth;
        int offset = ((int)firstOfMonth.DayOfWeek + 6) % 7; // Monday = 0
        var gridStart = firstOfMonth.AddDays(-offset);
        var gridEnd = gridStart.AddDays(41);

        var pendingDates = _allItems
            .Where(x => !x.Done && x.Date >= gridStart && x.Date <= gridEnd)
            .Select(x => x.Date)
            .ToHashSet();

        PickerDays.Clear();
        for (int i = 0; i < 42; i++)
        {
            var date = gridStart.AddDays(i);
            PickerDays.Add(new PickerDayViewModel
            {
                Date = date,
                DayText = date.Day.ToString(CultureInfo.InvariantCulture),
                IsCurrentMonth = date.Month == _pickerDisplayMonth.Month,
                IsToday = date == _today,
                IsSelected = date == DraftDate,
                HasPendingEvent = pendingDates.Contains(date)
            });
        }
    }

    private void RebuildScheduleGroups()
    {
        var now = DateTime.Now;
        var today = _today;
        var tomorrow = today.AddDays(1);
        var threeWeekEnd = GetMondayOfWeek(today).AddDays(20);

        ScheduleGroups.Clear();

        if (SelectedFilterDate.HasValue)
        {
            var targetDate = SelectedFilterDate.Value;
            var filtered = SortItems(_allItems.Where(x => x.Date == targetDate));
            if (filtered.Count > 0)
            {
                var group = new ScheduleGroupViewModel { Header = string.Empty, ShowHeader = false };
                foreach (var item in filtered)
                {
                    group.Items.Add(new ScheduleEntryViewModel(
                        item,
                        now,
                        _expandedItemIds.Contains(item.Id),
                        OnEntryToggleDone,
                        OnEntryToggleDdl,
                        OnEntryDelete,
                        OnEntrySubTasksChanged,
                        OnEntryExpandedChanged));
                }
                ScheduleGroups.Add(group);
            }

            IsEmptyList = filtered.Count == 0;
            EmptyStateText = $"{targetDate:yyyy-MM-dd} 暂无日程，可直接在上方输入添加";
            return;
        }

        // Default grouped stream: 已逾期 (pending only) / 今天 / 明天 / 未来三周 / 更晚
        AddGroupIfNonEmpty("已逾期", _allItems.Where(x => x.Date < today && !x.Done), now);
        AddGroupIfNonEmpty("今天", _allItems.Where(x => x.Date == today), now);
        AddGroupIfNonEmpty("明天", _allItems.Where(x => x.Date == tomorrow), now);
        AddGroupIfNonEmpty("未来三周", _allItems.Where(x => x.Date > tomorrow && x.Date <= threeWeekEnd), now);
        AddGroupIfNonEmpty("更晚", _allItems.Where(x => x.Date > threeWeekEnd), now);

        IsEmptyList = ScheduleGroups.Count == 0;
        EmptyStateText = "未来三周暂无日程，在上方输入后按回车添加";
    }

    private void AddGroupIfNonEmpty(string header, IEnumerable<ScheduleItem> source, DateTime now)
    {
        var sorted = SortItems(source);
        if (sorted.Count == 0)
        {
            return;
        }

        DateOnly? dropTargetDate = header switch
        {
            "今天" => _today,
            "明天" => _today.AddDays(1),
            _ => null
        };

        var group = new ScheduleGroupViewModel
        {
            Header = header,
            ShowHeader = true,
            IsTodayGroup = string.Equals(header, "今天", StringComparison.Ordinal),
            DropTargetDate = dropTargetDate
        };

        foreach (var item in sorted)
        {
            group.Items.Add(new ScheduleEntryViewModel(
                item,
                now,
                _expandedItemIds.Contains(item.Id),
                OnEntryToggleDone,
                OnEntryToggleDdl,
                OnEntryDelete,
                OnEntrySubTasksChanged,
                OnEntryExpandedChanged));
        }

        ScheduleGroups.Add(group);
    }

    private static List<ScheduleItem> SortItems(IEnumerable<ScheduleItem> items)
    {
        return items
            .OrderBy(x => x.Done)
            .ThenBy(x => x.Date)
            .ThenBy(x => x.Time.HasValue ? 0 : 1)
            .ThenBy(x => x.Time ?? TimeOnly.MaxValue)
            .ThenBy(x => x.CreatedAt)
            .ToList();
    }

    private static DateOnly GetMondayOfWeek(DateOnly date)
    {
        int diff = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-diff);
    }

    private static string FormatRangeTitle(DateOnly start, DateOnly end, int currentYear)
    {
        if (start.Year == end.Year && start.Month == end.Month)
        {
            return $"{start.Year}年{start.Month}月";
        }

        if (start.Year == end.Year)
        {
            return start.Year == currentYear
                ? $"{start.Month}月 — {end.Month}月"
                : $"{start.Year}年{start.Month}月 — {end.Month}月";
        }

        return $"{start.Year}年{start.Month}月 — {end.Year}年{end.Month}月";
    }

    private static bool IsItemOverdue(ScheduleItem item, DateTime now)
    {
        if (item.Done)
        {
            return false;
        }

        var today = DateOnly.FromDateTime(now);
        if (item.Date < today)
        {
            return true;
        }

        return item.Date == today && item.Time.HasValue && item.Date.ToDateTime(item.Time.Value) < now;
    }

    private static string FormatHoverTargetLabel(DateOnly date, DateOnly today)
    {
        int diff = date.DayNumber - today.DayNumber;
        string md = date.ToString("MM/dd", CultureInfo.InvariantCulture);
        if (diff == 0) return $"今天 {md}";
        if (diff == 1) return $"明天 {md}";
        if (diff == 2) return $"后天 {md}";
        string weekday = WeekdayHeaders[((int)date.DayOfWeek + 6) % 7];
        return $"{md} 周{weekday}";
    }

    private static string FormatCompactDateLabel(DateOnly date, DateOnly today)
    {
        int diff = date.DayNumber - today.DayNumber;
        return diff switch
        {
            0 => "今天",
            1 => "明天",
            2 => "后天",
            _ => date.Year == today.Year
                ? date.ToString("MM/dd", CultureInfo.InvariantCulture)
                : date.ToString("yy/MM/dd", CultureInfo.InvariantCulture)
        };
    }

    private static bool TryParseFlexibleTime(string? input, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim().Replace('：', ':');

        if (TimeOnly.TryParseExact(trimmed, ["H:mm", "HH:mm", "H:m", "HH:m"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
        {
            return true;
        }

        // Allow 4-digit shorthand like "2130" or 3-digit "930"
        if (trimmed.All(char.IsDigit) && trimmed.Length is 3 or 4)
        {
            int split = trimmed.Length - 2;
            if (int.TryParse(trimmed[..split], out int h) &&
                int.TryParse(trimmed[split..], out int m) &&
                h is >= 0 and <= 23 &&
                m is >= 0 and <= 59)
            {
                time = new TimeOnly(h, m);
                return true;
            }
        }

        return false;
    }
}
