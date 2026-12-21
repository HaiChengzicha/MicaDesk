using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed class CourseDayTabItem
{
    public int DayOfWeek { get; init; } // 1..7
    public string Label { get; init; } = string.Empty;
    public string ShortDateText { get; init; } = string.Empty;
    public bool IsToday { get; init; }
    public bool IsSelected { get; init; }
    public bool HasCourses { get; init; }
    public bool IsHolidayOffDay { get; init; }
    public string HolidayName { get; init; } = string.Empty;
}

public sealed class CourseDisplayItem
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Location { get; init; } = string.Empty;
    public string Teacher { get; init; } = string.Empty;
    public int DayOfWeek { get; init; }
    public int StartPeriod { get; init; }
    public int EndPeriod { get; init; }
    public string PeriodRangeText { get; init; } = string.Empty;
    public string TimeRangeText { get; init; } = string.Empty;
    public string StartTimeText { get; init; } = string.Empty;
    public string ColorHex { get; init; } = "#52C5FF";
    public Brush ColorBrush { get; init; } = Brushes.DeepSkyBlue;
    public string StatusBadge { get; init; } = string.Empty;
    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);
    public bool IsOngoing { get; init; }
    public bool IsNext { get; init; }
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);
    public bool HasTeacher => !string.IsNullOrWhiteSpace(Teacher);
    public string SubtitleText
    {
        get
        {
            var parts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(Location)) parts.Add(Location);
            if (!string.IsNullOrWhiteSpace(Teacher)) parts.Add(Teacher);
            return string.Join(" · ", parts);
        }
    }
    public bool HasSubtitle => !string.IsNullOrEmpty(SubtitleText);
}

public partial class CourseViewModel : ObservableObject, IDisposable
{
    private static readonly string[] DayLabels = ["一", "二", "三", "四", "五", "六", "日"];

    private readonly CourseScheduleStorageService _storage;
    private readonly HolidayService _holidayService;
    private readonly MainViewModel _mainViewModel;
    private readonly DispatcherTimer _liveTimer;
    private readonly Dictionary<int, Dictionary<DateOnly, string>> _offDayHolidaysByYear = [];
    private readonly HashSet<int> _loadingHolidayYears = [];

    private CourseScheduleData _data;
    private bool _isSavingSelf;
    private bool _disposed;

    public event Action? CourseSummaryUpdated;
    public event Action? CourseDataChanged;

    public ObservableCollection<CourseDayTabItem> DayTabs { get; } = [];
    public ObservableCollection<CourseDisplayItem> SelectedDayCourses { get; } = [];
    public ObservableCollection<CourseDisplayItem> TodayCoursesSummary { get; } = [];

    [ObservableProperty] private int _currentWeek = 1;
    [ObservableProperty] private int _displayWeek = 1;
    [ObservableProperty] private bool _isCurrentWeekDisplayed = true;
    [ObservableProperty] private bool _isInSemester = true;
    [ObservableProperty] private string _currentWeekBadgeText = "第 1 周";
    [ObservableProperty] private string _displayWeekTitle = "第 1 周";
    [ObservableProperty] private string _currentWeekDateRangeText = string.Empty;
    [ObservableProperty] private string _semesterName = "新学期";
    [ObservableProperty] private int _selectedDayOfWeek = GetTodayDayOfWeek();
    [ObservableProperty] private bool _isSelectedDayEmpty = true;
    [ObservableProperty] private bool _isSelectedDayHoliday;
    [ObservableProperty] private string _selectedDayEmptyTitle = "这一天没有安排课程";
    [ObservableProperty] private string _selectedDayEmptySubtitle = "点击右上角「编辑课表」录入一周课表，后续周次自动推算";
    [ObservableProperty] private bool _hasTodayCourses;
    [ObservableProperty] private bool _isTodayHoliday;
    [ObservableProperty] private string _todayHolidayLabel = string.Empty;
    [ObservableProperty] private string _todayCoursesCountText = "今日无课";
    [ObservableProperty] private bool _hasLiveBanner;
    [ObservableProperty] private string _nextCourseHeadline = string.Empty;
    [ObservableProperty] private string _nextCourseTimingText = string.Empty;
    [ObservableProperty] private bool _isNextCourseOngoing;

    public CourseViewModel(
        CourseScheduleStorageService storage,
        HolidayService holidayService,
        MainViewModel mainViewModel)
    {
        _storage = storage;
        _holidayService = holidayService;
        _mainViewModel = mainViewModel;
        _data = _storage.Load();

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _liveTimer.Tick += (_, _) => RebuildViews();

        _storage.CoursesChanged += OnStorageCoursesChanged;

        RecalculateCurrentWeek(resetDisplayWeek: true);
        RebuildViews();

        _ = EnsureHolidaysLoadedForYearAsync(DateTime.Today.Year);
        _ = EnsureHolidaysLoadedForYearAsync(_data.SemesterStartDate.Year);
    }

    public void SetLiveUpdatesActive(bool active)
    {
        if (_disposed) return;
        if (active)
        {
            RecalculateCurrentWeek(resetDisplayWeek: false);
            RebuildViews();
            _ = EnsureHolidaysLoadedForYearAsync(GetDateForWeekDay(DisplayWeek, 1).Year);
            _ = EnsureHolidaysLoadedForYearAsync(GetDateForWeekDay(DisplayWeek, 7).Year);
            if (!_liveTimer.IsEnabled) _liveTimer.Start();
        }
        else
        {
            _liveTimer.Stop();
        }
    }

    public CourseScheduleData GetDataSnapshot() => _data.Clone();

    public void SaveData(CourseScheduleData updated)
    {
        updated.EnsureDefaults();
        ApplyAndSave(updated);
    }

    public void AddOrUpdateCourse(CourseEntry entry)
    {
        var copy = _data.Clone();
        var idx = copy.Courses.FindIndex(c => c.Id == entry.Id);
        if (idx >= 0)
        {
            copy.Courses[idx] = entry.Clone();
        }
        else
        {
            if (string.IsNullOrWhiteSpace(entry.Id))
            {
                entry.Id = Guid.NewGuid().ToString("N");
            }
            copy.Courses.Add(entry.Clone());
        }
        ApplyAndSave(copy);
    }

    public void DeleteCourse(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var copy = _data.Clone();
        if (copy.Courses.RemoveAll(c => c.Id == id) > 0)
        {
            ApplyAndSave(copy);
        }
    }

    public void UpdateSemester(
        string semesterName,
        DateOnly startDate,
        int totalWeeks,
        bool skipLegalHolidays,
        List<PeriodSlot>? periodSlots = null)
    {
        var copy = _data.Clone();
        copy.SemesterName = string.IsNullOrWhiteSpace(semesterName) ? "新学期" : semesterName.Trim();
        copy.SemesterStartDate = AlignToMonday(startDate);
        copy.TotalWeeks = Math.Clamp(totalWeeks, 1, 30);
        copy.SkipLegalHolidays = skipLegalHolidays;
        if (periodSlots != null && periodSlots.Count > 0)
        {
            copy.PeriodSlots = periodSlots.Select(p => new PeriodSlot
            {
                Index = p.Index,
                StartTime = p.StartTime,
                EndTime = p.EndTime
            }).ToList();
        }
        ApplyAndSave(copy);
        _ = EnsureHolidaysLoadedForYearAsync(copy.SemesterStartDate.Year);
    }

    private void ApplyAndSave(CourseScheduleData updated)
    {
        // Update in-memory state synchronously so callers reading GetDataSnapshot() immediately see changes
        _data = updated.Clone();
        RecalculateCurrentWeek(resetDisplayWeek: false);
        RebuildViews();
        CourseDataChanged?.Invoke();

        _isSavingSelf = true;
        try
        {
            _storage.Save(_data.Clone());
        }
        finally
        {
            _isSavingSelf = false;
        }
    }

    public void ReloadFromStorage()
    {
        _data = _storage.Load();
        RecalculateCurrentWeek(resetDisplayWeek: true);
        RebuildViews();
        CourseDataChanged?.Invoke();
        _ = EnsureHolidaysLoadedForYearAsync(_data.SemesterStartDate.Year);
    }

    private void OnStorageCoursesChanged()
    {
        if (_isSavingSelf || _disposed) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _data = _storage.Load();
            RecalculateCurrentWeek(resetDisplayWeek: false);
            RebuildViews();
            CourseDataChanged?.Invoke();
        });
    }

    private async Task EnsureHolidaysLoadedForYearAsync(int year)
    {
        if (_disposed || year is < 2000 or > 2100) return;
        lock (_loadingHolidayYears)
        {
            if (_offDayHolidaysByYear.ContainsKey(year) || !_loadingHolidayYears.Add(year))
            {
                return;
            }
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var entries = await _holidayService.GetYearHolidaysAsync(year, cts.Token).ConfigureAwait(false);
            var map = new Dictionary<DateOnly, string>();
            foreach (var h in entries.Where(x => x.IsOffDay))
            {
                map[h.Date] = string.IsNullOrWhiteSpace(h.Name) ? "法定节假日" : h.Name;
            }

            if (_disposed) return;
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed) return;
                lock (_loadingHolidayYears)
                {
                    _offDayHolidaysByYear[year] = map;
                    _loadingHolidayYears.Remove(year);
                }
                RebuildViews();
            });
        }
        catch
        {
            lock (_loadingHolidayYears)
            {
                _loadingHolidayYears.Remove(year);
            }
        }
    }

    public DateOnly GetDateForWeekDay(int week, int dayOfWeek)
    {
        var monday = AlignToMonday(_data.SemesterStartDate);
        return monday.AddDays((week - 1) * 7 + (dayOfWeek - 1));
    }

    private bool TryGetHolidayOffDayName(DateOnly date, out string holidayName)
    {
        holidayName = string.Empty;
        if (!_data.SkipLegalHolidays) return false;
        lock (_loadingHolidayYears)
        {
            if (_offDayHolidaysByYear.TryGetValue(date.Year, out var map) &&
                map.TryGetValue(date, out var name))
            {
                holidayName = name;
                return true;
            }
        }
        return false;
    }

    [RelayCommand]
    private void PrevWeek()
    {
        if (DisplayWeek > 1)
        {
            DisplayWeek--;
            RebuildViews();
            _ = EnsureHolidaysLoadedForYearAsync(GetDateForWeekDay(DisplayWeek, 1).Year);
        }
    }

    [RelayCommand]
    private void NextWeek()
    {
        if (DisplayWeek < _data.TotalWeeks)
        {
            DisplayWeek++;
            RebuildViews();
            _ = EnsureHolidaysLoadedForYearAsync(GetDateForWeekDay(DisplayWeek, 7).Year);
        }
    }

    [RelayCommand]
    private void JumpCurrentWeek()
    {
        RecalculateCurrentWeek(resetDisplayWeek: true);
        SelectedDayOfWeek = GetTodayDayOfWeek();
        RebuildViews();
    }

    [RelayCommand]
    private void SelectDay(CourseDayTabItem? tab)
    {
        if (tab == null) return;
        SelectedDayOfWeek = tab.DayOfWeek;
        RebuildViews();
    }

    [RelayCommand]
    private void OpenCourseManager()
    {
        _mainViewModel.TriggerOpenStudio(1);
    }

    private void RecalculateCurrentWeek(bool resetDisplayWeek)
    {
        SemesterName = _data.SemesterName;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var week1Monday = AlignToMonday(_data.SemesterStartDate);
        int daysSinceStart = today.DayNumber - week1Monday.DayNumber;
        if (daysSinceStart < 0)
        {
            IsInSemester = false;
            CurrentWeek = 1;
            CurrentWeekBadgeText = "未开学";
        }
        else
        {
            int week = daysSinceStart / 7 + 1;
            if (week > _data.TotalWeeks)
            {
                IsInSemester = false;
                CurrentWeek = _data.TotalWeeks;
                CurrentWeekBadgeText = "假期中";
            }
            else
            {
                IsInSemester = true;
                CurrentWeek = week;
                CurrentWeekBadgeText = $"第 {week} 周";
            }
        }

        DisplayWeek = resetDisplayWeek
            ? Math.Clamp(CurrentWeek, 1, _data.TotalWeeks)
            : Math.Clamp(DisplayWeek, 1, _data.TotalWeeks);
    }

    private void RebuildViews()
    {
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        var nowTime = TimeOnly.FromDateTime(now);
        int todayDow = GetTodayDayOfWeek();

        IsCurrentWeekDisplayed = IsInSemester && DisplayWeek == CurrentWeek;
        DisplayWeekTitle = $"第 {DisplayWeek} 周";
        var weekStart = GetDateForWeekDay(DisplayWeek, 1);
        var weekEnd = GetDateForWeekDay(DisplayWeek, 7);
        CurrentWeekDateRangeText = $"{weekStart:M/d} - {weekEnd:M/d}";

        // Build 7 day tabs for DisplayWeek
        DayTabs.Clear();
        for (int dow = 1; dow <= 7; dow++)
        {
            var date = GetDateForWeekDay(DisplayWeek, dow);
            bool isHoliday = TryGetHolidayOffDayName(date, out var holidayName);
            bool hasAny = !isHoliday && _data.Courses.Any(c => c.DayOfWeek == dow && c.OccursInWeek(DisplayWeek));
            DayTabs.Add(new CourseDayTabItem
            {
                DayOfWeek = dow,
                Label = DayLabels[dow - 1],
                ShortDateText = date.ToString("M/d", CultureInfo.InvariantCulture),
                IsToday = date == today,
                IsSelected = dow == SelectedDayOfWeek,
                HasCourses = hasAny,
                IsHolidayOffDay = isHoliday,
                HolidayName = holidayName
            });
        }

        // Build today's live courses (used for banner + Overview widget)
        bool todayIsHoliday = TryGetHolidayOffDayName(today, out var todayHolidayName);
        IsTodayHoliday = todayIsHoliday;
        TodayHolidayLabel = todayIsHoliday ? $"法定节假日 · {todayHolidayName}" : string.Empty;

        var todayEntries = (IsInSemester && !todayIsHoliday)
            ? _data.Courses
                .Where(c => c.DayOfWeek == todayDow && c.OccursInWeek(CurrentWeek))
                .OrderBy(c => c.StartPeriod)
                .ToList()
            : [];

        CourseEntry? ongoingToday = null;
        CourseEntry? nextToday = null;
        string ongoingTiming = string.Empty;
        string nextTiming = string.Empty;

        foreach (var c in todayEntries)
        {
            var (start, end) = GetCourseTimeRange(c);
            if (start.HasValue && end.HasValue)
            {
                if (nowTime >= start.Value && nowTime <= end.Value && ongoingToday == null)
                {
                    ongoingToday = c;
                    int minsLeft = Math.Max(1, (int)Math.Ceiling((end.Value.ToTimeSpan() - nowTime.ToTimeSpan()).TotalMinutes));
                    ongoingTiming = $"正在上课 · 剩余 {minsLeft} 分钟";
                }
                else if (start.Value > nowTime && nextToday == null)
                {
                    nextToday = c;
                    int minsUntil = (int)Math.Ceiling((start.Value.ToTimeSpan() - nowTime.ToTimeSpan()).TotalMinutes);
                    nextTiming = minsUntil >= 60
                        ? $"{start.Value:HH:mm} 开始 · {minsUntil / 60}小时{minsUntil % 60}分后"
                        : $"{start.Value:HH:mm} 开始 · {minsUntil} 分钟后";
                }
            }
        }

        HasTodayCourses = todayEntries.Count > 0;
        TodayCoursesCountText = todayIsHoliday
            ? $"{todayHolidayName} · 休"
            : todayEntries.Count > 0
                ? $"今日 {todayEntries.Count} 节"
                : (IsInSemester ? "今日无课" : CurrentWeekBadgeText);

        if (ongoingToday != null)
        {
            IsNextCourseOngoing = true;
            HasLiveBanner = true;
            NextCourseHeadline = string.IsNullOrWhiteSpace(ongoingToday.Location)
                ? ongoingToday.Name
                : $"{ongoingToday.Name} · {ongoingToday.Location}";
            NextCourseTimingText = ongoingTiming;
        }
        else if (nextToday != null)
        {
            IsNextCourseOngoing = false;
            HasLiveBanner = true;
            NextCourseHeadline = string.IsNullOrWhiteSpace(nextToday.Location)
                ? nextToday.Name
                : $"{nextToday.Name} · {nextToday.Location}";
            NextCourseTimingText = nextTiming;
        }
        else
        {
            IsNextCourseOngoing = false;
            HasLiveBanner = false;
            NextCourseHeadline = todayEntries.Count > 0 ? "今日课程已全部结束" : string.Empty;
            NextCourseTimingText = string.Empty;
        }

        // Overview summary (max 3)
        TodayCoursesSummary.Clear();
        if (!todayIsHoliday)
        {
            var upcomingForOverview = todayEntries
                .Where(c =>
                {
                    var (_, end) = GetCourseTimeRange(c);
                    return !end.HasValue || end.Value >= nowTime;
                })
                .Take(3)
                .ToList();

            if (upcomingForOverview.Count == 0 && todayEntries.Count > 0)
            {
                upcomingForOverview = todayEntries.TakeLast(2).ToList();
            }

            foreach (var c in upcomingForOverview)
            {
                TodayCoursesSummary.Add(CreateDisplayItem(c, ongoingToday, nextToday, isTodayView: true));
            }
        }

        // Selected day courses for CourseView
        var selectedDate = GetDateForWeekDay(DisplayWeek, SelectedDayOfWeek);
        bool selectedIsHoliday = TryGetHolidayOffDayName(selectedDate, out var selHolidayName);
        IsSelectedDayHoliday = selectedIsHoliday;
        SelectedDayCourses.Clear();

        if (selectedIsHoliday)
        {
            SelectedDayEmptyTitle = $"法定节假日 · {selHolidayName}";
            SelectedDayEmptySubtitle = "节假日自动停课，好好休息吧";
            IsSelectedDayEmpty = true;
        }
        else
        {
            var selectedEntries = _data.Courses
                .Where(c => c.DayOfWeek == SelectedDayOfWeek && c.OccursInWeek(DisplayWeek))
                .OrderBy(c => c.StartPeriod)
                .ToList();

            bool isViewingToday = selectedDate == today;
            foreach (var c in selectedEntries)
            {
                SelectedDayCourses.Add(CreateDisplayItem(c, ongoingToday, nextToday, isViewingToday));
            }
            SelectedDayEmptyTitle = "这一天没有安排课程";
            SelectedDayEmptySubtitle = "点击右上角「编辑课表」录入一周课表，后续周次自动推算";
            IsSelectedDayEmpty = SelectedDayCourses.Count == 0;
        }

        CourseSummaryUpdated?.Invoke();
    }

    private CourseDisplayItem CreateDisplayItem(CourseEntry c, CourseEntry? ongoing, CourseEntry? next, bool isTodayView)
    {
        var (start, end) = GetCourseTimeRange(c);
        string timeRange = (start.HasValue && end.HasValue)
            ? $"{start.Value:HH:mm} - {end.Value:HH:mm}"
            : $"第 {c.StartPeriod}-{c.EndPeriod} 节";
        string periodRange = c.StartPeriod == c.EndPeriod
            ? $"第{c.StartPeriod}节"
            : $"{c.StartPeriod}-{c.EndPeriod}节";
        bool isOngoing = isTodayView && ongoing != null && ongoing.Id == c.Id;
        bool isNext = isTodayView && !isOngoing && next != null && next.Id == c.Id;

        return new CourseDisplayItem
        {
            Id = c.Id,
            Name = c.Name,
            Location = c.Location,
            Teacher = c.Teacher,
            DayOfWeek = c.DayOfWeek,
            StartPeriod = c.StartPeriod,
            EndPeriod = c.EndPeriod,
            PeriodRangeText = periodRange,
            TimeRangeText = timeRange,
            StartTimeText = start?.ToString("HH:mm", CultureInfo.InvariantCulture) ?? periodRange,
            ColorHex = c.ColorHex,
            ColorBrush = ParseColorBrush(c.ColorHex),
            IsOngoing = isOngoing,
            IsNext = isNext,
            StatusBadge = isOngoing ? "上课中" : isNext ? "下一节" : string.Empty
        };
    }

    public void UpdateBigPeriodTime(int startPeriod, int endPeriod, string startTime, string endTime)
    {
        var copy = _data.Clone();
        ApplyBigPeriodToData(copy, startPeriod, endPeriod, startTime, endTime);
        ApplyAndSave(copy);
    }

    public void UpdateAllBigPeriodTimes(IEnumerable<(int StartPeriod, int EndPeriod, string StartTime, string EndTime)> bigSlots)
    {
        var copy = _data.Clone();
        foreach (var (sp, ep, st, et) in bigSlots)
        {
            ApplyBigPeriodToData(copy, sp, ep, st, et);
        }
        ApplyAndSave(copy);
    }

    private static void ApplyBigPeriodToData(CourseScheduleData data, int startPeriod, int endPeriod, string startTime, string endTime)
    {
        var startSlot = data.PeriodSlots.FirstOrDefault(p => p.Index == startPeriod);
        if (startSlot == null)
        {
            startSlot = new PeriodSlot { Index = startPeriod, StartTime = startTime, EndTime = endTime };
            data.PeriodSlots.Add(startSlot);
        }

        var endSlot = data.PeriodSlots.FirstOrDefault(p => p.Index == endPeriod);
        if (endSlot == null)
        {
            endSlot = new PeriodSlot { Index = endPeriod, StartTime = startTime, EndTime = endTime };
            data.PeriodSlots.Add(endSlot);
        }

        startSlot.StartTime = startTime;
        endSlot.EndTime = endTime;

        if (endPeriod == startPeriod + 1 &&
            TimeOnly.TryParseExact(startTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var st) &&
            TimeOnly.TryParseExact(endTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var et) &&
            et > st)
        {
            var span = et.ToTimeSpan() - st.ToTimeSpan();
            if (span.TotalMinutes >= 30)
            {
                var breakMins = Math.Min(10.0, span.TotalMinutes * 0.12);
                var half = (span.TotalMinutes - breakMins) / 2.0;
                startSlot.EndTime = st.Add(TimeSpan.FromMinutes(Math.Round(half))).ToString("HH:mm", CultureInfo.InvariantCulture);
                endSlot.StartTime = et.Add(-TimeSpan.FromMinutes(Math.Round(half))).ToString("HH:mm", CultureInfo.InvariantCulture);
            }
            else
            {
                var mid = st.Add(TimeSpan.FromMinutes(Math.Round(span.TotalMinutes / 2.0)));
                startSlot.EndTime = mid.ToString("HH:mm", CultureInfo.InvariantCulture);
                endSlot.StartTime = mid.ToString("HH:mm", CultureInfo.InvariantCulture);
            }
        }

        data.PeriodSlots = data.PeriodSlots.OrderBy(p => p.Index).ToList();
    }

    public (TimeOnly? Start, TimeOnly? End) GetCourseTimeRange(CourseEntry c)
    {
        TimeOnly? start = null;
        TimeOnly? end = null;

        if (!string.IsNullOrWhiteSpace(c.CustomStartTime) &&
            TimeOnly.TryParseExact(c.CustomStartTime.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var cs))
        {
            start = cs;
        }
        else
        {
            var startSlot = _data.PeriodSlots.FirstOrDefault(p => p.Index == c.StartPeriod);
            if (startSlot != null && TimeOnly.TryParseExact(startSlot.StartTime, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var s))
            {
                start = s;
            }
        }

        if (!string.IsNullOrWhiteSpace(c.CustomEndTime) &&
            TimeOnly.TryParseExact(c.CustomEndTime.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var ce))
        {
            end = ce;
        }
        else
        {
            var endSlot = _data.PeriodSlots.FirstOrDefault(p => p.Index == c.EndPeriod);
            if (endSlot != null && TimeOnly.TryParseExact(endSlot.EndTime, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var e))
            {
                end = e;
            }
        }

        return (start, end);
    }

    public static DateOnly AlignToMonday(DateOnly date)
    {
        int offset = ((int)date.DayOfWeek + 6) % 7;
        return date.AddDays(-offset);
    }

    private static Brush ParseColorBrush(string? hex)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex) is Color color)
            {
                var brush = new SolidColorBrush(color);
                brush.Freeze();
                return brush;
            }
        }
        catch { }
        return Brushes.DeepSkyBlue;
    }

    private static int GetTodayDayOfWeek()
    {
        int dow = (int)DateTime.Today.DayOfWeek;
        return dow == 0 ? 7 : dow;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _liveTimer.Stop();
        _storage.CoursesChanged -= OnStorageCoursesChanged;
    }
}
