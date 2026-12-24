using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Extensions.DependencyInjection;
using MicaDesk.Helpers;
using MicaDesk.Models;
using MicaDesk.Services;
using MicaDesk.ViewModels;
using MicaDesk.Views;
using Wpf.Ui.Appearance;

namespace MicaDesk;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\MicaDesk_SingleInstance_Mutex";
    private const string WakeUpEventName = @"Local\MicaDesk_WakeUp_Event";
    public static uint ShowExistingInstanceMessage { get; private set; }

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _wakeUpEvent;
    private CancellationTokenSource? _wakeUpCts;
    private ServiceProvider? _serviceProvider;
    private TrayIconService? _trayIconService;
    private ReminderService? _reminderService;
    private FilePreviewService? _filePreviewService;
    private FilePreviewWindow? _filePreviewWindow;
    private DesktopHubWindow? _desktopHubWindow;
    private StudioWindow? _studioWindow;

    private bool _isInitialized;
    private MenuItem? _toggleMenuItem;
    private MenuItem? _studioMenuItem;
    private MenuItem? _showCardMenuItem;
    private MenuItem? _pinMenuItem;
    private MenuItem? _startupMenuItem;
    private MenuItem? _serverSettingsMenuItem;
    private readonly List<MenuItem> _hotkeyMenuItems = [];
    private static readonly string[] HotkeyPresets = ["Alt+Q", "Alt+Space", "Ctrl+Alt+S", "Ctrl+Shift+D"];

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShowExistingInstanceMessage = Win32WindowHelper.RegisterWindowMessage("MicaDesk_ShowExistingInstance");

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(WakeUpEventName, out var existingEvent))
                {
                    existingEvent.Set();
                    existingEvent.Dispose();
                }
            }
            catch
            {
                // Fallback to broadcast
            }

            Win32WindowHelper.PostMessage(
                Win32WindowHelper.HWND_BROADCAST,
                ShowExistingInstanceMessage,
                IntPtr.Zero,
                IntPtr.Zero);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                Directory.CreateDirectory(AppSettings.AppDataDirectory);
                File.AppendAllText(
                    Path.Combine(AppSettings.AppDataDirectory, "error.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {args.Exception}\n\n");
            }
            catch
            {
                // Ignore logging errors
            }

            if (!_isInitialized)
            {
                args.Handled = true;
                ExitApplication();
                return;
            }

            args.Handled = true;
        };

        ApplicationThemeManager.ApplySystemTheme(updateAccent: true);

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        // One-time v2 -> v3 migration: preserve server tab only if already configured
        var settingsService = _serviceProvider.GetRequiredService<SettingsService>();
        var serverStorage = _serviceProvider.GetRequiredService<ServerProfileStorageService>();
        settingsService.EnsureMigrated(serverStorage.LoadPrimary().IsConfigured);

        var mainViewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        var serverViewModel = _serviceProvider.GetRequiredService<ServerViewModel>();
        _filePreviewService = _serviceProvider.GetRequiredService<FilePreviewService>();
        _filePreviewService.CleanupCache();
        _filePreviewWindow = _serviceProvider.GetRequiredService<FilePreviewWindow>();
        _desktopHubWindow = _serviceProvider.GetRequiredService<DesktopHubWindow>();
        _trayIconService = _serviceProvider.GetRequiredService<TrayIconService>();
        _reminderService = _serviceProvider.GetRequiredService<ReminderService>();

        WireWindowsAndTray(mainViewModel, serverViewModel);
        _reminderService.Start();
        StartSingleInstanceWakeListener();

        // Keep HKCU startup path synced if the user moved MicaDesk.exe
        _serviceProvider.GetRequiredService<HotkeyAndStartupService>().RefreshStartupPathIfEnabled();

        // Initialize native HWND & global hotkey immediately before showing
        _desktopHubWindow.InitializeHost();

        // Always show elevated on explicit manual launch so the user sees it immediately;
        // clicking outside or pressing Esc smoothly returns it to the desktop layer (unless pinned).
        _desktopHubWindow.ShowHub(elevate: true);

        _isInitialized = true;
    }

    private Thread? _wakeListenerThread;

    private void StartSingleInstanceWakeListener()
    {
        _wakeUpEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeUpEventName);
        _wakeUpCts = new CancellationTokenSource();
        var token = _wakeUpCts.Token;
        var wakeEvent = _wakeUpEvent;

        _wakeListenerThread = new Thread(() =>
        {
            try
            {
                var handles = new WaitHandle[] { wakeEvent, token.WaitHandle };
                while (!token.IsCancellationRequested)
                {
                    int signaled = WaitHandle.WaitAny(handles);
                    if (signaled == 0 && !token.IsCancellationRequested)
                    {
                        Dispatcher.InvokeAsync(() =>
                        {
                            _desktopHubWindow?.ElevateToFront(activate: true);
                        });
                    }
                }
            }
            catch (ObjectDisposedException) { }
        })
        {
            IsBackground = true,
            Name = "MicaDesk_WakeListener"
        };
        _wakeListenerThread.Start();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ScheduleStorageService>();
        services.AddSingleton<CourseScheduleStorageService>();
        services.AddSingleton<CountdownStorageService>();
        services.AddSingleton<SpecialDateStorageService>();
        services.AddSingleton<BackupService>();
        services.AddSingleton<HolidayService>();
        services.AddSingleton<DesktopInfoService>();
        services.AddSingleton<CredentialVault>();
        services.AddSingleton<ServerProfileStorageService>();
        services.AddSingleton<SshConnectionService>();
        services.AddSingleton<ServerMonitorService>();
        services.AddSingleton<SftpTransferService>();
        services.AddSingleton<FilePreviewService>();
        services.AddSingleton<HotkeyAndStartupService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<ScheduleViewModel>();
        services.AddSingleton<CourseViewModel>();
        services.AddSingleton<ServerViewModel>();
        services.AddSingleton<CountdownViewModel>();
        services.AddSingleton<DesktopWidgetViewModel>();
        services.AddSingleton<ReminderService>();
        services.AddSingleton<FilePreviewWindow>();
        services.AddSingleton<DesktopHubWindow>();
        services.AddTransient<StudioViewModel>();
        services.AddTransient<StudioWindow>();
    }

    private void WireWindowsAndTray(MainViewModel mainViewModel, ServerViewModel serverViewModel)
    {
        if (_desktopHubWindow == null || _trayIconService == null || _filePreviewWindow == null || _reminderService == null)
        {
            return;
        }

        mainViewModel.RequestExpand += () => _desktopHubWindow.ElevateToFront(activate: true);
        mainViewModel.RequestCollapse += () => _desktopHubWindow.ReturnToDesktopBottom();
        mainViewModel.RequestToggle += () => _desktopHubWindow.ToggleElevation();
        mainViewModel.RequestOpenStudio += sectionIndex => OpenOrFocusStudioWindow(sectionIndex);
        mainViewModel.RequestResetWidgetPosition += () => _desktopHubWindow.ResetPosition();
        mainViewModel.RequestRebindHotkey = preset =>
        {
            bool ok = _desktopHubWindow.RebindToggleHotkey(preset);
            if (ok)
            {
                _trayIconService.UpdateTooltip($"MicaDesk 1.0.4 ({preset})");
            }
            return ok;
        };

        serverViewModel.RequestPreviewFile += item =>
        {
            _desktopHubWindow.SetPreviewOpenState(true);
            _filePreviewWindow.ShowPreviewFor(_desktopHubWindow, item);
        };
        _filePreviewWindow.RequestDownloadFile += item =>
        {
            _ = serverViewModel.DownloadItemCommand.ExecuteAsync(item);
        };
        _filePreviewWindow.PreviewClosed += () =>
        {
            _desktopHubWindow.SetPreviewOpenState(false);
            if (!_desktopHubWindow.IsActive)
            {
                _desktopHubWindow.ScheduleDeactivateCheck();
            }
        };
        _desktopHubWindow.RequestClosePreview += () =>
        {
            _filePreviewWindow.HidePreview();
        };
        _desktopHubWindow.HubBoundsChanged += () =>
        {
            _filePreviewWindow.RepositionLeftOf(_desktopHubWindow);
        };

        _reminderService.RequestOpenScheduleTab += () =>
        {
            mainViewModel.ActiveTabIndex = MainViewModel.TabSchedule;
            _desktopHubWindow.ElevateToFront(activate: true);
        };

        var contextMenu = BuildTrayContextMenu(mainViewModel);
        _trayIconService.BeforeMenuOpen += () => SyncTrayMenuState(mainViewModel);
        _trayIconService.LeftClicked += () => _desktopHubWindow.ToggleElevation();
        _trayIconService.Initialize(contextMenu, $"MicaDesk 1.0.4 ({mainViewModel.ToggleHotkeyText})");
    }

    private void OpenOrFocusStudioWindow(int? sectionIndex = null)
    {
        if (_serviceProvider == null) return;

        if (_studioWindow != null)
        {
            if (sectionIndex.HasValue && _studioWindow.DataContext is StudioViewModel existingVm)
            {
                existingVm.ActiveSectionIndex = sectionIndex.Value;
            }
            if (_studioWindow.WindowState == WindowState.Minimized)
            {
                _studioWindow.WindowState = WindowState.Normal;
            }
            _studioWindow.Activate();
            return;
        }

        var studioVm = _serviceProvider.GetRequiredService<StudioViewModel>();
        if (sectionIndex.HasValue)
        {
            studioVm.ActiveSectionIndex = sectionIndex.Value;
        }
        studioVm.RequestToggleDesktopCardVisibility += show =>
        {
            if (_desktopHubWindow == null) return;
            if (show)
            {
                _desktopHubWindow.ShowHub(elevate: false);
            }
            else
            {
                _desktopHubWindow.HideHub();
            }
        };

        var studio = new StudioWindow(studioVm);
        studio.Closed += (_, _) =>
        {
            _studioWindow = null;
        };
        _studioWindow = studio;
        studio.Show();
    }

    private ContextMenu BuildTrayContextMenu(MainViewModel mainViewModel)
    {
        var menu = new ContextMenu();

        _toggleMenuItem = new MenuItem { Header = $"呼出 / 退回桌面卡片 ({mainViewModel.ToggleHotkeyText})" };
        _toggleMenuItem.Click += (_, _) => mainViewModel.TriggerToggleFromExternal();

        _studioMenuItem = new MenuItem { Header = "打开控制中心 (大月历 / 课表 / 外观)" };
        _studioMenuItem.Click += (_, _) => OpenOrFocusStudioWindow();

        _showCardMenuItem = new MenuItem
        {
            Header = "显示桌面卡片",
            IsCheckable = true
        };
        _showCardMenuItem.Click += (_, _) =>
        {
            var settings = _serviceProvider?.GetRequiredService<SettingsService>();
            if (settings == null || _desktopHubWindow == null) return;
            bool show = _showCardMenuItem.IsChecked;
            settings.Current.ShowDesktopWidget = show;
            settings.Save();
            if (show)
            {
                _desktopHubWindow.ShowHub(elevate: false);
            }
            else
            {
                _desktopHubWindow.HideHub();
            }
        };

        _pinMenuItem = new MenuItem
        {
            Header = "始终置顶",
            IsCheckable = true
        };
        _pinMenuItem.Click += (_, _) => mainViewModel.IsPinned = _pinMenuItem.IsChecked;

        _startupMenuItem = new MenuItem
        {
            Header = "开机自动启动",
            IsCheckable = true
        };
        _startupMenuItem.Click += (_, _) => mainViewModel.SetStartup(_startupMenuItem.IsChecked);

        var hotkeyRoot = new MenuItem { Header = "全局快捷键" };
        _hotkeyMenuItems.Clear();
        foreach (var preset in HotkeyPresets)
        {
            var hkItem = new MenuItem
            {
                Header = preset,
                IsCheckable = true,
                Tag = preset
            };
            hkItem.Click += (_, _) =>
            {
                if (mainViewModel.TryRebindHotkey(preset))
                {
                    mainViewModel.UpdateToggleHotkey(preset);
                }
                else
                {
                    mainViewModel.TryRebindHotkey(mainViewModel.ToggleHotkeyText);
                }
            };
            _hotkeyMenuItems.Add(hkItem);
            hotkeyRoot.Items.Add(hkItem);
        }

        _serverSettingsMenuItem = new MenuItem { Header = "服务器与网盘配置" };
        _serverSettingsMenuItem.Click += (_, _) => mainViewModel.TriggerOpenServerSettings();

        var exitItem = new MenuItem { Header = "退出 MicaDesk" };
        exitItem.Click += (_, _) => ExitApplication();

        menu.Items.Add(_toggleMenuItem);
        menu.Items.Add(_studioMenuItem);
        menu.Items.Add(_showCardMenuItem);
        menu.Items.Add(_pinMenuItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(hotkeyRoot);
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(_serverSettingsMenuItem);
        menu.Items.Add(new Separator());
        menu.Items.Add(exitItem);

        return menu;
    }

    private void SyncTrayMenuState(MainViewModel mainViewModel)
    {
        if (_toggleMenuItem != null)
        {
            _toggleMenuItem.Header = mainViewModel.IsElevated && !mainViewModel.IsPinned
                ? $"退回桌面底层 ({mainViewModel.ToggleHotkeyText})"
                : $"呼出桌面卡片 ({mainViewModel.ToggleHotkeyText})";
        }

        if (_showCardMenuItem != null)
        {
            _showCardMenuItem.IsChecked = _desktopHubWindow?.IsVisible ?? false;
        }

        if (_pinMenuItem != null)
        {
            _pinMenuItem.IsChecked = mainViewModel.IsPinned;
        }

        if (_startupMenuItem != null)
        {
            _startupMenuItem.IsChecked = mainViewModel.IsStartupEnabled;
        }

        if (_serverSettingsMenuItem != null)
        {
            var settings = _serviceProvider?.GetService<SettingsService>();
            bool showServer = settings?.Current.EnableServerTab == true;
            _serverSettingsMenuItem.Visibility = showServer ? Visibility.Visible : Visibility.Collapsed;
        }

        foreach (var hkItem in _hotkeyMenuItems)
        {
            hkItem.IsChecked = string.Equals(
                hkItem.Tag as string,
                mainViewModel.ToggleHotkeyText,
                StringComparison.OrdinalIgnoreCase);
        }
    }

    private void ExitApplication()
    {
        _wakeUpCts?.Cancel();
        _wakeListenerThread?.Join(TimeSpan.FromMilliseconds(300));
        _wakeUpEvent?.Dispose();
        _wakeUpCts?.Dispose();
        _reminderService?.Dispose();
        _trayIconService?.Dispose();
        _studioWindow?.Close();
        _filePreviewWindow?.CloseForExit();
        _desktopHubWindow?.CloseForExit();
        _filePreviewService?.CleanupCache();
        _serviceProvider?.Dispose();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _trayIconService?.Dispose();
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
