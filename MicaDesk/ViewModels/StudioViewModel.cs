using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed class StudioCalendarCell
{
    public DateOnly Date { get; init; }
    public string DayNumberText => Date.Day.ToString(CultureInfo.InvariantCulture);
    public bool IsCurrentMonth { get; init; }
    public bool IsToday { get; init; }
    public bool IsSelected { get; init; }
    public bool IsWeekend { get; init; }
    public string HolidayBadgeText { get; init; } = string.Empty;
    public bool IsOffDay { get; init; }
    public bool IsWorkdayAdjustment { get; init; }
    public bool HasHolidayBadge => !string.IsNullOrEmpty(HolidayBadgeText);
    public string HolidayNameText { get; init; } = string.Empty;
    public bool HasHolidayName => !string.IsNullOrEmpty(HolidayNameText);
    public string SpecialDateTitle { get; init; } = string.Empty;
    public bool HasSpecialDate => !string.IsNullOrEmpty(SpecialDateTitle);
    public List<string> PreviewTitles { get; init; } = [];
    public string MoreCountText { get; init; } = string.Empty;
    public bool HasMoreCount => !string.IsNullOrEmpty(MoreCountText);
}

public sealed partial class StudioDayTaskItem : ObservableObject
{
    private readonly Action<string> _onToggle;
    private readonly Action<string> _onDelete;

    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string TimeText { get; init; } = "全天";
    public bool IsDdl { get; init; }

    [ObservableProperty]
    private bool _isDone;

    public StudioDayTaskItem(bool isDone, Action<string> onToggle, Action<string> onDelete)
    {
        _isDone = isDone;
        _onToggle = onToggle;
        _onDelete = onDelete;
    }

    [RelayCommand]
    private void ToggleDone() => _onToggle(Id);

    [RelayCommand]
    private void Delete() => _onDelete(Id);
}

public sealed class StudioSpecialDateRow
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string DateText { get; init; } = string.Empty;
    public string Category { get; init; } = "纪念日";
    public string RepeatText { get; init; } = "每年重复";
    public string CountdownText { get; init; } = string.Empty;
    public bool IsToday { get; init; }
}

public sealed class StudioCountdownRow
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string TypeBadge { get; init; } = "倒计时";
    public string DateText { get; init; } = string.Empty;
    public string StatusText { get; init; } = string.Empty;
    public bool IsCountUp { get; init; }
    public bool IsPinnedToHub { get; init; }
}

public sealed class StudioHolidayRow
{
    public string DateText { get; init; } = string.Empty;
    public string WeekdayText { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string TypeBadgeText { get; init; } = string.Empty;
    public bool IsOffDay { get; init; }
}

public sealed class StudioCourseRow
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string DayLabel { get; init; } = string.Empty;
    public string PeriodRangeText { get; init; } = string.Empty;
    public string WeeksText { get; init; } = string.Empty;
    public string BadgeText { get; init; } = string.Empty;
    public bool HasBadge => !string.IsNullOrEmpty(BadgeText);
    public string Location { get; init; } = string.Empty;
    public bool HasLocation => !string.IsNullOrWhiteSpace(Location);
    public string Teacher { get; init; } = string.Empty;
    public string ColorHex { get; init; } = "#52C5FF";
    public string CustomStartTime { get; init; } = string.Empty;
    public string CustomEndTime { get; init; } = string.Empty;
    public Brush ColorBrush { get; init; } = Brushes.DeepSkyBlue;
    public int DayOfWeek { get; init; }
    public int StartPeriod { get; init; }
    public int EndPeriod { get; init; }
    public int StartWeek { get; init; }
    public int EndWeek { get; init; }
    public CourseWeekType WeekType { get; init; }
}

public sealed class TimetableCell
{
    public int DayOfWeek { get; init; } // 1..7
    public int DefaultStartPeriod { get; init; }
    public int DefaultEndPeriod { get; init; }
    public bool IsSelectedSlot { get; init; }
    public List<StudioCourseRow> Courses { get; init; } = [];
    public bool HasCourses => Courses.Count > 0;
    public bool IsEmpty => Courses.Count == 0;
}

public sealed class TimetableSlotRow
{
    public int SlotIndex { get; init; }
    public int StartPeriod { get; init; }
    public int EndPeriod { get; init; }
    public string PeriodLabel { get; init; } = string.Empty;
    public string StartTimeText { get; init; } = string.Empty;
    public string EndTimeText { get; init; } = string.Empty;
    public string TimeHint => StartTimeText;
    public bool IsEditingTime { get; init; }
    public List<TimetableCell> Cells { get; init; } = [];
}

public sealed class BigPeriodTimeRow
{
    public int StartPeriod { get; init; }
    public int EndPeriod { get; init; }
    public string Label => $"{StartPeriod}-{EndPeriod}节";
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "09:40";
}

public sealed class StudioPeriodSlotRow
{
    public int Index { get; init; }
    public string Label => $"第 {Index} 节";
    public string StartTime { get; set; } = "08:00";
    public string EndTime { get; set; } = "08:45";
}

public sealed class OverviewOrderItem
{
    public string Key { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
}

public sealed class AccentSwatchItem
{
    public string Name { get; init; } = string.Empty;
    public string Hex { get; init; } = "#52C5FF";
    public Brush Brush { get; init; } = Brushes.DeepSkyBlue;
    public bool IsSelected { get; set; }
}

public partial class StudioViewModel : ObservableObject, IDisposable
{
    private static readonly string[] ChineseWeekdays =
    [
        "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"
    ];

    private static readonly string[] CourseDayNames = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];

    public static string[] WeekdayHeaders { get; } = ["周一", "周二", "周三", "周四", "周五", "周六", "周日"];
    public static string[] HotkeyPresets { get; } = ["Alt+Q", "Alt+Space", "Ctrl+Alt+S", "Ctrl+Shift+D"];
    public static string[] SpecialCategories { get; } = ["纪念日", "生日", "重要"];
    public static string[] DayFilterModes { get; } = ["全部", "仅 DDL", "已完成"];
    public static string[] CourseWeekTypeOptions { get; } = ["全周", "单周", "双周"];
    public static string[] CourseColorPresets { get; } = ["#52C5FF", "#34D399", "#A78BFA", "#FB923C", "#F472B6", "#60A5FA", "#FBBF24"];
    public static string[] CountdownTypeOptions { get; } = ["倒计时", "累计日"];
    public static string[] GlassThemeOptions { get; } = ["暗色透明", "浅色透明"];
    public static string[] GlassDensityOptions { get; } = ["Crystal · 透亮", "Balanced · 均衡", "Deep · 深邃"];
    public static string[] WeatherBackdropModeOptions { get; } =
    [
        "跟随实时天气",
        "预览：晴天（白天）",
        "预览：晴朗（夜晚）",
        "预览：多云",
        "预览：阴天",
        "预览：雨天",
        "预览：雷阵雨",
        "预览：下雪",
        "预览：雾天"
    ];
    private static readonly string[] WeatherBackdropModeKeys =
    [
        "",
        "SunnyDay",
        "ClearNight",
        "Cloudy",
        "Overcast",
        "Rain",
        "Thunderstorm",
        "Snow",
        "Fog"
    ];

    private readonly ScheduleViewModel _scheduleViewModel;
    private readonly CourseViewModel _courseViewModel;
    private readonly CountdownViewModel _countdownViewModel;
    private readonly SpecialDateStorageService _specialDateStorage;
    private readonly HolidayService _holidayService;
    private readonly SettingsService _settingsService;
    private readonly BackupService _backupService;

    private readonly Dictionary<int, List<HolidayEntry>> _holidayCache = [];
    private bool _disposed;
    private bool _suppressAppearanceSave;
    private bool _suppressModuleSave;

    public MainViewModel MainVm { get; }
    public DesktopWidgetViewModel WidgetVm { get; }
    public ServerViewModel ServerVm { get; }

    public ObservableCollection<StudioCalendarCell> CalendarCells { get; } = [];
    public ObservableCollection<StudioDayTaskItem> SelectedDaySchedules { get; } = [];
    public ObservableCollection<string> SelectedDaySpecialDates { get; } = [];
    public ObservableCollection<StudioSpecialDateRow> SpecialDates { get; } = [];
    public ObservableCollection<StudioCountdownRow> CustomCountdowns { get; } = [];
    public ObservableCollection<StudioHolidayRow> YearHolidays { get; } = [];
    public ObservableCollection<StudioCourseRow> CourseRows { get; } = [];
    public ObservableCollection<TimetableSlotRow> TimetableRows { get; } = [];
    public ObservableCollection<AccentSwatchItem> CourseColorSwatches { get; } = [];
    public ObservableCollection<StudioPeriodSlotRow> PeriodSlotRows { get; } = [];
    public ObservableCollection<BigPeriodTimeRow> BigPeriodTimeRows { get; } = [];
    public ObservableCollection<OverviewOrderItem> OverviewOrderItems { get; } = [];
    public ObservableCollection<AccentSwatchItem> AccentSwatches { get; } = [];

    public event Action<bool>? RequestToggleDesktopCardVisibility;
    public event Action? SectionChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCalendarSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsCoursesSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsSpecialDatesSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsModulesSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsAppearanceSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsServerSectionActive))]
    [NotifyPropertyChangedFor(nameof(IsSettingsSectionActive))]
    private int _activeSectionIndex;

    public bool IsCalendarSectionActive { get => ActiveSectionIndex == 0; set { if (value) ActiveSectionIndex = 0; } }
    public bool IsCoursesSectionActive { get => ActiveSectionIndex == 1; set { if (value) ActiveSectionIndex = 1; } }
    public bool IsSpecialDatesSectionActive { get => ActiveSectionIndex == 2; set { if (value) ActiveSectionIndex = 2; } }
    public bool IsModulesSectionActive { get => ActiveSectionIndex == 3; set { if (value) ActiveSectionIndex = 3; } }
    public bool IsAppearanceSectionActive { get => ActiveSectionIndex == 4; set { if (value) ActiveSectionIndex = 4; } }
    public bool IsServerSectionActive { get => ActiveSectionIndex == 5; set { if (value) ActiveSectionIndex = 5; } }
    public bool IsSettingsSectionActive { get => ActiveSectionIndex == 6; set { if (value) ActiveSectionIndex = 6; } }

    partial void OnActiveSectionIndexChanged(int value)
    {
        SectionChanged?.Invoke();
    }

    // Section 0: Calendar & Schedule
    private DateOnly _displayMonth;

    [ObservableProperty] private string _monthTitleText = string.Empty;
    [ObservableProperty] private DateOnly _selectedDate;
    [ObservableProperty] private string _selectedDayHeaderText = string.Empty;
    [ObservableProperty] private string _selectedDayHolidayNote = string.Empty;
    [ObservableProperty] private bool _hasSelectedDayHolidayNote;
    [ObservableProperty] private bool _hasSelectedDaySpecialDates;
    [ObservableProperty] private bool _isSelectedDayTasksEmpty = true;
    [ObservableProperty] private string _newTaskTitle = string.Empty;
    [ObservableProperty] private string _newTaskTimeInput = string.Empty;
    [ObservableProperty] private bool _newTaskIsDdl;
    [ObservableProperty] private string _selectedDayFilterMode = "全部";
    [ObservableProperty] private string _calendarActionFeedback = string.Empty;

    partial void OnSelectedDayFilterModeChanged(string value) => RebuildCalendarAndSelectedDay();

    // Section 1: Xiaomi-Style Course Schedule
    [ObservableProperty] private string _editSemesterName = "新学期";
    [ObservableProperty] private string _editSemesterStartText = string.Empty;
    [ObservableProperty] private string _editSemesterTotalWeeksText = "18";
    [ObservableProperty] private bool _editSkipLegalHolidays = true;
    [ObservableProperty] private string _currentSemesterWeekHint = "当前：第 1 周";
    [ObservableProperty] private string _courseFeedbackText = string.Empty;
    [ObservableProperty] private string? _editingCourseId;
    [ObservableProperty] private string _editCourseName = string.Empty;
    [ObservableProperty] private string _editCourseLocation = string.Empty;
    [ObservableProperty] private string _editCourseTeacher = string.Empty;
    [ObservableProperty] private int _editCourseDayIndex; // 0..6
    [ObservableProperty] private string _editCourseStartPeriodText = "1";
    [ObservableProperty] private string _editCourseEndPeriodText = "2";
    [ObservableProperty] private string _editCourseStartWeekText = "1";
    [ObservableProperty] private string _editCourseEndWeekText = "18";
    [ObservableProperty] private string _editCourseWeekType = "全周";
    [ObservableProperty] private string _editCourseColorHex = "#52C5FF";
    [ObservableProperty] private string _editCourseCustomStartTime = string.Empty;
    [ObservableProperty] private string _editCourseCustomEndTime = string.Empty;
    [ObservableProperty] private bool _isPeriodEditorOpen;
    [ObservableProperty] private bool _isCourseAdvancedOpen;
    [ObservableProperty] private bool _isCourseListEmpty = true;

    // Direct inline edit for left timetable period-time column
    [ObservableProperty] private bool _isEditingSlotTime;
    [ObservableProperty] private int _editingSlotStartPeriod;
    [ObservableProperty] private int _editingSlotEndPeriod;
    [ObservableProperty] private string _editingSlotLabel = string.Empty;
    [ObservableProperty] private string _editingSlotStartTime = string.Empty;
    [ObservableProperty] private string _editingSlotEndTime = string.Empty;

    public bool IsEditingExistingCourse => !string.IsNullOrEmpty(EditingCourseId);
    public string CourseSaveButtonText => IsEditingExistingCourse ? "保存修改" : "添加到课表";
    public string SelectedSlotHeaderText => IsEditingExistingCourse
        ? $"编辑课程 · {CourseDayNames[Math.Clamp(EditCourseDayIndex, 0, 6)]} 第{EditCourseStartPeriodText}-{EditCourseEndPeriodText}节"
        : $"{CourseDayNames[Math.Clamp(EditCourseDayIndex, 0, 6)]} · 第{EditCourseStartPeriodText}-{EditCourseEndPeriodText}节";
    public string CourseRepeatHintText => $"默认每周自动重复（1-{EditSemesterTotalWeeksText}周 · 全周），法定节假日自动停课";

    partial void OnEditCourseDayIndexChanged(int value)
    {
        OnPropertyChanged(nameof(SelectedSlotHeaderText));
        RebuildTimetableGrid();
    }
    partial void OnEditCourseStartPeriodTextChanged(string value) => OnPropertyChanged(nameof(SelectedSlotHeaderText));
    partial void OnEditCourseEndPeriodTextChanged(string value) => OnPropertyChanged(nameof(SelectedSlotHeaderText));
    partial void OnEditSemesterTotalWeeksTextChanged(string value) => OnPropertyChanged(nameof(CourseRepeatHintText));

    // Section 2: Unified Countdowns, Count-ups, Anniversaries & Holidays
    [ObservableProperty] private string _newCountdownTitle = string.Empty;
    [ObservableProperty] private string _newCountdownDateText = DateTime.Today.AddDays(7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    [ObservableProperty] private string _newCountdownType = "倒计时";
    [ObservableProperty] private string _countdownFeedbackText = string.Empty;
    [ObservableProperty] private bool _isCustomCountdownsEmpty = true;

    [ObservableProperty] private string _newSpecialTitle = string.Empty;
    [ObservableProperty] private string _newSpecialMonthText = DateTime.Today.Month.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _newSpecialDayText = DateTime.Today.Day.ToString(CultureInfo.InvariantCulture);
    [ObservableProperty] private string _newSpecialYearText = string.Empty;
    [ObservableProperty] private string _newSpecialCategory = "纪念日";
    [ObservableProperty] private bool _newSpecialRepeatYearly = true;
    [ObservableProperty] private string _specialDateFeedbackText = string.Empty;
    [ObservableProperty] private int _holidayListYear = DateTime.Today.Year;
    [ObservableProperty] private string _holidaySyncStatusText = string.Empty;
    [ObservableProperty] private bool _isSyncingHolidays;

    // Section 3: Module Center
    [ObservableProperty] private bool _enableOverviewTab;
    [ObservableProperty] private bool _enableScheduleTab;
    [ObservableProperty] private bool _enableCoursesTab;
    [ObservableProperty] private bool _enableCountdownTab;
    [ObservableProperty] private bool _enableServerTab;
    [ObservableProperty] private string _modulePresetFeedback = string.Empty;

    // Section 4: Appearance & Desktop Card
    [ObservableProperty] private bool _showDesktopCard;
    [ObservableProperty] private int _selectedGlassThemeIndex; // 0=Dark, 1=Light
    [ObservableProperty] private int _selectedGlassDensityIndex = 1; // 0=Crystal, 1=Balanced, 2=Deep
    [ObservableProperty] private double _glassCornerRadius = 12;
    [ObservableProperty] private double _cardWidth = 368;
    [ObservableProperty] private bool _enableAnimations = true;
    [ObservableProperty] private bool _enableLiveWeatherBackdrop = true;
    [ObservableProperty] private int _selectedWeatherBackdropModeIndex;
    [ObservableProperty] private string _selectedAccentHex = "#52C5FF";

    // Section 6: System & Backup
    [ObservableProperty] private string _hotkeyFeedbackText = string.Empty;
    [ObservableProperty] private string _backupFeedbackText = string.Empty;

    public StudioViewModel(
        ScheduleViewModel scheduleViewModel,
        CourseViewModel courseViewModel,
        CountdownViewModel countdownViewModel,
        SpecialDateStorageService specialDateStorage,
        HolidayService holidayService,
        DesktopWidgetViewModel widgetViewModel,
        MainViewModel mainViewModel,
        ServerViewModel serverViewModel,
        SettingsService settingsService,
        BackupService backupService)
    {
        _scheduleViewModel = scheduleViewModel;
        _courseViewModel = courseViewModel;
        _countdownViewModel = countdownViewModel;
        _specialDateStorage = specialDateStorage;
        _holidayService = holidayService;
        WidgetVm = widgetViewModel;
        MainVm = mainViewModel;
        ServerVm = serverViewModel;
        _settingsService = settingsService;
        _backupService = backupService;

        var today = DateOnly.FromDateTime(DateTime.Today);
        _displayMonth = new DateOnly(today.Year, today.Month, 1);
        _selectedDate = today;

        LoadFromSettings();

        _scheduleViewModel.SchedulesMutated += OnExternalDataChanged;
        _specialDateStorage.SpecialDatesChanged += OnSpecialDatesChanged;
        _courseViewModel.CourseSummaryUpdated += OnExternalCourseSummaryUpdated;
        _courseViewModel.CourseDataChanged += OnExternalCourseDataChanged;
        _settingsService.SettingsChanged += OnExternalSettingsChanged;
        _backupService.BackupImported += OnBackupImported;

        RebuildSpecialDatesList();
        RebuildCustomCountdownsList();
        RebuildCalendarAndSelectedDay();
        RebuildCourseColorSwatches();
        LoadCourseEditorFromStorage();
        RebuildAccentSwatches();
        RebuildOverviewOrderItems();

        _ = EnsureYearHolidaysLoadedAsync(today.Year);
    }

    private void LoadFromSettings()
    {
        var s = _settingsService.Current;
        _suppressModuleSave = true;
        _suppressAppearanceSave = true;
        try
        {
            ShowDesktopCard = s.ShowDesktopWidget;
            EnableOverviewTab = s.EnableOverviewTab;
            EnableScheduleTab = s.EnableScheduleTab;
            EnableCoursesTab = s.EnableCoursesTab;
            EnableCountdownTab = s.EnableCountdownTab;
            EnableServerTab = s.EnableServerTab;

            SelectedGlassThemeIndex = string.Equals(s.GlassTheme, "Light", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
            SelectedGlassDensityIndex = s.GlassOpacityPreset.ToLowerInvariant() switch
            {
                "crystal" => 0,
                "deep" => 2,
                _ => 1
            };
            GlassCornerRadius = s.GlassCornerRadius;
            CardWidth = s.CardWidth;
            EnableAnimations = s.EnableAnimations;
            EnableLiveWeatherBackdrop = s.EnableLiveWeatherBackdrop;
            int modeIdx = Array.FindIndex(WeatherBackdropModeKeys, k => string.Equals(k, s.WeatherBackdropOverride, StringComparison.OrdinalIgnoreCase));
            SelectedWeatherBackdropModeIndex = modeIdx >= 0 ? modeIdx : 0;
            SelectedAccentHex = s.AccentColorHex;
        }
        finally
        {
            _suppressModuleSave = false;
            _suppressAppearanceSave = false;
        }
    }

    private void OnExternalSettingsChanged()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            LoadFromSettings();
            RebuildAccentSwatches();
            RebuildOverviewOrderItems();
            if (!EnableServerTab && ActiveSectionIndex == 5)
            {
                ActiveSectionIndex = 3;
            }
        });
    }

    private void OnBackupImported()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            _scheduleViewModel.ReloadFromStorage();
            _courseViewModel.ReloadFromStorage();
            _countdownViewModel.ReloadFromStorage();
            LoadFromSettings();
            LoadCourseEditorFromStorage();
            RebuildCalendarAndSelectedDay();
            RebuildSpecialDatesList();
            RebuildCustomCountdownsList();
            RebuildAccentSwatches();
            RebuildOverviewOrderItems();
        });
    }

    partial void OnShowDesktopCardChanged(bool value)
    {
        if (_suppressAppearanceSave || _settingsService.Current.ShowDesktopWidget == value) return;
        _settingsService.Current.ShowDesktopWidget = value;
        _settingsService.Save();
        RequestToggleDesktopCardVisibility?.Invoke(value);
    }

    // Module toggle handlers
    private void PersistModuleFlags()
    {
        if (_suppressModuleSave) return;
        var s = _settingsService.Current;
        if (!EnableOverviewTab && !EnableScheduleTab && !EnableCoursesTab && !EnableCountdownTab && !EnableServerTab)
        {
            _suppressModuleSave = true;
            EnableOverviewTab = true;
            _suppressModuleSave = false;
            ModulePresetFeedback = "至少需要保留一个桌面标签页";
        }
        s.EnableOverviewTab = EnableOverviewTab;
        s.EnableScheduleTab = EnableScheduleTab;
        s.EnableCoursesTab = EnableCoursesTab;
        s.EnableCountdownTab = EnableCountdownTab;
        s.EnableServerTab = EnableServerTab;
        _settingsService.Save();
        if (!EnableServerTab && ActiveSectionIndex == 5)
        {
            ActiveSectionIndex = 3;
        }
    }

    partial void OnEnableOverviewTabChanged(bool value) => PersistModuleFlags();
    partial void OnEnableScheduleTabChanged(bool value) => PersistModuleFlags();
    partial void OnEnableCoursesTabChanged(bool value) => PersistModuleFlags();
    partial void OnEnableCountdownTabChanged(bool value) => PersistModuleFlags();
    partial void OnEnableServerTabChanged(bool value) => PersistModuleFlags();

    // Appearance handlers
    private void PersistAppearance()
    {
        if (_suppressAppearanceSave) return;
        var s = _settingsService.Current;
        s.GlassTheme = SelectedGlassThemeIndex == 1 ? "Light" : "Dark";
        s.GlassOpacityPreset = SelectedGlassDensityIndex switch
        {
            0 => "Crystal",
            2 => "Deep",
            _ => "Balanced"
        };
        s.GlassCornerRadius = Math.Round(Math.Clamp(GlassCornerRadius, 8, 18));
        s.CardWidth = Math.Round(Math.Clamp(CardWidth, 340, 420));
        s.EnableAnimations = EnableAnimations;
        s.EnableLiveWeatherBackdrop = EnableLiveWeatherBackdrop;
        s.WeatherBackdropOverride = SelectedWeatherBackdropModeIndex >= 0 && SelectedWeatherBackdropModeIndex < WeatherBackdropModeKeys.Length
            ? WeatherBackdropModeKeys[SelectedWeatherBackdropModeIndex]
            : string.Empty;
        s.AccentColorHex = SelectedAccentHex;
        _settingsService.Save();
    }

    partial void OnSelectedGlassThemeIndexChanged(int value) => PersistAppearance();
    partial void OnSelectedGlassDensityIndexChanged(int value) => PersistAppearance();
    partial void OnGlassCornerRadiusChanged(double value) => PersistAppearance();
    partial void OnCardWidthChanged(double value) => PersistAppearance();
    partial void OnEnableAnimationsChanged(bool value) => PersistAppearance();
    partial void OnEnableLiveWeatherBackdropChanged(bool value) => PersistAppearance();
    partial void OnSelectedWeatherBackdropModeIndexChanged(int value) => PersistAppearance();

    private void RebuildAccentSwatches()
    {
        var presets = new (string Name, string Hex)[]
        {
            ("晴空蓝", "#52C5FF"),
            ("薄荷绿", "#34D399"),
            ("薰衣紫", "#A78BFA"),
            ("琥珀橙", "#FB923C"),
            ("樱花粉", "#F472B6"),
            ("石墨灰", "#94A3B8")
        };
        AccentSwatches.Clear();
        foreach (var (name, hex) in presets)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            AccentSwatches.Add(new AccentSwatchItem
            {
                Name = name,
                Hex = hex,
                Brush = brush,
                IsSelected = string.Equals(SelectedAccentHex, hex, StringComparison.OrdinalIgnoreCase)
            });
        }
    }

    [RelayCommand]
    private void SelectAccentColor(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        SelectedAccentHex = hex;
        PersistAppearance();
        RebuildAccentSwatches();
    }

    // Overview section ordering
    private void RebuildOverviewOrderItems()
    {
        var meta = new Dictionary<string, (string Title, string Desc)>(StringComparer.Ordinal)
        {
            [AppSettings.SectionWeather] = ("实时天气与日期", "气温、天气状态与今日日期"),
            [AppSettings.SectionCourses] = ("今日课程", "当前周次与今日接下来的课程"),
            [AppSettings.SectionTasks] = ("今日重点待办", "最多显示 3 条待办并可直接勾选"),
            [AppSettings.SectionNetworkHoliday] = ("网络与近期节日", "并排显示 Wi-Fi / IP 与最近节日"),
            [AppSettings.SectionCountUps] = ("置顶累计日", "最多固定 2 个累计计时小卡片")
        };
        OverviewOrderItems.Clear();
        foreach (var key in _settingsService.Current.OverviewSectionOrder)
        {
            if (meta.TryGetValue(key, out var m))
            {
                OverviewOrderItems.Add(new OverviewOrderItem { Key = key, Title = m.Title, Description = m.Desc });
            }
        }
    }

    [RelayCommand]
    private void MoveOverviewSectionUp(OverviewOrderItem? item)
    {
        if (item == null) return;
        var list = _settingsService.Current.OverviewSectionOrder;
        int idx = list.IndexOf(item.Key);
        if (idx <= 0) return;
        (list[idx - 1], list[idx]) = (list[idx], list[idx - 1]);
        _settingsService.Save();
        RebuildOverviewOrderItems();
    }

    [RelayCommand]
    private void MoveOverviewSectionDown(OverviewOrderItem? item)
    {
        if (item == null) return;
        var list = _settingsService.Current.OverviewSectionOrder;
        int idx = list.IndexOf(item.Key);
        if (idx < 0 || idx >= list.Count - 1) return;
        (list[idx + 1], list[idx]) = (list[idx], list[idx + 1]);
        _settingsService.Save();
        RebuildOverviewOrderItems();
    }

    // One-click presets inside Module Center
    [RelayCommand]
    private void ApplyPresetMinimal()
    {
        ApplyModulePreset(overview: true, schedule: true, courses: false, countdown: false, server: false,
            weather: true, showCourses: false, tasks: true, network: false, holidays: true, countUps: false);
        ModulePresetFeedback = "已应用「极简日程」预设：仅保留概览与日程";
    }

    [RelayCommand]
    private void ApplyPresetStudent()
    {
        ApplyModulePreset(overview: true, schedule: true, courses: true, countdown: true, server: false,
            weather: true, showCourses: true, tasks: true, network: false, holidays: true, countUps: true);
        ModulePresetFeedback = "已应用「全能学生」预设：开启课表、日程与倒计时";
    }

    [RelayCommand]
    private void ApplyPresetDeveloper()
    {
        ApplyModulePreset(overview: true, schedule: true, courses: true, countdown: true, server: true,
            weather: true, showCourses: true, tasks: true, network: true, holidays: true, countUps: true);
        ModulePresetFeedback = "已应用「开发者 / 服务器」预设：开启全部模块与 SSH 网盘";
    }

    private void ApplyModulePreset(bool overview, bool schedule, bool courses, bool countdown, bool server,
        bool weather, bool showCourses, bool tasks, bool network, bool holidays, bool countUps)
    {
        _suppressModuleSave = true;
        try
        {
            EnableOverviewTab = overview;
            EnableScheduleTab = schedule;
            EnableCoursesTab = courses;
            EnableCountdownTab = countdown;
            EnableServerTab = server;
        }
        finally
        {
            _suppressModuleSave = false;
        }
        var s = _settingsService.Current;
        s.EnableOverviewTab = overview;
        s.EnableScheduleTab = schedule;
        s.EnableCoursesTab = courses;
        s.EnableCountdownTab = countdown;
        s.EnableServerTab = server;
        s.WidgetShowWeather = weather;
        s.WidgetShowCourses = showCourses;
        s.WidgetShowTodayTasks = tasks;
        s.WidgetShowNetwork = network;
        s.WidgetShowHolidays = holidays;
        s.WidgetShowCountUps = countUps;
        _settingsService.Save();
    }

    // Course Schedule CRUD (Xiaomi-style 1-week visual grid)
    private void OnExternalCourseSummaryUpdated()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed)
            {
                CurrentSemesterWeekHint = $"当前：{_courseViewModel.CurrentWeekBadgeText}";
            }
        });
    }

    private void OnExternalCourseDataChanged()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed)
            {
                CurrentSemesterWeekHint = $"当前：{_courseViewModel.CurrentWeekBadgeText}";
                LoadCourseEditorFromStorage();
            }
        });
    }

    private void RebuildCourseColorSwatches()
    {
        CourseColorSwatches.Clear();
        foreach (var hex in CourseColorPresets)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            CourseColorSwatches.Add(new AccentSwatchItem
            {
                Name = hex,
                Hex = hex,
                Brush = brush,
                IsSelected = string.Equals(EditCourseColorHex, hex, StringComparison.OrdinalIgnoreCase)
            });
        }
    }

    private void LoadCourseEditorFromStorage()
    {
        var data = _courseViewModel.GetDataSnapshot();
        EditSemesterName = data.SemesterName;
        EditSemesterStartText = data.SemesterStartDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        EditSemesterTotalWeeksText = data.TotalWeeks.ToString(CultureInfo.InvariantCulture);
        EditSkipLegalHolidays = data.SkipLegalHolidays;
        CurrentSemesterWeekHint = $"当前：{_courseViewModel.CurrentWeekBadgeText}";
        OnPropertyChanged(nameof(CourseRepeatHintText));

        PeriodSlotRows.Clear();
        foreach (var p in data.PeriodSlots.OrderBy(x => x.Index))
        {
            PeriodSlotRows.Add(new StudioPeriodSlotRow
            {
                Index = p.Index,
                StartTime = p.StartTime,
                EndTime = p.EndTime
            });
        }

        BigPeriodTimeRows.Clear();
        for (int slot = 0; slot < 6; slot++)
        {
            int pStart = slot * 2 + 1;
            int pEnd = pStart + 1;
            var sSlot = data.PeriodSlots.FirstOrDefault(p => p.Index == pStart);
            var eSlot = data.PeriodSlots.FirstOrDefault(p => p.Index == pEnd);
            BigPeriodTimeRows.Add(new BigPeriodTimeRow
            {
                StartPeriod = pStart,
                EndPeriod = pEnd,
                StartTime = sSlot?.StartTime ?? "08:00",
                EndTime = eSlot?.EndTime ?? "09:40"
            });
        }

        CourseRows.Clear();
        foreach (var c in data.Courses.OrderBy(x => x.DayOfWeek).ThenBy(x => x.StartPeriod))
        {
            string weekTypeStr = c.WeekType switch
            {
                CourseWeekType.Odd => "单周",
                CourseWeekType.Even => "双周",
                _ => "全周"
            };
            string shortBadge = string.Empty;
            if (c.WeekType == CourseWeekType.Odd) shortBadge = "单周";
            else if (c.WeekType == CourseWeekType.Even) shortBadge = "双周";
            else if (c.StartWeek > 1 || c.EndWeek < data.TotalWeeks) shortBadge = $"{c.StartWeek}-{c.EndWeek}周";

            Color color = Colors.DeepSkyBlue;
            try
            {
                if (ColorConverter.ConvertFromString(c.ColorHex) is Color parsed) color = parsed;
            }
            catch { }
            var brush = new SolidColorBrush(color);
            brush.Freeze();

            CourseRows.Add(new StudioCourseRow
            {
                Id = c.Id,
                Name = c.Name,
                DayOfWeek = c.DayOfWeek,
                DayLabel = CourseDayNames[Math.Clamp(c.DayOfWeek - 1, 0, 6)],
                StartPeriod = c.StartPeriod,
                EndPeriod = c.EndPeriod,
                PeriodRangeText = c.StartPeriod == c.EndPeriod ? $"第{c.StartPeriod}节" : $"{c.StartPeriod}-{c.EndPeriod}节",
                StartWeek = c.StartWeek,
                EndWeek = c.EndWeek,
                WeekType = c.WeekType,
                WeeksText = $"{c.StartWeek}-{c.EndWeek}周 · {weekTypeStr}",
                BadgeText = shortBadge,
                Location = c.Location,
                Teacher = c.Teacher,
                ColorHex = c.ColorHex,
                CustomStartTime = c.CustomStartTime,
                CustomEndTime = c.CustomEndTime,
                ColorBrush = brush
            });
        }
        IsCourseListEmpty = CourseRows.Count == 0;
        RebuildTimetableGrid();
    }

    private void RebuildTimetableGrid()
    {
        var data = _courseViewModel.GetDataSnapshot();
        int selectedDow = Math.Clamp(EditCourseDayIndex + 1, 1, 7);
        int.TryParse(EditCourseStartPeriodText, out int selStartPeriod);

        TimetableRows.Clear();
        for (int slot = 0; slot < 6; slot++)
        {
            int pStart = slot * 2 + 1;
            int pEnd = pStart + 1;
            var startSlotDef = data.PeriodSlots.FirstOrDefault(p => p.Index == pStart);
            var endSlotDef = data.PeriodSlots.FirstOrDefault(p => p.Index == pEnd);
            var cells = new List<TimetableCell>(7);

            for (int dow = 1; dow <= 7; dow++)
            {
                var matching = CourseRows
                    .Where(c => c.DayOfWeek == dow && c.StartPeriod >= pStart && c.StartPeriod <= pEnd)
                    .ToList();

                cells.Add(new TimetableCell
                {
                    DayOfWeek = dow,
                    DefaultStartPeriod = pStart,
                    DefaultEndPeriod = pEnd,
                    IsSelectedSlot = string.IsNullOrEmpty(EditingCourseId) && dow == selectedDow && selStartPeriod >= pStart && selStartPeriod <= pEnd,
                    Courses = matching
                });
            }

            TimetableRows.Add(new TimetableSlotRow
            {
                SlotIndex = slot,
                StartPeriod = pStart,
                EndPeriod = pEnd,
                PeriodLabel = $"{pStart}-{pEnd}节",
                StartTimeText = startSlotDef?.StartTime ?? string.Empty,
                EndTimeText = endSlotDef?.EndTime ?? string.Empty,
                IsEditingTime = IsEditingSlotTime && EditingSlotStartPeriod == pStart,
                Cells = cells
            });
        }
    }

    [RelayCommand]
    private void TogglePeriodEditor() => IsPeriodEditorOpen = !IsPeriodEditorOpen;

    [RelayCommand]
    private void ToggleCourseAdvanced() => IsCourseAdvancedOpen = !IsCourseAdvancedOpen;

    [RelayCommand]
    private void BeginEditSlotTime(TimetableSlotRow? row)
    {
        if (row == null) return;
        EditingSlotStartPeriod = row.StartPeriod;
        EditingSlotEndPeriod = row.EndPeriod;
        EditingSlotLabel = row.PeriodLabel;
        EditingSlotStartTime = row.StartTimeText;
        EditingSlotEndTime = row.EndTimeText;
        IsEditingSlotTime = true;
        RebuildTimetableGrid();
    }

    [RelayCommand]
    private void CancelEditSlotTime()
    {
        IsEditingSlotTime = false;
        RebuildTimetableGrid();
    }

    [RelayCommand]
    private void SaveEditingSlotTime()
    {
        var start = TryParseTime(EditingSlotStartTime);
        var end = TryParseTime(EditingSlotEndTime);
        if (!start.HasValue || !end.HasValue)
        {
            CourseFeedbackText = "时间格式请使用 HH:mm（如 08:30 或 830）";
            return;
        }
        if (end.Value <= start.Value)
        {
            CourseFeedbackText = "下课时间必须晚于上课时间";
            return;
        }

        string normStart = start.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        string normEnd = end.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        _courseViewModel.UpdateBigPeriodTime(EditingSlotStartPeriod, EditingSlotEndPeriod, normStart, normEnd);
        IsEditingSlotTime = false;
        CourseFeedbackText = $"已更新 {EditingSlotLabel} 上课时间：{normStart} - {normEnd}";
        LoadCourseEditorFromStorage();
    }

    [RelayCommand]
    private void SaveAllBigPeriodTimes()
    {
        var normalized = new List<(int StartPeriod, int EndPeriod, string StartTime, string EndTime)>(BigPeriodTimeRows.Count);
        foreach (var row in BigPeriodTimeRows)
        {
            var start = TryParseTime(row.StartTime);
            var end = TryParseTime(row.EndTime);
            if (!start.HasValue || !end.HasValue)
            {
                CourseFeedbackText = $"{row.Label} 时间格式错误，请使用 HH:mm（如 08:30）";
                return;
            }
            if (end.Value <= start.Value)
            {
                CourseFeedbackText = $"{row.Label} 下课时间必须晚于上课时间";
                return;
            }
            normalized.Add((
                row.StartPeriod,
                row.EndPeriod,
                start.Value.ToString("HH:mm", CultureInfo.InvariantCulture),
                end.Value.ToString("HH:mm", CultureInfo.InvariantCulture)));
        }

        _courseViewModel.UpdateAllBigPeriodTimes(normalized);
        IsPeriodEditorOpen = false;
        CourseFeedbackText = "已保存全部大节作息时间";
        LoadCourseEditorFromStorage();
    }

    [RelayCommand]
    private void SelectTimetableSlot(TimetableCell? cell)
    {
        if (cell == null) return;
        EditingCourseId = null;
        EditCourseName = string.Empty;
        EditCourseLocation = string.Empty;
        EditCourseTeacher = string.Empty;
        EditCourseDayIndex = Math.Clamp(cell.DayOfWeek - 1, 0, 6);
        EditCourseStartPeriodText = cell.DefaultStartPeriod.ToString(CultureInfo.InvariantCulture);
        EditCourseEndPeriodText = cell.DefaultEndPeriod.ToString(CultureInfo.InvariantCulture);
        EditCourseStartWeekText = "1";
        EditCourseEndWeekText = EditSemesterTotalWeeksText;
        EditCourseWeekType = "全周";
        EditCourseCustomStartTime = string.Empty;
        EditCourseCustomEndTime = string.Empty;
        OnPropertyChanged(nameof(IsEditingExistingCourse));
        OnPropertyChanged(nameof(CourseSaveButtonText));
        OnPropertyChanged(nameof(SelectedSlotHeaderText));
        RebuildTimetableGrid();
    }

    [RelayCommand]
    private void SaveSemesterSettings()
    {
        if (!DateOnly.TryParse(EditSemesterStartText?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var startDate))
        {
            CourseFeedbackText = "开学日期格式请使用 yyyy-MM-dd，如 2026-09-07";
            return;
        }
        if (!int.TryParse(EditSemesterTotalWeeksText?.Trim(), out int totalWeeks) || totalWeeks is < 1 or > 30)
        {
            CourseFeedbackText = "总周数需在 1 ~ 30 之间";
            return;
        }
        var slots = PeriodSlotRows.Select(p => new PeriodSlot
        {
            Index = p.Index,
            StartTime = p.StartTime?.Trim() ?? "08:00",
            EndTime = p.EndTime?.Trim() ?? "08:45"
        }).ToList();

        _courseViewModel.UpdateSemester(EditSemesterName, startDate, totalWeeks, EditSkipLegalHolidays, slots);
        CourseFeedbackText = $"已保存学期设置：{EditSemesterName}（共 {totalWeeks} 周，自动对齐至周一）";
        LoadCourseEditorFromStorage();
    }

    [RelayCommand]
    private void SaveCourseEntry()
    {
        string name = EditCourseName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            CourseFeedbackText = "请输入课程名称";
            return;
        }

        int totalWeeks = int.TryParse(EditSemesterTotalWeeksText?.Trim(), out int tw) && tw is >= 1 and <= 30 ? tw : 18;
        if (!int.TryParse(EditCourseStartPeriodText?.Trim(), out int sp) ||
            !int.TryParse(EditCourseEndPeriodText?.Trim(), out int ep) ||
            sp is < 1 or > 12 || ep is < 1 or > 12 || ep < sp)
        {
            CourseFeedbackText = "节次范围需在 1 ~ 12 之间，且结束节次不小于开始节次";
            return;
        }

        int sw = 1;
        int ew = totalWeeks;
        var wt = CourseWeekType.All;
        if (IsCourseAdvancedOpen || IsEditingExistingCourse)
        {
            if (!int.TryParse(EditCourseStartWeekText?.Trim(), out sw) ||
                !int.TryParse(EditCourseEndWeekText?.Trim(), out ew) ||
                sw is < 1 or > 30 || ew is < 1 or > 30 || ew < sw)
            {
                CourseFeedbackText = "周次范围需在 1 ~ 30 之间，且结束周不小于开始周";
                return;
            }
            wt = EditCourseWeekType switch
            {
                "单周" => CourseWeekType.Odd,
                "双周" => CourseWeekType.Even,
                _ => CourseWeekType.All
            };
        }

        string customStart = string.Empty;
        string customEnd = string.Empty;
        if (!string.IsNullOrWhiteSpace(EditCourseCustomStartTime))
        {
            var cs = TryParseTime(EditCourseCustomStartTime);
            if (!cs.HasValue)
            {
                CourseFeedbackText = "自定义开始时间格式错误（如 08:30）";
                return;
            }
            customStart = cs.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(EditCourseCustomEndTime))
        {
            var ce = TryParseTime(EditCourseCustomEndTime);
            if (!ce.HasValue)
            {
                CourseFeedbackText = "自定义结束时间格式错误（如 10:10）";
                return;
            }
            customEnd = ce.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
        }

        var entry = new CourseEntry
        {
            Id = string.IsNullOrEmpty(EditingCourseId) ? Guid.NewGuid().ToString("N") : EditingCourseId,
            Name = name,
            Location = EditCourseLocation?.Trim() ?? string.Empty,
            Teacher = EditCourseTeacher?.Trim() ?? string.Empty,
            DayOfWeek = Math.Clamp(EditCourseDayIndex + 1, 1, 7),
            StartPeriod = sp,
            EndPeriod = ep,
            StartWeek = sw,
            EndWeek = ew,
            WeekType = wt,
            ColorHex = string.IsNullOrWhiteSpace(EditCourseColorHex) ? "#52C5FF" : EditCourseColorHex,
            CustomStartTime = customStart,
            CustomEndTime = customEnd
        };

        bool wasEdit = IsEditingExistingCourse;
        _courseViewModel.AddOrUpdateCourse(entry);
        ClearCourseForm();
        CourseFeedbackText = wasEdit ? $"已更新「{name}」" : $"已添加「{name}」，后续周次已自动生成";
        LoadCourseEditorFromStorage();
    }

    [RelayCommand]
    private void EditCourse(StudioCourseRow? row)
    {
        if (row == null) return;
        EditingCourseId = row.Id;
        EditCourseName = row.Name;
        EditCourseLocation = row.Location;
        EditCourseTeacher = row.Teacher;
        EditCourseDayIndex = Math.Clamp(row.DayOfWeek - 1, 0, 6);
        EditCourseStartPeriodText = row.StartPeriod.ToString(CultureInfo.InvariantCulture);
        EditCourseEndPeriodText = row.EndPeriod.ToString(CultureInfo.InvariantCulture);
        EditCourseStartWeekText = row.StartWeek.ToString(CultureInfo.InvariantCulture);
        EditCourseEndWeekText = row.EndWeek.ToString(CultureInfo.InvariantCulture);
        EditCourseWeekType = row.WeekType switch
        {
            CourseWeekType.Odd => "单周",
            CourseWeekType.Even => "双周",
            _ => "全周"
        };
        EditCourseColorHex = row.ColorHex;
        EditCourseCustomStartTime = row.CustomStartTime;
        EditCourseCustomEndTime = row.CustomEndTime;
        RebuildCourseColorSwatches();
        OnPropertyChanged(nameof(IsEditingExistingCourse));
        OnPropertyChanged(nameof(CourseSaveButtonText));
        OnPropertyChanged(nameof(SelectedSlotHeaderText));
        RebuildTimetableGrid();
    }

    [RelayCommand]
    private void ClearCourseForm()
    {
        EditingCourseId = null;
        EditCourseName = string.Empty;
        EditCourseLocation = string.Empty;
        EditCourseTeacher = string.Empty;
        EditCourseCustomStartTime = string.Empty;
        EditCourseCustomEndTime = string.Empty;
        OnPropertyChanged(nameof(IsEditingExistingCourse));
        OnPropertyChanged(nameof(CourseSaveButtonText));
        OnPropertyChanged(nameof(SelectedSlotHeaderText));
        RebuildTimetableGrid();
    }

    [RelayCommand]
    private void DeleteEditingCourse()
    {
        if (!string.IsNullOrEmpty(EditingCourseId))
        {
            DeleteCourse(EditingCourseId);
        }
    }

    [RelayCommand]
    private void DeleteCourse(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _courseViewModel.DeleteCourse(id);
        if (EditingCourseId == id) ClearCourseForm();
        CourseFeedbackText = "已删除课程";
        LoadCourseEditorFromStorage();
    }

    [RelayCommand]
    private void SelectCourseColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            EditCourseColorHex = hex;
            RebuildCourseColorSwatches();
        }
    }

    // Unified Countdown & Count-up CRUD
    private void RebuildCustomCountdownsList()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        string pinnedId = _settingsService.Current.PinnedCountdownId ?? string.Empty;
        CustomCountdowns.Clear();
        foreach (var item in _countdownViewModel.GetCustomItemsSnapshot().OrderBy(x => x.IsCountUp).ThenBy(x => x.TargetDateTime))
        {
            var date = DateOnly.FromDateTime(item.TargetDateTime);
            int diff = date.DayNumber - today.DayNumber;
            string status = item.IsCountUp
                ? (diff <= 0 ? $"已过 {-diff} 天" : $"{diff} 天后开始")
                : (diff >= 0 ? $"剩 {diff} 天" : $"已过 {-diff} 天");
            CustomCountdowns.Add(new StudioCountdownRow
            {
                Id = item.Id,
                Title = item.Title,
                TypeBadge = item.IsCountUp ? "累计日" : "倒计时",
                DateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                StatusText = status,
                IsCountUp = item.IsCountUp,
                IsPinnedToHub = string.Equals(pinnedId, item.Id, StringComparison.Ordinal)
            });
        }
        IsCustomCountdownsEmpty = CustomCountdowns.Count == 0;
    }

    [RelayCommand]
    private void AddCustomCountdown()
    {
        string title = NewCountdownTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            CountdownFeedbackText = "请输入倒计时 / 累计日标题";
            return;
        }
        if (!DateOnly.TryParse(NewCountdownDateText?.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            CountdownFeedbackText = "日期格式请使用 yyyy-MM-dd";
            return;
        }
        bool isCountUp = NewCountdownType == "累计日";
        _countdownViewModel.AddItemExternal(title, date.ToDateTime(TimeOnly.MinValue), hasSpecificTime: false, isCountUp: isCountUp);
        NewCountdownTitle = string.Empty;
        CountdownFeedbackText = $"已添加{(isCountUp ? "累计日" : "倒计时")}「{title}」";
        RebuildCustomCountdownsList();
    }

    [RelayCommand]
    private void DeleteCustomCountdown(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _countdownViewModel.DeleteCustomById(id);
        CountdownFeedbackText = "已删除条目";
        RebuildCustomCountdownsList();
    }

    [RelayCommand]
    private void TogglePinCountdown(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        _countdownViewModel.TogglePinFeaturedById(id);
        RebuildCustomCountdownsList();
    }

    // Calendar & Schedule commands
    [RelayCommand]
    private void ClearCompletedTasks()
    {
        int removed = _scheduleViewModel.ClearCompletedItems();
        CalendarActionFeedback = removed > 0 ? $"已清理 {removed} 条已完成日程" : "暂无已完成日程可清理";
    }

    private void OnExternalDataChanged()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) RebuildCalendarAndSelectedDay();
        });
    }

    private void OnSpecialDatesChanged()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            RebuildSpecialDatesList();
            RebuildCalendarAndSelectedDay();
        });
    }

    private async Task<bool> EnsureYearHolidaysLoadedAsync(int year, bool forceRefresh = false)
    {
        if (_disposed || year is < 1900 or > 2100) return false;
        if (!forceRefresh && _holidayCache.ContainsKey(year))
        {
            if (year == HolidayListYear) RebuildYearHolidaysList();
            return true;
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            bool updatedFromOnline = true;
            List<HolidayEntry> list;
            if (forceRefresh)
            {
                (list, updatedFromOnline) = await _holidayService.RefreshYearHolidaysOnlineAsync(year, cts.Token);
            }
            else
            {
                list = await _holidayService.GetYearHolidaysAsync(year, cts.Token);
            }
            if (_disposed) return false;

            _holidayCache[year] = list;
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher != null)
            {
                await dispatcher.InvokeAsync(() =>
                {
                    if (_disposed) return;
                    RebuildCalendarAndSelectedDay();
                    if (year == HolidayListYear) RebuildYearHolidaysList();
                });
            }
            return updatedFromOnline;
        }
        catch
        {
            return false;
        }
    }

    [RelayCommand]
    private void PrevMonth()
    {
        _displayMonth = _displayMonth.AddMonths(-1);
        RebuildCalendarAndSelectedDay();
        _ = EnsureYearHolidaysLoadedAsync(_displayMonth.Year);
    }

    [RelayCommand]
    private void NextMonth()
    {
        _displayMonth = _displayMonth.AddMonths(1);
        RebuildCalendarAndSelectedDay();
        _ = EnsureYearHolidaysLoadedAsync(_displayMonth.Year);
    }

    [RelayCommand]
    private void JumpToday()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        _displayMonth = new DateOnly(today.Year, today.Month, 1);
        SelectedDate = today;
        RebuildCalendarAndSelectedDay();
        _ = EnsureYearHolidaysLoadedAsync(today.Year);
    }

    [RelayCommand]
    private void SelectDate(StudioCalendarCell? cell)
    {
        if (cell == null) return;
        SelectedDate = cell.Date;
        if (cell.Date.Month != _displayMonth.Month || cell.Date.Year != _displayMonth.Year)
        {
            _displayMonth = new DateOnly(cell.Date.Year, cell.Date.Month, 1);
            _ = EnsureYearHolidaysLoadedAsync(_displayMonth.Year);
        }
        RebuildCalendarAndSelectedDay();
    }

    [RelayCommand]
    private void AddTaskForSelectedDay()
    {
        string title = NewTaskTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title)) return;
        TimeOnly? parsedTime = TryParseTime(NewTaskTimeInput);
        _scheduleViewModel.AddScheduleExternal(title, SelectedDate, parsedTime, NewTaskIsDdl);
        NewTaskTitle = string.Empty;
        NewTaskTimeInput = string.Empty;
        NewTaskIsDdl = false;
    }

    [RelayCommand]
    private void AddSpecialDate()
    {
        string title = NewSpecialTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title)) { SpecialDateFeedbackText = "请输入纪念日或事件名称"; return; }
        if (!int.TryParse(NewSpecialMonthText?.Trim(), out int month) || month is < 1 or > 12) { SpecialDateFeedbackText = "月份需为 1 ~ 12"; return; }
        if (!int.TryParse(NewSpecialDayText?.Trim(), out int day) || day is < 1 or > 31) { SpecialDateFeedbackText = "日期需为 1 ~ 31"; return; }

        int? year = null;
        if (!string.IsNullOrWhiteSpace(NewSpecialYearText))
        {
            if (int.TryParse(NewSpecialYearText.Trim(), out int y) && y is >= 1900 and <= 2100) year = y;
            else { SpecialDateFeedbackText = "年份需在 1900 ~ 2100 之间（或留空）"; return; }
        }
        int maxDay = DateTime.DaysInMonth(year ?? 2000, month);
        if (day > maxDay) { SpecialDateFeedbackText = $"{month} 月最多只有 {maxDay} 天"; return; }

        var items = _specialDateStorage.LoadAll();
        items.Add(new SpecialDateItem
        {
            Title = title,
            Month = month,
            Day = day,
            Year = year,
            Category = string.IsNullOrWhiteSpace(NewSpecialCategory) ? "纪念日" : NewSpecialCategory,
            RepeatYearly = NewSpecialRepeatYearly,
            CreatedAt = DateTime.Now
        });
        _specialDateStorage.SaveAll(items);
        NewSpecialTitle = string.Empty;
        NewSpecialYearText = string.Empty;
        SpecialDateFeedbackText = $"已添加「{title}」，并同步到桌面卡片";
    }

    [RelayCommand]
    private void DeleteSpecialDate(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        var items = _specialDateStorage.LoadAll();
        if (items.RemoveAll(x => x.Id == id) > 0)
        {
            _specialDateStorage.SaveAll(items);
            SpecialDateFeedbackText = "已删除纪念日";
        }
    }

    [RelayCommand]
    private async Task PrevHolidayYearAsync()
    {
        if (HolidayListYear <= 1900) return;
        HolidayListYear--;
        await EnsureYearHolidaysLoadedAsync(HolidayListYear);
        RebuildYearHolidaysList();
    }

    [RelayCommand]
    private async Task NextHolidayYearAsync()
    {
        if (HolidayListYear >= 2100) return;
        HolidayListYear++;
        await EnsureYearHolidaysLoadedAsync(HolidayListYear);
        RebuildYearHolidaysList();
    }

    [RelayCommand]
    private async Task SyncHolidaysOnlineAsync()
    {
        if (IsSyncingHolidays) return;
        IsSyncingHolidays = true;
        HolidaySyncStatusText = $"正在联网同步 {HolidayListYear} 年节假日...";
        try
        {
            bool ok = await EnsureYearHolidaysLoadedAsync(HolidayListYear, forceRefresh: true);
            HolidaySyncStatusText = ok
                ? $"已更新 {HolidayListYear} 年节假日（共 {YearHolidays.Count} 条）"
                : $"联网同步失败，已保留本地缓存（共 {YearHolidays.Count} 条）";
        }
        finally { IsSyncingHolidays = false; }
    }

    [RelayCommand]
    private async Task ApplyWeatherCityAsync() => await WidgetVm.ApplyWeatherCityAsync(WidgetVm.WeatherCityInput);

    [RelayCommand]
    private async Task ResetWeatherCityToAutoAsync() => await WidgetVm.ApplyWeatherCityAsync(string.Empty);

    [RelayCommand]
    private void ResetDesktopCardPosition() => MainVm.TriggerResetWidgetPosition();

    [RelayCommand]
    private void SelectHotkey(string? hotkeyText)
    {
        if (string.IsNullOrWhiteSpace(hotkeyText)) return;
        if (MainVm.TryRebindHotkey(hotkeyText))
        {
            MainVm.UpdateToggleHotkey(hotkeyText);
            HotkeyFeedbackText = $"已切换为 {hotkeyText}";
        }
        else
        {
            bool restored = MainVm.TryRebindHotkey(MainVm.ToggleHotkeyText);
            HotkeyFeedbackText = restored
                ? $"快捷键 {hotkeyText} 已被其他程序占用，已保留 {MainVm.ToggleHotkeyText}"
                : $"快捷键 {hotkeyText} 不可用，且原快捷键恢复失败";
        }
    }

    [RelayCommand]
    private void ToggleStartup(bool enabled) => MainVm.SetStartup(enabled);

    [RelayCommand]
    private void OpenDataDirectory()
    {
        try
        {
            System.IO.Directory.CreateDirectory(AppSettings.AppDataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", AppSettings.AppDataDirectory) { UseShellExecute = true });
        }
        catch { }
    }

    [RelayCommand]
    private void ExportBackup()
    {
        var dialog = new SaveFileDialog
        {
            Title = "导出 MicaDesk 数据备份",
            Filter = "JSON 备份文件 (*.json)|*.json",
            FileName = $"MicaDesk-Backup-{DateTime.Now:yyyyMMdd}.json"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            _backupService.ExportToFile(dialog.FileName);
            BackupFeedbackText = $"已导出备份至：{System.IO.Path.GetFileName(dialog.FileName)}（不含 SSH 凭据）";
        }
        catch (Exception ex)
        {
            BackupFeedbackText = $"导出失败：{ex.Message}";
        }
    }

    [RelayCommand]
    private void ImportBackup()
    {
        var dialog = new OpenFileDialog
        {
            Title = "导入 MicaDesk 数据备份",
            Filter = "JSON 备份文件 (*.json)|*.json"
        };
        if (dialog.ShowDialog() != true) return;
        var (_, msg) = _backupService.ImportFromFile(dialog.FileName);
        BackupFeedbackText = msg;
    }

    private void RebuildCalendarAndSelectedDay()
    {
        MonthTitleText = $"{_displayMonth.Year} 年 {_displayMonth.Month} 月";
        var today = DateOnly.FromDateTime(DateTime.Today);
        var allSchedules = _scheduleViewModel.GetAllItemsSnapshot();
        var customDates = _specialDateStorage.LoadAll();

        var holidayByDate = new Dictionary<DateOnly, HolidayEntry>();
        foreach (var yr in new[] { _displayMonth.Year - 1, _displayMonth.Year, _displayMonth.Year + 1 })
        {
            if (_holidayCache.TryGetValue(yr, out var list))
            {
                foreach (var h in list) holidayByDate[h.Date] = h;
            }
        }

        int offset = ((int)_displayMonth.DayOfWeek + 6) % 7;
        var gridStart = _displayMonth.AddDays(-offset);

        CalendarCells.Clear();
        for (int i = 0; i < 42; i++)
        {
            var date = gridStart.AddDays(i);
            var dayTasks = allSchedules
                .Where(x => x.Date == date)
                .OrderBy(x => x.Done ? 1 : 0)
                .ThenByDescending(x => x.IsDdl)
                .ThenBy(x => x.Time ?? TimeOnly.MaxValue)
                .ToList();

            holidayByDate.TryGetValue(date, out var holiday);
            var specialMatches = customDates.Where(s => DoesSpecialMatchDate(s, date)).Select(s => s.Title).ToList();

            CalendarCells.Add(new StudioCalendarCell
            {
                Date = date,
                IsCurrentMonth = date.Month == _displayMonth.Month && date.Year == _displayMonth.Year,
                IsToday = date == today,
                IsSelected = date == SelectedDate,
                IsWeekend = date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday,
                HolidayBadgeText = holiday == null ? string.Empty : (holiday.IsOffDay ? "休" : "班"),
                IsOffDay = holiday?.IsOffDay == true,
                IsWorkdayAdjustment = holiday?.IsOffDay == false,
                HolidayNameText = holiday?.Name ?? string.Empty,
                SpecialDateTitle = specialMatches.FirstOrDefault() ?? string.Empty,
                PreviewTitles = dayTasks.Take(2).Select(t => t.Done ? $"✓ {t.Title}" : t.Title).ToList(),
                MoreCountText = dayTasks.Count > 2 ? $"+{dayTasks.Count - 2}" : string.Empty
            });
        }

        SelectedDayHeaderText = $"{SelectedDate:M月d日} · {ChineseWeekdays[(int)SelectedDate.DayOfWeek]}";
        if (holidayByDate.TryGetValue(SelectedDate, out var selHoliday))
        {
            SelectedDayHolidayNote = selHoliday.IsOffDay ? $"法定节假日 · {selHoliday.Name}" : $"调休上班 · {selHoliday.Name}";
            HasSelectedDayHolidayNote = true;
        }
        else
        {
            SelectedDayHolidayNote = string.Empty;
            HasSelectedDayHolidayNote = false;
        }

        SelectedDaySpecialDates.Clear();
        foreach (var sp in customDates.Where(s => DoesSpecialMatchDate(s, SelectedDate)))
        {
            SelectedDaySpecialDates.Add($"{sp.Category} · {sp.Title}");
        }
        HasSelectedDaySpecialDates = SelectedDaySpecialDates.Count > 0;

        SelectedDaySchedules.Clear();
        var filtered = allSchedules.Where(x => x.Date == SelectedDate);
        filtered = SelectedDayFilterMode switch
        {
            "仅 DDL" => filtered.Where(x => x.IsDdl),
            "已完成" => filtered.Where(x => x.Done),
            _ => filtered
        };

        foreach (var t in filtered.OrderBy(x => x.Done ? 1 : 0).ThenByDescending(x => x.IsDdl).ThenBy(x => x.Time ?? TimeOnly.MaxValue))
        {
            SelectedDaySchedules.Add(new StudioDayTaskItem(
                t.Done,
                id => _scheduleViewModel.ToggleCompletedById(id),
                id => _scheduleViewModel.DeleteById(id))
            {
                Id = t.Id,
                Title = t.Title,
                IsDdl = t.IsDdl,
                TimeText = t.Time.HasValue ? t.Time.Value.ToString("HH:mm", CultureInfo.InvariantCulture) : "全天"
            });
        }
        IsSelectedDayTasksEmpty = SelectedDaySchedules.Count == 0;
    }

    private void RebuildSpecialDatesList()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var items = _specialDateStorage.LoadAll();
        SpecialDates.Clear();
        var rows = items.Select(item =>
        {
            var next = item.GetNextOccurrence(today);
            int? days = next.HasValue ? next.Value.DayNumber - today.DayNumber : null;
            return (SortKey: days ?? int.MaxValue, Row: new StudioSpecialDateRow
            {
                Id = item.Id,
                Title = item.Title,
                DateText = item.Year.HasValue ? $"{item.Year.Value}-{item.Month:00}-{item.Day:00}" : $"{item.Month:00}月{item.Day:00}日",
                Category = item.Category,
                RepeatText = item.RepeatYearly ? "每年重复" : "单次日期",
                CountdownText = days switch { null => "已过", 0 => "今天", _ => $"剩 {days.Value} 天" },
                IsToday = days == 0
            });
        }).OrderBy(x => x.SortKey);
        foreach (var entry in rows) SpecialDates.Add(entry.Row);
    }

    private void RebuildYearHolidaysList()
    {
        YearHolidays.Clear();
        if (!_holidayCache.TryGetValue(HolidayListYear, out var list)) return;
        foreach (var h in list.OrderBy(x => x.Date))
        {
            YearHolidays.Add(new StudioHolidayRow
            {
                DateText = h.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                WeekdayText = ChineseWeekdays[(int)h.Date.DayOfWeek],
                Name = h.Name,
                TypeBadgeText = h.IsOffDay ? "休" : "班",
                IsOffDay = h.IsOffDay
            });
        }
    }

    private static bool DoesSpecialMatchDate(SpecialDateItem item, DateOnly date)
    {
        if (item.Month != date.Month) return false;
        int safeDay = Math.Min(Math.Clamp(item.Day, 1, 31), DateTime.DaysInMonth(date.Year, date.Month));
        if (safeDay != date.Day) return false;
        if (!item.RepeatYearly && item.Year.HasValue && item.Year.Value != date.Year) return false;
        return true;
    }

    private static TimeOnly? TryParseTime(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        string cleaned = input.Trim().Replace('：', ':');
        if (cleaned.Length == 4 && cleaned.All(char.IsDigit)) cleaned = $"{cleaned[..2]}:{cleaned[2..]}";
        return TimeOnly.TryParseExact(cleaned, ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _scheduleViewModel.SchedulesMutated -= OnExternalDataChanged;
        _specialDateStorage.SpecialDatesChanged -= OnSpecialDatesChanged;
        _courseViewModel.CourseSummaryUpdated -= OnExternalCourseSummaryUpdated;
        _courseViewModel.CourseDataChanged -= OnExternalCourseDataChanged;
        _settingsService.SettingsChanged -= OnExternalSettingsChanged;
        _backupService.BackupImported -= OnBackupImported;
    }
}
