using System.Collections.ObjectModel;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicaDesk.Models;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed partial class WidgetTaskItem : ObservableObject
{
    private readonly Action<WidgetTaskItem> _onComplete;

    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public bool IsDdl { get; init; }
    public bool IsOverdueDdl { get; init; }
    public string TimeText { get; init; } = string.Empty;

    [ObservableProperty]
    private bool _isDone;

    public WidgetTaskItem(Action<WidgetTaskItem> onComplete)
    {
        _onComplete = onComplete;
    }

    partial void OnIsDoneChanged(bool value)
    {
        if (value)
        {
            _onComplete(this);
        }
    }
}

public sealed class PinnedCountUpItem
{
    public string Id { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string DaysNumberText { get; init; } = "0";
    public string UnitLabelText { get; init; } = "天";
    public string SubText { get; init; } = string.Empty;
    public string StartDateText { get; init; } = string.Empty;
    public bool ShowLeftDivider { get; init; }
}

public partial class DesktopWidgetViewModel : ObservableObject, IDisposable
{
    private static readonly string[] ChineseWeekdays =
    [
        "星期日", "星期一", "星期二", "星期三", "星期四", "星期五", "星期六"
    ];

    private readonly SettingsService _settingsService;
    private readonly DesktopInfoService _infoService;
    private readonly HolidayService _holidayService;
    private readonly SpecialDateStorageService _specialDateStorage;
    private readonly CountdownStorageService _countdownStorage;
    private readonly ScheduleViewModel _scheduleViewModel;
    private readonly CourseViewModel _courseViewModel;
    private readonly MainViewModel _mainViewModel;

    private readonly DispatcherTimer _periodicRefreshTimer;
    private readonly object _netLock = new();
    private CancellationTokenSource? _refreshCts;
    private CancellationTokenSource? _netDebounceCts;
    private int _cityGeocodeVersion;
    private int _holidayRefreshVersion;
    private int _copyFeedbackVersion;
    private DateOnly _lastLoadedDate;
    private bool _suppressSelfSettingsSave;
    private volatile bool _disposed;

    public ObservableCollection<UpcomingEventItem> UpcomingEvents { get; } = [];
    public ObservableCollection<WidgetTaskItem> TodayTasks { get; } = [];
    public ObservableCollection<PinnedCountUpItem> PinnedCountUps { get; } = [];
    public ObservableCollection<CountdownItem> AvailableCountUpsToPin { get; } = [];
    public ObservableCollection<CourseDisplayItem> TodayCourseItems => _courseViewModel.TodayCoursesSummary;

    public bool HasTodayCourses => _courseViewModel.HasTodayCourses;
    public bool HasCourseLiveBanner => _courseViewModel.HasLiveBanner;
    public bool IsCourseOngoing => _courseViewModel.IsNextCourseOngoing;
    public string NextCourseBannerText => _courseViewModel.NextCourseHeadline;
    public string NextCourseSubText => _courseViewModel.NextCourseTimingText;
    public string CurrentWeekText => _courseViewModel.CurrentWeekBadgeText;
    public string TodayCoursesCountText => _courseViewModel.TodayCoursesCountText;
    public string TodayCoursesEmptyText => _courseViewModel.IsTodayHoliday
        ? $"{_courseViewModel.TodayHolidayLabel}（自动停课）"
        : "今日无课，享受自由时间";

    [ObservableProperty]
    private UpcomingEventItem? _nearestEvent;

    [ObservableProperty]
    private bool _hasNearestEvent;

    [ObservableProperty]
    private bool _canAddPinnedCountUp = true;

    [ObservableProperty]
    private bool _hasNoPinnedCountUps = true;

    [ObservableProperty]
    private bool _hasAvailableCountUpsToPin;

    [ObservableProperty]
    private bool _isCountUpPickerOpen;

    [ObservableProperty]
    private string _quickCountUpTitle = string.Empty;

    [ObservableProperty]
    private string _quickCountUpDateInput = string.Empty;

    [ObservableProperty]
    private string _quickCountUpError = string.Empty;

    // Hub expansion state (controlled by DesktopHubWindow: compact when resting, full when clicked/invoked)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCoursesCard))]
    [NotifyPropertyChangedFor(nameof(ShowTasksCard))]
    [NotifyPropertyChangedFor(nameof(ShowCountUpsCard))]
    private bool _isHubExpanded;

    // Module visibility toggles synced with settings.json
    [ObservableProperty]
    private bool _showWeather;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCoursesCard))]
    private bool _showCourses;

    [ObservableProperty]
    private bool _showNetwork;

    [ObservableProperty]
    private bool _showHolidays;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowTasksCard))]
    private bool _showTodayTasks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCountUpsCard))]
    private bool _showCountUps;

    public bool ShowCoursesCard => ShowCourses;
    public bool ShowTasksCard => ShowTodayTasks;
    public bool ShowCountUpsCard => ShowCountUps;

    [ObservableProperty]
    private bool _isTopmost;

    [ObservableProperty]
    private bool _isLocked;

    // Date header
    [ObservableProperty]
    private string _todayDateText = string.Empty;

    [ObservableProperty]
    private string _todayWeekdayText = string.Empty;

    // Weather block
    [ObservableProperty]
    private string _temperatureText = "--°";

    [ObservableProperty]
    private string _weatherConditionText = "正在获取天气...";

    [ObservableProperty]
    private string _weatherRangeText = string.Empty;

    [ObservableProperty]
    private string _weatherIconSymbol = "WeatherPartlyCloudyDay20";

    [ObservableProperty]
    private WeatherSceneType _currentWeatherScene = WeatherSceneType.None;

    [ObservableProperty]
    private bool _isWeatherDay = DateTime.Now.Hour is >= 6 and < 19;

    // Network & IP block
    [ObservableProperty]
    private string _networkTypeLabel = "检测网络中...";

    [ObservableProperty]
    private bool _isWifiConnection;

    [ObservableProperty]
    private bool _isProxyEnabled;

    [ObservableProperty]
    private string _localIpText = "--";

    [ObservableProperty]
    private string _publicIpText = "--";

    [ObservableProperty]
    private string _publicLocationText = string.Empty;

    [ObservableProperty]
    private string _copyFeedbackText = string.Empty;

    [ObservableProperty]
    private bool _hasCopyFeedback;

    // Today's tasks block
    [ObservableProperty]
    private bool _hasTodayTasks;

    [ObservableProperty]
    private string _todayPendingCountText = string.Empty;

    [ObservableProperty]
    private bool _isRefreshing;

    [ObservableProperty]
    private string _weatherCityInput = string.Empty;

    [ObservableProperty]
    private string _weatherCityStatusText = string.Empty;

    private bool _pendingRefreshAfterCurrent;

    public DesktopWidgetViewModel(
        SettingsService settingsService,
        DesktopInfoService infoService,
        HolidayService holidayService,
        SpecialDateStorageService specialDateStorage,
        CountdownStorageService countdownStorage,
        ScheduleViewModel scheduleViewModel,
        CourseViewModel courseViewModel,
        MainViewModel mainViewModel)
    {
        _settingsService = settingsService;
        _infoService = infoService;
        _holidayService = holidayService;
        _specialDateStorage = specialDateStorage;
        _countdownStorage = countdownStorage;
        _scheduleViewModel = scheduleViewModel;
        _courseViewModel = courseViewModel;
        _mainViewModel = mainViewModel;

        var s = _settingsService.Current;
        _showWeather = s.WidgetShowWeather;
        _showCourses = s.WidgetShowCourses;
        _showNetwork = s.WidgetShowNetwork;
        _showHolidays = s.WidgetShowHolidays;
        _showTodayTasks = s.WidgetShowTodayTasks;
        _showCountUps = s.WidgetShowCountUps;
        _isTopmost = s.WidgetTopmost;
        _isLocked = s.WidgetLocked;
        _weatherCityInput = s.WeatherCity;
        _weatherCityStatusText = string.IsNullOrWhiteSpace(s.WeatherCity)
            ? "当前：自动 IP 定位"
            : $"当前锁定：{s.WeatherCity}";

        UpdateDateHeader();
        SyncTodayTasks();
        SyncPinnedCountUps();

        _scheduleViewModel.SchedulesMutated += SyncTodayTasks;
        _specialDateStorage.SpecialDatesChanged += OnSpecialDatesChanged;
        _countdownStorage.CountdownsChanged += OnCountdownsChanged;
        _courseViewModel.CourseSummaryUpdated += OnCourseSummaryUpdated;
        _settingsService.SettingsChanged += OnSettingsChanged;
        NetworkChange.NetworkAddressChanged += OnNetworkAddressChanged;

        _periodicRefreshTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMinutes(30)
        };
        _periodicRefreshTimer.Tick += async (_, _) => await RefreshAllAsync();
    }

    private void OnCourseSummaryUpdated()
    {
        OnPropertyChanged(nameof(HasTodayCourses));
        OnPropertyChanged(nameof(HasCourseLiveBanner));
        OnPropertyChanged(nameof(IsCourseOngoing));
        OnPropertyChanged(nameof(NextCourseBannerText));
        OnPropertyChanged(nameof(NextCourseSubText));
        OnPropertyChanged(nameof(CurrentWeekText));
        OnPropertyChanged(nameof(TodayCoursesCountText));
        OnPropertyChanged(nameof(TodayCoursesEmptyText));
        OnPropertyChanged(nameof(ShowCoursesCard));
    }

    private void OnSettingsChanged()
    {
        if (_disposed || _suppressSelfSettingsSave) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            var s = _settingsService.Current;
            _suppressSelfSettingsSave = true;
            try
            {
                ShowWeather = s.WidgetShowWeather;
                ShowCourses = s.WidgetShowCourses;
                ShowNetwork = s.WidgetShowNetwork;
                ShowHolidays = s.WidgetShowHolidays;
                ShowTodayTasks = s.WidgetShowTodayTasks;
                ShowCountUps = s.WidgetShowCountUps;
                IsLocked = s.WidgetLocked;
            }
            finally
            {
                _suppressSelfSettingsSave = false;
            }
        });
    }

    [RelayCommand]
    private void OpenCourses()
    {
        if (_settingsService.Current.EnableCoursesTab)
        {
            _mainViewModel.ActiveTabIndex = MainViewModel.TabCourses;
        }
        else
        {
            _mainViewModel.TriggerOpenStudio(1);
        }
    }

    public event Action<bool>? TopmostChanged;

    private void SaveSettingSilently(Action mutate)
    {
        if (_suppressSelfSettingsSave) return;
        _suppressSelfSettingsSave = true;
        try
        {
            mutate();
            _settingsService.Save();
        }
        finally
        {
            _suppressSelfSettingsSave = false;
        }
    }

    partial void OnShowWeatherChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowWeather == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowWeather = value);
    }

    partial void OnShowCoursesChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowCourses == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowCourses = value);
    }

    partial void OnShowNetworkChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowNetwork == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowNetwork = value);
    }

    partial void OnShowHolidaysChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowHolidays == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowHolidays = value);
    }

    partial void OnShowTodayTasksChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowTodayTasks == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowTodayTasks = value);
    }

    partial void OnShowCountUpsChanged(bool value)
    {
        if (_settingsService.Current.WidgetShowCountUps == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetShowCountUps = value);
    }

    partial void OnIsTopmostChanged(bool value)
    {
        if (_settingsService.Current.WidgetTopmost != value)
        {
            SaveSettingSilently(() => _settingsService.Current.WidgetTopmost = value);
        }
        TopmostChanged?.Invoke(value);
    }

    partial void OnIsLockedChanged(bool value)
    {
        if (_settingsService.Current.WidgetLocked == value) return;
        SaveSettingSilently(() => _settingsService.Current.WidgetLocked = value);
    }

    public void StartUpdates()
    {
        if (_disposed) return;
        if (!_periodicRefreshTimer.IsEnabled)
        {
            _periodicRefreshTimer.Start();
        }
        _ = RefreshAllAsync();
    }

    public void StopUpdates()
    {
        _periodicRefreshTimer.Stop();
        try { _refreshCts?.Cancel(); } catch (ObjectDisposedException) { }
        lock (_netLock)
        {
            try { _netDebounceCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    public async Task<bool> ApplyWeatherCityAsync(string? cityInput)
    {
        if (_disposed) return false;
        int version = ++_cityGeocodeVersion;
        string trimmed = cityInput?.Trim() ?? string.Empty;
        WeatherCityInput = trimmed;

        if (string.IsNullOrWhiteSpace(trimmed))
        {
            _settingsService.Current.WeatherCity = string.Empty;
            _settingsService.Current.CachedWeatherLat = null;
            _settingsService.Current.CachedWeatherLon = null;
            _settingsService.Current.CachedWeatherCityName = string.Empty;
            _settingsService.Save();
            WeatherCityStatusText = "已切换为自动 IP 定位";
            await ForceRefreshAllAsync();
            return true;
        }

        WeatherCityStatusText = $"正在查询「{trimmed}」...";
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var geo = await _infoService.GeocodeCityAsync(trimmed, cts.Token);
            if (_disposed || version != _cityGeocodeVersion) return false;
            if (!geo.HasValue)
            {
                WeatherCityStatusText = $"未找到城市「{trimmed}」，请尝试中文名或拼音（如 上海 / Guangzhou）";
                return false;
            }

            _settingsService.Current.WeatherCity = trimmed;
            _settingsService.Current.CachedWeatherLat = geo.Value.Lat;
            _settingsService.Current.CachedWeatherLon = geo.Value.Lon;
            _settingsService.Current.CachedWeatherCityName = geo.Value.ResolvedName;
            _settingsService.Save();
            string adminSuffix = string.IsNullOrWhiteSpace(geo.Value.AdminText) ||
                                 string.Equals(geo.Value.AdminText, geo.Value.ResolvedName, StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : $"（{geo.Value.AdminText}）";
            WeatherCityStatusText = $"已锁定天气城市：{geo.Value.ResolvedName}{adminSuffix}";
            await ForceRefreshAllAsync();
            return true;
        }
        catch
        {
            if (!_disposed && version == _cityGeocodeVersion)
            {
                WeatherCityStatusText = "查询城市失败，请稍后重试";
            }
            return false;
        }
    }

    private async Task ForceRefreshAllAsync()
    {
        if (IsRefreshing)
        {
            _pendingRefreshAfterCurrent = true;
            _refreshCts?.Cancel();
            for (int i = 0; i < 20 && IsRefreshing; i++)
            {
                await Task.Delay(50);
            }
        }
        await RefreshAllAsync();
    }

    [RelayCommand]
    public async Task RefreshAllAsync()
    {
        if (IsRefreshing || _disposed) return;
        IsRefreshing = true;
        _pendingRefreshAfterCurrent = false;

        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var ct = _refreshCts.Token;

        try
        {
            UpdateDateHeader();
            if (ShowTodayTasks) SyncTodayTasks();
            if (ShowCountUps) SyncPinnedCountUps();

            // Zero-waste: only query holiday service if Holidays widget is enabled
            Task<List<UpcomingEventItem>>? holidaysTask = ShowHolidays
                ? _holidayService.GetUpcomingEventsAsync(
                    DateOnly.FromDateTime(DateTime.Today),
                    _specialDateStorage.LoadAll(),
                    maxCount: 1,
                    ct)
                : null;

            // Zero-waste: skip all network & weather calls if neither widget is enabled
            if (ShowNetwork || ShowWeather)
            {
                if (ShowNetwork)
                {
                    var localNet = await _infoService.GetLocalNetworkSnapshotAsync(ct);
                    NetworkTypeLabel = localNet.NetworkLabel;
                    IsWifiConnection = localNet.IsWifi;
                    IsProxyEnabled = localNet.IsProxyEnabled;
                    LocalIpText = localNet.LocalIp;
                }

                double? lat = _settingsService.Current.CachedWeatherLat;
                double? lon = _settingsService.Current.CachedWeatherLon;
                string city = _settingsService.Current.CachedWeatherCityName;

                bool needPublicIp = ShowNetwork ||
                                    (ShowWeather && string.IsNullOrWhiteSpace(_settingsService.Current.WeatherCity) && (!lat.HasValue || !lon.HasValue));

                if (needPublicIp)
                {
                    var publicInfo = await _infoService.FetchPublicIpAndGeoAsync(ct);
                    if (publicInfo != null)
                    {
                        if (ShowNetwork)
                        {
                            PublicIpText = publicInfo.PublicIp;
                            PublicLocationText = publicInfo.LocationText;
                        }

                        if (string.IsNullOrWhiteSpace(_settingsService.Current.WeatherCity) &&
                            publicInfo.Lat.HasValue && publicInfo.Lon.HasValue)
                        {
                            lat = publicInfo.Lat;
                            lon = publicInfo.Lon;
                            city = publicInfo.CityName;
                            SaveSettingSilently(() =>
                            {
                                _settingsService.Current.CachedWeatherLat = lat;
                                _settingsService.Current.CachedWeatherLon = lon;
                                _settingsService.Current.CachedWeatherCityName = city;
                            });
                        }
                    }
                    else if (ShowNetwork && PublicIpText == "--")
                    {
                        PublicLocationText = "离线";
                    }
                }

                if (ShowWeather)
                {
                    if (!string.IsNullOrWhiteSpace(_settingsService.Current.WeatherCity) &&
                        (!lat.HasValue || !lon.HasValue))
                    {
                        var geo = await _infoService.GeocodeCityAsync(_settingsService.Current.WeatherCity, ct);
                        if (geo.HasValue)
                        {
                            lat = geo.Value.Lat;
                            lon = geo.Value.Lon;
                            city = geo.Value.ResolvedName;
                            SaveSettingSilently(() =>
                            {
                                _settingsService.Current.CachedWeatherLat = lat;
                                _settingsService.Current.CachedWeatherLon = lon;
                                _settingsService.Current.CachedWeatherCityName = city;
                            });
                        }
                    }

                    if (lat.HasValue && lon.HasValue)
                    {
                        var weather = await _infoService.FetchWeatherAsync(lat.Value, lon.Value, city, ct);
                        if (weather != null)
                        {
                            TemperatureText = $"{weather.TempC:0}°";
                            WeatherConditionText = string.IsNullOrWhiteSpace(weather.CityName)
                                ? weather.ConditionText
                                : $"{weather.ConditionText} · {weather.CityName}";
                            WeatherRangeText = $"{weather.MaxC:0}° / {weather.MinC:0}° · 体感 {weather.ApparentC:0}°";
                            WeatherIconSymbol = weather.IconSymbolName;
                            IsWeatherDay = weather.IsDay;
                            CurrentWeatherScene = weather.SceneType;
                        }
                    }
                    else if (TemperatureText == "--°")
                    {
                        WeatherConditionText = "暂无位置信息";
                    }
                }
            }

            if (holidaysTask != null)
            {
                var events = await holidaysTask;
                UpcomingEvents.Clear();
                foreach (var ev in events)
                {
                    UpcomingEvents.Add(ev);
                }
                NearestEvent = events.Count > 0 ? events[0] : null;
                HasNearestEvent = NearestEvent != null;
            }
        }
        catch (OperationCanceledException) { }
        catch { }
        finally
        {
            IsRefreshing = false;
            if (_pendingRefreshAfterCurrent && !_disposed)
            {
                _pendingRefreshAfterCurrent = false;
                _ = RefreshAllAsync();
            }
        }
    }

    [RelayCommand]
    private void CopyIp(string? ipText)
    {
        if (string.IsNullOrWhiteSpace(ipText) || ipText == "--") return;
        try
        {
            Clipboard.SetText(ipText);
            int version = ++_copyFeedbackVersion;
            CopyFeedbackText = $"已复制 {ipText}";
            HasCopyFeedback = true;

            _ = Task.Run(async () =>
            {
                await Task.Delay(1600);
                Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    if (!_disposed && version == _copyFeedbackVersion)
                    {
                        HasCopyFeedback = false;
                    }
                });
            });
        }
        catch { }
    }

    public void SyncTodayTasks()
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var allPending = _scheduleViewModel.GetAllItemsSnapshot()
            .Where(x => !x.Done)
            .ToList();

        var todayPending = allPending.Where(x => x.Date == today).ToList();
        var otherDdls = allPending.Where(x => x.IsDdl && x.Date != today).ToList();

        // Priority: Overdue DDLs -> Today's DDLs -> Today's normal tasks -> Upcoming DDLs (nearest first)
        var displayItems = todayPending
            .Concat(otherDdls)
            .OrderBy(x => x.Date < today ? 0 : (x.Date == today ? (x.IsDdl ? 1 : 2) : 3))
            .ThenBy(x => x.Date)
            .ThenBy(x => x.Time.HasValue ? 0 : 1)
            .ThenBy(x => x.Time ?? TimeOnly.MaxValue)
            .ToList();

        TodayTasks.Clear();
        foreach (var item in displayItems.Take(4))
        {
            int dayDiff = item.Date.DayNumber - today.DayNumber;
            string timeText;
            bool isOverdueDdl = false;
            if (dayDiff < 0)
            {
                isOverdueDdl = true;
                timeText = $"已逾期 {-dayDiff} 天";
            }
            else if (dayDiff == 0)
            {
                timeText = item.Time.HasValue
                    ? item.Time.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                    : (item.IsDdl ? "今天 DDL" : "全天");
            }
            else
            {
                timeText = $"剩 {dayDiff} 天";
            }

            TodayTasks.Add(new WidgetTaskItem(t => _scheduleViewModel.MarkCompletedById(t.Id))
            {
                Id = item.Id,
                Title = item.Title,
                IsDdl = item.IsDdl,
                IsOverdueDdl = isOverdueDdl,
                TimeText = timeText
            });
        }

        HasTodayTasks = TodayTasks.Count > 0;
        int ddlCount = otherDdls.Count + todayPending.Count(x => x.IsDdl);
        TodayPendingCountText = (todayPending.Count, ddlCount) switch
        {
            (> 0, > 0) => $"今日 {todayPending.Count} · DDL {ddlCount}",
            (> 0, 0) => $"今日 {todayPending.Count} 项",
            (0, > 0) => $"近期 {ddlCount} 项 DDL",
            _ => "今日已清空"
        };
        OnPropertyChanged(nameof(ShowTasksCard));
    }

    private void UpdateDateHeader()
    {
        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        _lastLoadedDate = today;
        TodayDateText = now.ToString("M月d日", CultureInfo.InvariantCulture);
        TodayWeekdayText = ChineseWeekdays[(int)now.DayOfWeek];
    }

    private void OnNetworkAddressChanged(object? sender, EventArgs e)
    {
        CancellationToken token;
        lock (_netLock)
        {
            if (_disposed) return;
            _netDebounceCts?.Cancel();
            _netDebounceCts?.Dispose();
            _netDebounceCts = new CancellationTokenSource();
            token = _netDebounceCts.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(2000, token);
                if (!token.IsCancellationRequested && !_disposed)
                {
                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher != null)
                    {
                        await dispatcher.InvokeAsync(async () =>
                        {
                            if (!_disposed)
                            {
                                await RefreshAllAsync();
                            }
                        });
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (ObjectDisposedException) { }
        }, token);
    }

    private void OnSpecialDatesChanged()
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.InvokeAsync(async () =>
        {
            if (!_disposed)
            {
                await RefreshHolidaysOnlyAsync();
            }
        });
    }

    private async Task RefreshHolidaysOnlyAsync()
    {
        if (_disposed) return;
        int version = ++_holidayRefreshVersion;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var events = await _holidayService.GetUpcomingEventsAsync(
                DateOnly.FromDateTime(DateTime.Today),
                _specialDateStorage.LoadAll(),
                maxCount: 1,
                cts.Token);

            if (_disposed || version != _holidayRefreshVersion) return;

            UpcomingEvents.Clear();
            foreach (var ev in events)
            {
                UpcomingEvents.Add(ev);
            }
            NearestEvent = events.Count > 0 ? events[0] : null;
            HasNearestEvent = NearestEvent != null;
        }
        catch { }
    }

    [RelayCommand]
    private void OpenCountUpPicker()
    {
        if (PinnedCountUps.Count >= 2) return;
        RefreshAvailableCountUpsToPin();
        QuickCountUpTitle = string.Empty;
        QuickCountUpDateInput = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        QuickCountUpError = string.Empty;
        IsCountUpPickerOpen = true;
    }

    [RelayCommand]
    private void PinExistingCountUp(CountdownItem? item)
    {
        if (item == null || PinnedCountUps.Count >= 2) return;
        var ids = _settingsService.Current.PinnedCountUpIds ??= [];
        if (!ids.Contains(item.Id))
        {
            ids.Add(item.Id);
            if (ids.Count > 2) ids.RemoveRange(2, ids.Count - 2);
            _settingsService.Save();
        }
        SyncPinnedCountUps();
        IsCountUpPickerOpen = false;
    }

    [RelayCommand]
    private void CreateAndPinCountUp()
    {
        string title = QuickCountUpTitle?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(title))
        {
            QuickCountUpError = "请输入累计日名称";
            return;
        }

        if (!TryParseQuickDate(QuickCountUpDateInput, out var startDate))
        {
            QuickCountUpError = "日期格式如 2024-09-01 或 2024 9 1";
            return;
        }

        var all = _countdownStorage.LoadAll();
        var newItem = new CountdownItem
        {
            Title = title,
            TargetDateTime = startDate.ToDateTime(TimeOnly.MinValue),
            HasSpecificTime = false,
            IsCountUp = true,
            CreatedAt = DateTime.Now
        };
        all.Add(newItem);

        var ids = _settingsService.Current.PinnedCountUpIds ??= [];
        if (ids.Count < 2)
        {
            ids.Add(newItem.Id);
            _settingsService.Save();
        }

        _countdownStorage.SaveAll(all);
        SyncPinnedCountUps();
        QuickCountUpTitle = string.Empty;
        QuickCountUpError = string.Empty;
        IsCountUpPickerOpen = false;
    }

    [RelayCommand]
    private void UnpinCountUp(PinnedCountUpItem? item)
    {
        if (item == null) return;
        var ids = _settingsService.Current.PinnedCountUpIds;
        if (ids != null && ids.Remove(item.Id))
        {
            _settingsService.Save();
            SyncPinnedCountUps();
        }
    }

    public void SyncPinnedCountUps()
    {
        if (_disposed) return;
        if (!_countdownStorage.TryLoadAll(out var loaded))
        {
            // Skip pruning on transient IO/parse failure to avoid permanently wiping user pins
            return;
        }

        var allCountUps = loaded
            .Where(x => x.IsCountUp)
            .ToDictionary(x => x.Id, StringComparer.Ordinal);

        var pinnedIds = _settingsService.Current.PinnedCountUpIds ??= [];
        bool pruned = false;
        for (int i = pinnedIds.Count - 1; i >= 0; i--)
        {
            if (!allCountUps.ContainsKey(pinnedIds[i]))
            {
                pinnedIds.RemoveAt(i);
                pruned = true;
            }
        }
        if (pinnedIds.Count > 2)
        {
            pinnedIds.RemoveRange(2, pinnedIds.Count - 2);
            pruned = true;
        }
        if (pruned)
        {
            _settingsService.Save();
        }

        var now = DateTime.Now;
        var today = DateOnly.FromDateTime(now);
        PinnedCountUps.Clear();
        foreach (var id in pinnedIds)
        {
            if (!allCountUps.TryGetValue(id, out var item)) continue;
            var startDate = DateOnly.FromDateTime(item.TargetDateTime);
            int daysDiff = today.DayNumber - startDate.DayNumber;
            string daysText;
            string unitText;
            string subText;
            if (daysDiff >= 0)
            {
                daysText = daysDiff.ToString(CultureInfo.InvariantCulture);
                unitText = "天";
                subText = FormatShortYmd(startDate, today);
            }
            else
            {
                daysText = (-daysDiff).ToString(CultureInfo.InvariantCulture);
                unitText = "天后开始";
                subText = $"始于 {startDate:yyyy-MM-dd}";
            }

            PinnedCountUps.Add(new PinnedCountUpItem
            {
                Id = item.Id,
                Title = item.Title,
                DaysNumberText = daysText,
                UnitLabelText = unitText,
                SubText = subText,
                StartDateText = $"始于 {startDate:yyyy-MM-dd}",
                ShowLeftDivider = PinnedCountUps.Count > 0
            });
        }

        CanAddPinnedCountUp = PinnedCountUps.Count < 2;
        HasNoPinnedCountUps = PinnedCountUps.Count == 0;
        OnPropertyChanged(nameof(ShowCountUpsCard));
        RefreshAvailableCountUpsToPin();
    }

    private void RefreshAvailableCountUpsToPin()
    {
        var pinnedSet = (_settingsService.Current.PinnedCountUpIds ?? []).ToHashSet(StringComparer.Ordinal);
        AvailableCountUpsToPin.Clear();
        foreach (var item in _countdownStorage.LoadAll().Where(x => x.IsCountUp && !pinnedSet.Contains(x.Id)))
        {
            AvailableCountUpsToPin.Add(item);
        }
        HasAvailableCountUpsToPin = AvailableCountUpsToPin.Count > 0;
    }

    private void OnCountdownsChanged()
    {
        if (_disposed) return;
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed)
            {
                SyncPinnedCountUps();
            }
        });
    }

    private static string FormatShortYmd(DateOnly start, DateOnly end)
    {
        if (end <= start) return "今天开始";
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

        var parts = new List<string>(3);
        if (years > 0) parts.Add($"{years}年");
        if (months > 0) parts.Add($"{months}月");
        if (years == 0 && days > 0) parts.Add($"{days}天");
        return parts.Count > 0 ? $"已过 {string.Join("", parts)}" : $"始于 {start:yyyy-MM-dd}";
    }

    private static bool TryParseQuickDate(string? raw, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string s = raw.Trim();

        if (s.Length == 8 && s.All(char.IsDigit) &&
            int.TryParse(s[..4], out int y8) &&
            int.TryParse(s[4..6], out int m8) &&
            int.TryParse(s[6..8], out int d8))
        {
            try { date = new DateOnly(y8, m8, d8); return true; } catch { return false; }
        }

        string normalized = s.Replace('年', '-').Replace('月', '-').Replace("日", string.Empty)
            .Replace('/', '-').Replace('.', '-').Replace(' ', '-');
        var segs = normalized.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (segs.Length == 3 &&
            int.TryParse(segs[0], out int y) &&
            int.TryParse(segs[1], out int m) &&
            int.TryParse(segs[2], out int d))
        {
            try { date = new DateOnly(y, m, d); return true; } catch { return false; }
        }

        return DateOnly.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _periodicRefreshTimer.Stop();
        _scheduleViewModel.SchedulesMutated -= SyncTodayTasks;
        _specialDateStorage.SpecialDatesChanged -= OnSpecialDatesChanged;
        _countdownStorage.CountdownsChanged -= OnCountdownsChanged;
        _courseViewModel.CourseSummaryUpdated -= OnCourseSummaryUpdated;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        NetworkChange.NetworkAddressChanged -= OnNetworkAddressChanged;
        _refreshCts?.Cancel();
        _refreshCts?.Dispose();
        _refreshCts = null;
        lock (_netLock)
        {
            _netDebounceCts?.Cancel();
            _netDebounceCts?.Dispose();
            _netDebounceCts = null;
        }
    }
}
