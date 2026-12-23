using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MicaDesk.Services;

namespace MicaDesk.ViewModels;

public sealed partial class HubTabItem : ObservableObject
{
    public int Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string SymbolName { get; init; } = "Home20";

    [ObservableProperty]
    private bool _isSelected;
}

public partial class MainViewModel : ObservableObject, IDisposable
{
    public const int TabOverview = 0;
    public const int TabSchedule = 1;
    public const int TabCourses = 2;
    public const int TabCountdown = 3;
    public const int TabServer = 4;

    private readonly SettingsService _settingsService;
    private readonly HotkeyAndStartupService _hotkeyAndStartupService;
    private bool _suppressSelfSave;
    private bool _disposed;

    public ObservableCollection<HubTabItem> VisibleTabs { get; } = [];

    public MainViewModel(
        SettingsService settingsService,
        HotkeyAndStartupService hotkeyAndStartupService)
    {
        _settingsService = settingsService;
        _hotkeyAndStartupService = hotkeyAndStartupService;

        _isPinned = _settingsService.Current.IsPinned;
        _isStartupEnabled = _hotkeyAndStartupService.IsStartupEnabled();
        _toggleHotkeyText = _settingsService.Current.ToggleHotkey;
        _statusMetricsText = $"{_toggleHotkeyText} 呼出";

        _activeTabIndex = _settingsService.Current.LastActiveTabIndex is >= 0 and <= 4
            ? _settingsService.Current.LastActiveTabIndex
            : TabOverview;

        RebuildVisibleTabs();
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public event Action? RequestCollapse;
    public event Action? RequestExpand;
    public event Action? RequestToggle;
    public event Action? RequestCancelTransfer;
    public event Action? RequestRefreshServerFromStatusBar;
    public event Action<int?>? RequestOpenStudio;
    public event Action? RequestResetWidgetPosition;
    public event Action? VisibleTabsChanged;
    public Func<string, bool>? RequestRebindHotkey;

    [ObservableProperty]
    private bool _isDrawerOpen;

    [ObservableProperty]
    private bool _isElevated;

    [ObservableProperty]
    private bool _isPinned;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsOverviewTabActive))]
    [NotifyPropertyChangedFor(nameof(IsScheduleTabActive))]
    [NotifyPropertyChangedFor(nameof(IsCoursesTabActive))]
    [NotifyPropertyChangedFor(nameof(IsCountdownTabActive))]
    [NotifyPropertyChangedFor(nameof(IsServerTabActive))]
    [NotifyPropertyChangedFor(nameof(ActiveTabTitle))]
    private int _activeTabIndex;

    [ObservableProperty]
    private bool _isStartupEnabled;

    [ObservableProperty]
    private string _toggleHotkeyText;

    [ObservableProperty]
    private bool _isFileDragOverlayVisible;

    [ObservableProperty]
    private string _statusHostText = "未配置服务器";

    [ObservableProperty]
    private string _statusMetricsText = string.Empty;

    [ObservableProperty]
    private bool _isServerOnline;

    [ObservableProperty]
    private bool _isServerConnecting;

    [ObservableProperty]
    private bool _isServerOfflineError;

    // Shared bottom transfer progress drawer
    [ObservableProperty]
    private bool _isTransferDrawerVisible;

    [ObservableProperty]
    private bool _isTransferActive;

    [ObservableProperty]
    private bool _isTransferUpload = true;

    [ObservableProperty]
    private string _transferTitleText = string.Empty;

    [ObservableProperty]
    private string _transferSpeedText = string.Empty;

    [ObservableProperty]
    private double _transferPercent;

    [ObservableProperty]
    private string _transferPercentText = "0%";

    public bool HasMultipleVisibleTabs => VisibleTabs.Count > 1;
    public bool IsOverviewEnabled => _settingsService.Current.EnableOverviewTab;
    public bool IsScheduleEnabled => _settingsService.Current.EnableScheduleTab;
    public bool IsCoursesEnabled => _settingsService.Current.EnableCoursesTab;
    public bool IsCountdownEnabled => _settingsService.Current.EnableCountdownTab;
    public bool IsServerModuleEnabled => _settingsService.Current.EnableServerTab;

    public int FirstVisibleTabId => VisibleTabs.Count > 0 ? VisibleTabs[0].Id : TabOverview;

    public string ActiveTabTitle => ActiveTabIndex switch
    {
        TabOverview => "概览",
        TabSchedule => "日程",
        TabCourses => "课表",
        TabCountdown => "倒计时",
        TabServer => "服务器",
        _ => "MicaDesk"
    };

    public bool IsOverviewTabActive
    {
        get => ActiveTabIndex == TabOverview;
        set { if (value) ActiveTabIndex = TabOverview; }
    }

    public bool IsScheduleTabActive
    {
        get => ActiveTabIndex == TabSchedule;
        set { if (value) ActiveTabIndex = TabSchedule; }
    }

    public bool IsCoursesTabActive
    {
        get => ActiveTabIndex == TabCourses;
        set { if (value) ActiveTabIndex = TabCourses; }
    }

    public bool IsCountdownTabActive
    {
        get => ActiveTabIndex == TabCountdown;
        set { if (value) ActiveTabIndex = TabCountdown; }
    }

    public bool IsServerTabActive
    {
        get => ActiveTabIndex == TabServer;
        set { if (value) ActiveTabIndex = TabServer; }
    }

    private void OnSettingsChanged()
    {
        if (_disposed || _suppressSelfSave) return;
        System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            OnPropertyChanged(nameof(IsOverviewEnabled));
            OnPropertyChanged(nameof(IsScheduleEnabled));
            OnPropertyChanged(nameof(IsCoursesEnabled));
            OnPropertyChanged(nameof(IsCountdownEnabled));
            OnPropertyChanged(nameof(IsServerModuleEnabled));
            RebuildVisibleTabs();
        });
    }

    public void RebuildVisibleTabs()
    {
        var s = _settingsService.Current;
        var desired = new List<(int Id, string Title, string Icon)>(5);
        if (s.EnableOverviewTab) desired.Add((TabOverview, "概览", "Home20"));
        if (s.EnableScheduleTab) desired.Add((TabSchedule, "日程", "CalendarLtr20"));
        if (s.EnableCoursesTab) desired.Add((TabCourses, "课表", "Book20"));
        if (s.EnableCountdownTab) desired.Add((TabCountdown, "倒计时", "Timer20"));
        if (s.EnableServerTab) desired.Add((TabServer, "服务器", "Cloud20"));

        if (desired.Count == 0)
        {
            desired.Add((TabOverview, "概览", "Home20"));
        }

        bool listChanged = VisibleTabs.Count != desired.Count;
        if (!listChanged)
        {
            for (int i = 0; i < desired.Count; i++)
            {
                if (VisibleTabs[i].Id != desired[i].Id)
                {
                    listChanged = true;
                    break;
                }
            }
        }

        if (listChanged)
        {
            VisibleTabs.Clear();
            foreach (var d in desired)
            {
                VisibleTabs.Add(new HubTabItem
                {
                    Id = d.Id,
                    Title = d.Title,
                    SymbolName = d.Icon,
                    IsSelected = d.Id == ActiveTabIndex
                });
            }
            OnPropertyChanged(nameof(HasMultipleVisibleTabs));
            VisibleTabsChanged?.Invoke();
        }

        if (!desired.Any(d => d.Id == ActiveTabIndex))
        {
            ActiveTabIndex = desired[0].Id;
        }
        else
        {
            SyncTabSelectionFlags();
        }
    }

    private void SyncTabSelectionFlags()
    {
        foreach (var tab in VisibleTabs)
        {
            tab.IsSelected = tab.Id == ActiveTabIndex;
        }
    }

    public int GetTabPosition(int tabId)
    {
        for (int i = 0; i < VisibleTabs.Count; i++)
        {
            if (VisibleTabs[i].Id == tabId) return i;
        }
        return 0;
    }

    [RelayCommand]
    private void SelectTab(HubTabItem? tab)
    {
        if (tab == null) return;
        ActiveTabIndex = tab.Id;
    }

    partial void OnIsPinnedChanged(bool value)
    {
        if (_settingsService.Current.IsPinned == value) return;
        _suppressSelfSave = true;
        try
        {
            _settingsService.Current.IsPinned = value;
            _settingsService.Save();
        }
        finally
        {
            _suppressSelfSave = false;
        }
    }

    partial void OnActiveTabIndexChanged(int value)
    {
        SyncTabSelectionFlags();
        if (_settingsService.Current.LastActiveTabIndex == value) return;
        _suppressSelfSave = true;
        try
        {
            _settingsService.Current.LastActiveTabIndex = value;
            _settingsService.Save();
        }
        finally
        {
            _suppressSelfSave = false;
        }
    }

    [RelayCommand]
    private void TogglePin() => IsPinned = !IsPinned;

    [RelayCommand]
    private void CollapseDrawer() => RequestCollapse?.Invoke();

    [RelayCommand]
    private void OpenStudio() => RequestOpenStudio?.Invoke(null);

    [RelayCommand]
    private void ResetWidgetPosition() => RequestResetWidgetPosition?.Invoke();

    [RelayCommand]
    private void SwitchToServerTab()
    {
        if (!_settingsService.Current.EnableServerTab) return;
        ActiveTabIndex = TabServer;
        if (!IsDrawerOpen)
        {
            RequestExpand?.Invoke();
        }
        RequestRefreshServerFromStatusBar?.Invoke();
    }

    [RelayCommand]
    private void CancelTransfer() => RequestCancelTransfer?.Invoke();

    public void UpdateServerStatusBar(
        string hostText,
        string metricsText,
        bool isOnline,
        bool isConnecting,
        bool isOfflineError)
    {
        StatusHostText = hostText;
        StatusMetricsText = metricsText;
        IsServerOnline = isOnline;
        IsServerConnecting = isConnecting;
        IsServerOfflineError = isOfflineError;
    }

    public void UpdateTransferDrawer(
        bool visible,
        bool active,
        bool isUpload,
        string title,
        string speed,
        double percent)
    {
        IsTransferDrawerVisible = visible;
        IsTransferActive = active;
        IsTransferUpload = isUpload;
        TransferTitleText = title;
        TransferSpeedText = speed;
        TransferPercent = Math.Clamp(percent, 0, 100);
        TransferPercentText = $"{TransferPercent:0}%";
    }

    public void TriggerToggleFromExternal() => RequestToggle?.Invoke();

    public void TriggerOpenServerSettings()
    {
        if (!_settingsService.Current.EnableServerTab)
        {
            _settingsService.Current.EnableServerTab = true;
            _settingsService.Save();
        }
        RequestOpenStudio?.Invoke(5);
    }

    public void TriggerOpenStudio(int? sectionIndex = null) => RequestOpenStudio?.Invoke(sectionIndex);

    public void TriggerResetWidgetPosition() => RequestResetWidgetPosition?.Invoke();

    public bool TryRebindHotkey(string hotkeyText) => RequestRebindHotkey?.Invoke(hotkeyText) ?? false;

    public void SetStartup(bool enabled)
    {
        if (_hotkeyAndStartupService.SetStartupEnabled(enabled))
        {
            IsStartupEnabled = enabled;
        }
        else
        {
            IsStartupEnabled = _hotkeyAndStartupService.IsStartupEnabled();
        }
    }

    public void UpdateToggleHotkey(string newHotkey)
    {
        ToggleHotkeyText = newHotkey;
        _suppressSelfSave = true;
        try
        {
            _settingsService.Current.ToggleHotkey = newHotkey;
            _settingsService.Save();
        }
        finally
        {
            _suppressSelfSave = false;
        }

        if (!IsServerOnline && !IsServerConnecting && !IsServerOfflineError)
        {
            StatusMetricsText = $"{newHotkey} 呼出";
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }
}
