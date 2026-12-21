using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed partial class CountdownCardViewModel : ObservableObject
{
    private readonly Action<CountdownCardViewModel> _onPrimaryAction;
    private readonly Action<CountdownCardViewModel>? _onTogglePin;

    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public DateTime TargetDateTime { get; init; }
    public DateTime CreatedAt { get; init; }
    public bool HasSpecificTime { get; init; }
    public bool IsFromScheduleDdl { get; init; }
    public bool IsAnniversary { get; init; }
    public bool IsCountUp { get; init; }
    public bool IsCustomCountdown => !IsFromScheduleDdl && !IsAnniversary && !IsCountUp;
    public string CustomTargetSubtitle { get; init; } = string.Empty;

    public string SourceBadgeText => IsFromScheduleDdl
        ? "日程重点"
        : IsAnniversary
            ? "纪念日"
            : IsCountUp
                ? "累计日"
                : "倒计时";

    public string TargetDateDisplayText => !string.IsNullOrEmpty(CustomTargetSubtitle)
        ? CustomTargetSubtitle
        : HasSpecificTime
            ? TargetDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : TargetDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public bool IsActiveScheduleDdl => IsFromScheduleDdl && !IsOverdue;

    public bool IsActiveHighlight => (IsFromScheduleDdl || IsAnniversary || IsCountUp) && !IsOverdue;

    [ObservableProperty]
    private bool _isTodayAnniversary;

    [ObservableProperty]
    private string _remainingDaysText = string.Empty;

    [ObservableProperty]
    private bool _hasDaysText;

    [ObservableProperty]
    private string _remainingClockText = "00:00:00";

    [ObservableProperty]
    private string _compactRemainingText = string.Empty;

    [ObservableProperty]
    private string _elapsedBreakdownText = string.Empty;

    [ObservableProperty]
    private bool _hasElapsedBreakdown;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private bool _isSelectedFeatured;

    [ObservableProperty]
    private bool _isPinnedFeatured;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActiveScheduleDdl))]
    [NotifyPropertyChangedFor(nameof(IsActiveHighlight))]
    private bool _isOverdue;

    [ObservableProperty]
    private string _statusPrefixText = string.Empty;

    [ObservableProperty]
    private bool _hasStatusPrefix;

    public CountdownCardViewModel(
        Action<CountdownCardViewModel> onPrimaryAction,
        Action<CountdownCardViewModel>? onTogglePin = null)
    {
        _onPrimaryAction = onPrimaryAction;
        _onTogglePin = onTogglePin;
    }

    public void UpdateRemaining(DateTime now)
    {
        if (IsCountUp)
        {
            IsTodayAnniversary = false;
            IsOverdue = false;

            if (now >= TargetDateTime)
            {
                var elapsed = now - TargetDateTime;
                int elapsedDays = (int)Math.Floor(elapsed.TotalDays);
                StatusPrefixText = "已过";
                HasStatusPrefix = true;
                RemainingDaysText = elapsedDays > 0 ? $"{elapsedDays} 天" : string.Empty;
                HasDaysText = elapsedDays > 0;
                RemainingClockText = $"{elapsed.Hours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
                CompactRemainingText = elapsedDays >= 1 ? $"已过 {elapsedDays} 天" : RemainingClockText;

                var startDate = DateOnly.FromDateTime(TargetDateTime);
                var todayDate = DateOnly.FromDateTime(now);
                var (years, months, days) = CalculateElapsedYmd(startDate, todayDate);
                var parts = new List<string>(3);
                if (years > 0) parts.Add($"{years} 年");
                if (months > 0) parts.Add($"{months} 个月");
                if (days > 0) parts.Add($"{days} 天");
                ElapsedBreakdownText = parts.Count > 0 ? $"已累计 {string.Join(" ", parts)}" : "今天开始";
                HasElapsedBreakdown = true;

                // Yearly milestone cycle progress
                var lastMark = startDate.AddYears(Math.Max(0, years));
                double daysInYearCycle = Math.Max(0, todayDate.DayNumber - lastMark.DayNumber);
                ProgressPercent = Math.Clamp(daysInYearCycle / 365.0 * 100.0, 2.0, 100.0);
            }
            else
            {
                var wait = TargetDateTime - now;
                int waitDays = (int)Math.Floor(wait.TotalDays);
                StatusPrefixText = "距开始";
                HasStatusPrefix = true;
                RemainingDaysText = waitDays > 0 ? $"{waitDays} 天" : string.Empty;
                HasDaysText = waitDays > 0;
                RemainingClockText = $"{wait.Hours:00}:{wait.Minutes:00}:{wait.Seconds:00}";
                CompactRemainingText = waitDays >= 1 ? $"距开始 {waitDays} 天" : RemainingClockText;
                ElapsedBreakdownText = "尚未到达起始日期";
                HasElapsedBreakdown = true;
                ProgressPercent = 2.0;
            }
            return;
        }

        ElapsedBreakdownText = string.Empty;
        HasElapsedBreakdown = false;

        if (IsAnniversary && DateOnly.FromDateTime(now) == DateOnly.FromDateTime(TargetDateTime))
        {
            IsOverdue = false;
            IsTodayAnniversary = true;
            StatusPrefixText = string.Empty;
            HasStatusPrefix = false;
            RemainingDaysText = string.Empty;
            HasDaysText = false;
            RemainingClockText = "就是今天";
            CompactRemainingText = "今天";
            ProgressPercent = 100;
            return;
        }

        IsTodayAnniversary = false;
        var diff = TargetDateTime - now;
        if (diff.TotalSeconds >= 0)
        {
            IsOverdue = false;
            StatusPrefixText = string.Empty;
            HasStatusPrefix = false;
        }
        else
        {
            IsOverdue = true;
            StatusPrefixText = "已逾期";
            HasStatusPrefix = true;
            diff = diff.Duration();
        }

        int totalDays = (int)Math.Floor(diff.TotalDays);
        if (totalDays > 0)
        {
            RemainingDaysText = $"{totalDays} 天";
            HasDaysText = true;
        }
        else
        {
            RemainingDaysText = string.Empty;
            HasDaysText = false;
        }

        RemainingClockText = $"{diff.Hours:00}:{diff.Minutes:00}:{diff.Seconds:00}";

        if (IsAnniversary)
        {
            // Yearly cycle progress bar
            ProgressPercent = Math.Clamp((365.0 - diff.TotalDays) / 365.0 * 100.0, 2.0, 100.0);
        }
        else if (IsOverdue || TargetDateTime <= CreatedAt)
        {
            ProgressPercent = 100;
        }
        else
        {
            double totalSpan = Math.Max(1.0, (TargetDateTime - CreatedAt).TotalSeconds);
            double elapsed = Math.Max(0.0, (now - CreatedAt).TotalSeconds);
            ProgressPercent = Math.Clamp(elapsed / totalSpan * 100.0, 2.0, 100.0);
        }

        if (!IsOverdue)
        {
            CompactRemainingText = totalDays >= 1 ? $"剩 {totalDays} 天" : RemainingClockText;
        }
        else
        {
            CompactRemainingText = totalDays >= 1
                ? $"已过 {totalDays} 天"
                : diff.Hours >= 1
                    ? $"已过 {diff.Hours} 时"
                    : $"已过 {Math.Max(1, diff.Minutes)} 分";
        }
    }

    private static (int Years, int Months, int Days) CalculateElapsedYmd(DateOnly start, DateOnly end)
    {
        if (end <= start) return (0, 0, 0);

        int years = end.Year - start.Year;
        var anchor = start.AddYears(years);
        if (anchor > end)
        {
            years--;
            anchor = start.AddYears(years);
        }

        int months = 0;
        while (anchor.AddMonths(1) <= end)
        {
            anchor = anchor.AddMonths(1);
            months++;
        }

        int days = end.DayNumber - anchor.DayNumber;
        return (years, months, days);
    }

    [RelayCommand]
    private void CompleteScheduleDdl()
    {
        if (IsFromScheduleDdl)
        {
            _onPrimaryAction(this);
        }
    }

    [RelayCommand]
    private void DeleteCustom()
    {
        if (!IsFromScheduleDdl)
        {
            _onPrimaryAction(this);
        }
    }

    [RelayCommand]
    private void TogglePin()
    {
        _onTogglePin?.Invoke(this);
    }
}

public partial class CountdownViewModel : ObservableObject, IDisposable
{
    private readonly CountdownStorageService _storageService;
    private readonly SpecialDateStorageService _specialDateStorage;
    private readonly ScheduleViewModel _scheduleViewModel;
    private readonly SettingsService _settingsService;
    private readonly List<CountdownItem> _customItems;
    private List<SpecialDateItem> _specialDates;
    private readonly DispatcherTimer _liveTickTimer;

    private DateOnly _today;
    private DateOnly _pickerDisplayMonth;
    private string? _selectedFeaturedId;
    private bool _isSavingSelf;
    private bool _isSavingCountdownsSelf;
    private bool _disposed;

    public ObservableCollection<CountdownCardViewModel> Cards { get; } = [];
    public ObservableCollection<PickerDayViewModel> PickerDays { get; } = [];

    [ObservableProperty]
    private CountdownCardViewModel? _featuredCard;

    [ObservableProperty]
    private bool _hasFeaturedCard;

    [ObservableProperty]
    private bool _hasTabList;

    [ObservableProperty]
    private string _featuredHeaderLabel = "最近倒计时";

    [ObservableProperty]
    private string _draftTitle = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DraftDateDisplayText))]
    private DateOnly _draftDate;

    [ObservableProperty]
    private string _draftTimeInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftCountdownMode))]
    [NotifyPropertyChangedFor(nameof(IsDraftCountUpMode))]
    [NotifyPropertyChangedFor(nameof(IsDraftAnniversaryMode))]
    [NotifyPropertyChangedFor(nameof(IsNormalTimeInputVisible))]
    [NotifyPropertyChangedFor(nameof(TitlePlaceholderText))]
    [NotifyPropertyChangedFor(nameof(DatePickerTooltipText))]
    private int _draftModeIndex; // 0 = 倒计时, 1 = 累计日, 2 = 纪念日

    public bool IsDraftCountdownMode
    {
        get => DraftModeIndex == 0;
        set { if (value) DraftModeIndex = 0; }
    }

    public bool IsDraftCountUpMode
    {
        get => DraftModeIndex == 1;
        set { if (value) DraftModeIndex = 1; }
    }

    public bool IsDraftAnniversaryMode
    {
        get => DraftModeIndex == 2;
        set { if (value) DraftModeIndex = 2; }
    }

    public bool IsNormalTimeInputVisible => !IsDraftAnniversaryMode;

    public string TitlePlaceholderText => DraftModeIndex switch
    {
        1 => "添加一个累计日（如从某天至今），回车创建...",
        2 => "添加一个纪念日（如生日、恋爱周年），回车创建...",
        _ => "添加一个倒计时目标，回车创建..."
    };

    public string DatePickerTooltipText => DraftModeIndex switch
    {
        1 => "点击选择起始日期（支持直接输入如 2019 8 20）",
        2 => "点击选择纪念日日期",
        _ => "点击弹出日历选择目标日期"
    };

    [ObservableProperty]
    private string _quickDateInput = string.Empty;

    [ObservableProperty]
    private string _quickDateErrorText = string.Empty;

    [ObservableProperty]
    private bool _isDatePickerOpen;

    [ObservableProperty]
    private bool _isComposerOpen;

    [ObservableProperty]
    private string _pickerMonthTitle = string.Empty;

    [ObservableProperty]
    private bool _isEmptyList;

    public string DraftDateDisplayText => FormatCompactDateLabel(DraftDate, _today);

    public CountdownViewModel(
        CountdownStorageService storageService,
        SpecialDateStorageService specialDateStorage,
        ScheduleViewModel scheduleViewModel,
        SettingsService settingsService)
    {
        _storageService = storageService;
        _specialDateStorage = specialDateStorage;
        _scheduleViewModel = scheduleViewModel;
        _settingsService = settingsService;
        _customItems = _storageService.LoadAll();
        _specialDates = _specialDateStorage.LoadAll();

        _today = DateOnly.FromDateTime(DateTime.Today);
        _draftDate = _today.AddDays(7);
        _pickerDisplayMonth = new DateOnly(_draftDate.Year, _draftDate.Month, 1);

        _liveTickTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _liveTickTimer.Tick += (_, _) => TickLiveRemaining();

        _scheduleViewModel.SchedulesMutated += RebuildCards;
        _specialDateStorage.SpecialDatesChanged += OnExternalSpecialDatesChanged;
        _storageService.CountdownsChanged += OnExternalCountdownsChanged;
        RebuildCards();
    }

    partial void OnDraftModeIndexChanged(int value)
    {
        if (value == 1 && DraftDate > _today)
        {
            DraftDate = _today;
        }
        else if (value == 0 && DraftDate < _today)
        {
            DraftDate = _today.AddDays(7);
        }
    }

    partial void OnIsDatePickerOpenChanged(bool value)
    {
        if (value)
        {
            QuickDateInput = DraftDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            QuickDateErrorText = string.Empty;
            _pickerDisplayMonth = new DateOnly(DraftDate.Year, DraftDate.Month, 1);
            RebuildPickerMonthGrid();
        }
    }

    partial void OnDraftDateChanged(DateOnly value)
    {
        if (IsDatePickerOpen)
        {
            RebuildPickerMonthGrid();
        }
    }

    /// <summary>
    /// Strictly controls 1-second live tick: ONLY runs when drawer is open AND Countdown tab is active.
    /// </summary>
    public void SetLiveTickActive(bool active)
    {
        if (active && !_disposed)
        {
            var currentToday = DateOnly.FromDateTime(DateTime.Today);
            if (currentToday != _today)
            {
                _today = currentToday;
                OnPropertyChanged(nameof(DraftDateDisplayText));
            }
            RebuildCards();
            if (!_liveTickTimer.IsEnabled)
            {
                _liveTickTimer.Start();
            }
        }
        else
        {
            _liveTickTimer.Stop();
            IsDatePickerOpen = false;
        }
    }

    [RelayCommand]
    private void ToggleComposer()
    {
        IsComposerOpen = !IsComposerOpen;
        if (!IsComposerOpen)
        {
            IsDatePickerOpen = false;
        }
    }

    [RelayCommand]
    private void CloseComposer()
    {
        IsComposerOpen = false;
        IsDatePickerOpen = false;
    }

    [RelayCommand]
    private void ToggleDatePicker()
    {
        IsDatePickerOpen = !IsDatePickerOpen;
    }

    [RelayCommand]
    private void PickerPrevYear()
    {
        _pickerDisplayMonth = _pickerDisplayMonth.AddYears(-1);
        RebuildPickerMonthGrid();
    }

    [RelayCommand]
    private void PickerNextYear()
    {
        _pickerDisplayMonth = _pickerDisplayMonth.AddYears(1);
        RebuildPickerMonthGrid();
    }

    [RelayCommand]
    private void ApplyQuickDateInput()
    {
        if (TryParseFlexibleDate(QuickDateInput, out var parsed))
        {
            DraftDate = parsed;
            _pickerDisplayMonth = new DateOnly(parsed.Year, parsed.Month, 1);
            QuickDateErrorText = string.Empty;
            IsDatePickerOpen = false;
        }
        else
        {
            QuickDateErrorText = "格式如 2019 8 20 或 2019-08-20";
        }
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
        if (day == null) return;
        DraftDate = day.Date;
        IsDatePickerOpen = false;
    }

    [RelayCommand]
    private void AddCountdown()
    {
        var title = DraftTitle?.Trim();
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        if (IsDraftAnniversaryMode)
        {
            _specialDates.Add(new SpecialDateItem
            {
                Title = title,
                Month = DraftDate.Month,
                Day = DraftDate.Day,
                Year = DraftDate.Year,
                RepeatYearly = true,
                Category = "纪念日",
                CreatedAt = DateTime.Now
            });

            SaveSpecialDatesSelf();
            DraftTitle = string.Empty;
            DraftTimeInput = string.Empty;
            DraftModeIndex = 0;
            IsDatePickerOpen = false;
            IsComposerOpen = false;
            RebuildCards();
            return;
        }

        bool hasSpecificTime = false;
        TimeOnly targetTime;

        if (!string.IsNullOrWhiteSpace(DraftTimeInput) &&
            TryParseFlexibleTime(DraftTimeInput, out var parsedTime))
        {
            targetTime = parsedTime;
            hasSpecificTime = true;
        }
        else if (IsDraftCountUpMode)
        {
            targetTime = new TimeOnly(0, 0);
        }
        else
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            targetTime = DraftDate == today ? new TimeOnly(23, 59) : new TimeOnly(0, 0);
        }

        var newItem = new CountdownItem
        {
            Title = title,
            TargetDateTime = DraftDate.ToDateTime(targetTime),
            HasSpecificTime = hasSpecificTime,
            IsCountUp = IsDraftCountUpMode,
            CreatedAt = DateTime.Now
        };

        _customItems.Add(newItem);
        SaveCountdownsSelf();
        _selectedFeaturedId = newItem.Id;
        DraftTitle = string.Empty;
        DraftTimeInput = string.Empty;
        IsDatePickerOpen = false;
        IsComposerOpen = false;

        RebuildCards();
    }

    [RelayCommand]
    private void SelectFeaturedCard(CountdownCardViewModel? card)
    {
        if (card == null) return;
        _selectedFeaturedId = card.Id;
        SyncFeaturedCard();
    }

    private void TickLiveRemaining()
    {
        var now = DateTime.Now;
        var currentToday = DateOnly.FromDateTime(now);
        if (currentToday != _today)
        {
            _today = currentToday;
            OnPropertyChanged(nameof(DraftDateDisplayText));
            RebuildCards();
            return;
        }

        foreach (var card in Cards)
        {
            card.UpdateRemaining(now);
        }
    }

    public void RebuildCards()
    {
        var now = DateTime.Now;
        var merged = new List<CountdownCardViewModel>();

        // 1. Auto-sync pending important DDLs from Schedule tab
        foreach (var sched in _scheduleViewModel.GetAllItemsSnapshot())
        {
            if (sched.Done || !sched.IsDdl)
            {
                continue;
            }

            var card = new CountdownCardViewModel(OnScheduleDdlComplete, OnTogglePinCard)
            {
                Id = sched.Id,
                Title = sched.Title,
                TargetDateTime = sched.EffectiveDeadline,
                CreatedAt = sched.CreatedAt,
                HasSpecificTime = sched.Time.HasValue,
                IsFromScheduleDdl = true
            };
            card.UpdateRemaining(now);
            merged.Add(card);
        }

        // 2. Standalone custom countdown & count-up items
        foreach (var custom in _customItems)
        {
            string subtitle = custom.IsCountUp
                ? (custom.HasSpecificTime
                    ? $"始于 {custom.TargetDateTime:yyyy-MM-dd HH:mm}"
                    : $"始于 {custom.TargetDateTime:yyyy-MM-dd}")
                : string.Empty;

            var card = new CountdownCardViewModel(OnCustomCountdownDelete, OnTogglePinCard)
            {
                Id = custom.Id,
                Title = custom.Title,
                TargetDateTime = custom.TargetDateTime,
                CreatedAt = custom.CreatedAt,
                HasSpecificTime = custom.HasSpecificTime,
                IsFromScheduleDdl = false,
                IsCountUp = custom.IsCountUp,
                CustomTargetSubtitle = subtitle
            };
            card.UpdateRemaining(now);
            merged.Add(card);
        }

        // 3. Yearly recurring anniversaries (shared with desktop widget via special_dates.json)
        var today = DateOnly.FromDateTime(now);
        foreach (var spec in _specialDates)
        {
            var nextDate = spec.GetNextOccurrence(today);
            if (!nextDate.HasValue) continue;

            string subtitle = spec.RepeatYearly
                ? (spec.Year.HasValue && nextDate.Value.Year > spec.Year.Value
                    ? $"每年 {spec.Month:00}月{spec.Day:00}日 · 第 {nextDate.Value.Year - spec.Year.Value} 周年"
                    : $"每年 {spec.Month:00}月{spec.Day:00}日")
                : $"{nextDate.Value:yyyy-MM-dd} · 单次日期";

            var card = new CountdownCardViewModel(OnAnniversaryDelete, OnTogglePinCard)
            {
                Id = spec.Id,
                Title = spec.Title,
                TargetDateTime = nextDate.Value.ToDateTime(TimeOnly.MinValue),
                CreatedAt = spec.CreatedAt,
                HasSpecificTime = false,
                IsFromScheduleDdl = false,
                IsAnniversary = spec.RepeatYearly,
                CustomTargetSubtitle = subtitle
            };
            card.UpdateRemaining(now);
            merged.Add(card);
        }

        string pinnedId = _settingsService.Current.PinnedCountdownId ?? string.Empty;
        foreach (var c in merged)
        {
            c.IsPinnedFeatured = !string.IsNullOrEmpty(pinnedId) && c.Id == pinnedId;
        }

        // Pinned first, then upcoming (today's anniversary / nearest upcoming countdowns), count-up after, overdue last
        var sorted = merged
            .OrderByDescending(c => c.IsPinnedFeatured)
            .ThenBy(c => c.IsOverdue)
            .ThenBy(c => c.IsTodayAnniversary ? 0 : 1)
            .ThenBy(c => c.IsCountUp ? 1 : 0)
            .ThenBy(c => c.TargetDateTime)
            .ToList();

        Cards.Clear();
        foreach (var c in sorted)
        {
            Cards.Add(c);
        }

        IsEmptyList = Cards.Count == 0;
        SyncFeaturedCard();
    }

    private void SyncFeaturedCard()
    {
        if (Cards.Count == 0)
        {
            FeaturedCard = null;
            HasFeaturedCard = false;
            HasTabList = false;
            _selectedFeaturedId = null;
            return;
        }

        CountdownCardViewModel? chosen = null;
        if (!string.IsNullOrEmpty(_selectedFeaturedId))
        {
            chosen = Cards.FirstOrDefault(c => c.Id == _selectedFeaturedId);
        }

        if (chosen == null)
        {
            chosen = Cards.FirstOrDefault(c => c.IsPinnedFeatured) ?? Cards[0];
            _selectedFeaturedId = null;
        }

        FeaturedCard = chosen;
        HasFeaturedCard = true;
        HasTabList = Cards.Count > 0;
        FeaturedHeaderLabel = chosen.IsCountUp
            ? "累计计时"
            : chosen.IsAnniversary
                ? "纪念日"
                : string.IsNullOrEmpty(_selectedFeaturedId) || ReferenceEquals(chosen, Cards[0])
                    ? "最近倒计时"
                    : "当前焦点";

        foreach (var c in Cards)
        {
            c.IsSelectedFeatured = ReferenceEquals(c, chosen);
        }
    }

    public void AddItemExternal(string title, DateTime targetDateTime, bool hasSpecificTime, bool isCountUp)
    {
        string trimmed = title?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed)) return;

        var newItem = new CountdownItem
        {
            Title = trimmed,
            TargetDateTime = targetDateTime,
            HasSpecificTime = hasSpecificTime,
            IsCountUp = isCountUp,
            CreatedAt = DateTime.Now
        };
        _customItems.Add(newItem);
        SaveCountdownsSelf();
        RebuildCards();
    }

    public void DeleteCustomById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        if (_customItems.RemoveAll(x => x.Id == id) > 0)
        {
            if (string.Equals(_settingsService.Current.PinnedCountdownId, id, StringComparison.Ordinal))
            {
                _settingsService.Current.PinnedCountdownId = string.Empty;
                _settingsService.Save();
            }
            SaveCountdownsSelf();
            RebuildCards();
        }
    }

    public void TogglePinFeaturedById(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        bool alreadyPinned = string.Equals(_settingsService.Current.PinnedCountdownId, id, StringComparison.Ordinal);
        _settingsService.Current.PinnedCountdownId = alreadyPinned ? string.Empty : id;
        _settingsService.Save();
        RebuildCards();
    }

    public void ReloadFromStorage()
    {
        _customItems.Clear();
        _customItems.AddRange(_storageService.LoadAll());
        _specialDates = _specialDateStorage.LoadAll();
        RebuildCards();
    }

    public List<CountdownItem> GetCustomItemsSnapshot() => _customItems.ToList();

    private void OnTogglePinCard(CountdownCardViewModel card)
    {
        bool alreadyPinned = string.Equals(_settingsService.Current.PinnedCountdownId, card.Id, StringComparison.Ordinal);
        _settingsService.Current.PinnedCountdownId = alreadyPinned ? string.Empty : card.Id;
        _settingsService.Save();
        _selectedFeaturedId = alreadyPinned ? null : card.Id;
        RebuildCards();
    }

    private void OnScheduleDdlComplete(CountdownCardViewModel card)
    {
        _scheduleViewModel.MarkCompletedById(card.Id);
    }

    private void OnCustomCountdownDelete(CountdownCardViewModel card)
    {
        _customItems.RemoveAll(x => x.Id == card.Id);
        if (string.Equals(_settingsService.Current.PinnedCountdownId, card.Id, StringComparison.Ordinal))
        {
            _settingsService.Current.PinnedCountdownId = string.Empty;
            _settingsService.Save();
        }
        SaveCountdownsSelf();
        RebuildCards();
    }

    private void SaveCountdownsSelf()
    {
        _isSavingCountdownsSelf = true;
        try
        {
            _storageService.SaveAll(_customItems);
        }
        finally
        {
            _isSavingCountdownsSelf = false;
        }
    }

    private void OnExternalCountdownsChanged()
    {
        if (_isSavingCountdownsSelf || _disposed) return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _customItems.Clear();
            _customItems.AddRange(_storageService.LoadAll());
            RebuildCards();
        });
    }

    private void OnAnniversaryDelete(CountdownCardViewModel card)
    {
        _specialDates.RemoveAll(x => x.Id == card.Id);
        if (string.Equals(_settingsService.Current.PinnedCountdownId, card.Id, StringComparison.Ordinal))
        {
            _settingsService.Current.PinnedCountdownId = string.Empty;
            _settingsService.Save();
        }
        SaveSpecialDatesSelf();
        RebuildCards();
    }

    private void SaveSpecialDatesSelf()
    {
        _isSavingSelf = true;
        try
        {
            _specialDateStorage.SaveAll(_specialDates);
        }
        finally
        {
            _isSavingSelf = false;
        }
    }

    private void OnExternalSpecialDatesChanged()
    {
        if (_isSavingSelf || _disposed) return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _specialDates = _specialDateStorage.LoadAll();
            RebuildCards();
        });
    }

    private void RebuildPickerMonthGrid()
    {
        PickerMonthTitle = $"{_pickerDisplayMonth.Year}年{_pickerDisplayMonth.Month}月";

        var firstOfMonth = _pickerDisplayMonth;
        int offset = ((int)firstOfMonth.DayOfWeek + 6) % 7;
        var gridStart = firstOfMonth.AddDays(-offset);

        var targetDates = _customItems
            .Select(x => DateOnly.FromDateTime(x.TargetDateTime))
            .Concat(_specialDates
                .Select(s => s.GetNextOccurrence(_today))
                .Where(d => d.HasValue)
                .Select(d => d!.Value))
            .Concat(_scheduleViewModel.GetAllItemsSnapshot()
                .Where(x => !x.Done && x.IsDdl)
                .Select(x => x.Date))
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
                HasPendingEvent = targetDates.Contains(date)
            });
        }
    }

    private static string FormatCompactDateLabel(DateOnly date, DateOnly today)
    {
        if (date.Year != today.Year)
        {
            return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        int diff = date.DayNumber - today.DayNumber;
        return diff switch
        {
            0 => "今天",
            1 => "明天",
            2 => "后天",
            _ => date.ToString("MM/dd", CultureInfo.InvariantCulture)
        };
    }

    private static bool TryParseFlexibleDate(string? input, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        string cleaned = input.Trim()
            .Replace("年", "-")
            .Replace("月", "-")
            .Replace("日", "")
            .Replace('／', '/')
            .Replace('/', '-')
            .Replace('.', '-');

        // Support compact yyyyMMdd like 20190820
        if (cleaned.Length == 8 && cleaned.All(char.IsDigit) &&
            DateOnly.TryParseExact(cleaned, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
        {
            return true;
        }

        // Collapse spaces/hyphens so "2019 8 20", "2019-8-20", "2019 - 08 - 20" all parse cleanly
        var parts = cleaned.Split(['-', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3 &&
            int.TryParse(parts[0], out int y) &&
            int.TryParse(parts[1], out int m) &&
            int.TryParse(parts[2], out int d) &&
            y is >= 1 and <= 9999 &&
            m is >= 1 and <= 12 &&
            d is >= 1 and <= 31 &&
            d <= DateTime.DaysInMonth(y, m))
        {
            date = new DateOnly(y, m, d);
            return true;
        }

        return false;
    }

    private static bool TryParseFlexibleTime(string? input, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(input)) return false;

        var trimmed = input.Trim().Replace('：', ':');
        if (TimeOnly.TryParseExact(trimmed, ["H:mm", "HH:mm", "H:m", "HH:m"], CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
        {
            return true;
        }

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

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _liveTickTimer.Stop();
        _scheduleViewModel.SchedulesMutated -= RebuildCards;
        _specialDateStorage.SpecialDatesChanged -= OnExternalSpecialDatesChanged;
        _storageService.CountdownsChanged -= OnExternalCountdownsChanged;
    }
}
