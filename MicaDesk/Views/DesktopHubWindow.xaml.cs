using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using MicaDesk.Helpers;
using MicaDesk.Models;
using MicaDesk.Services;
using MicaDesk.ViewModels;

namespace MicaDesk.Views;

public partial class DesktopHubWindow : Window, IPopupGuardHost
{
    private const double OverviewCardHeight = 510;
    private const double UnifiedExpandedMinHeight = 532;
    private const double TopBarExpandedHeight = 32;
    private const double BottomTabBarExpandedHeight = 48;
    private const double OverviewVerticalChromePadding = 20;
    private const double DragThresholdDip = 4.0;
    private const double WeatherIdleDelaySeconds = 20.0;

    private readonly MainViewModel _viewModel;
    private readonly DesktopWidgetViewModel _widgetViewModel;
    private readonly ScheduleViewModel _scheduleViewModel;
    private readonly CourseViewModel _courseViewModel;
    private readonly ServerViewModel _serverViewModel;
    private readonly CountdownViewModel _countdownViewModel;
    private readonly SettingsService _settingsService;
    private readonly HotkeyAndStartupService _hotkeyService;
    private readonly DispatcherTimer _scheduleRefreshTimer;
    private readonly DispatcherTimer _weatherIdleTimer;
    private readonly DispatcherTimer _weatherOcclusionTimer;
    private bool _isSessionLocked;
    private bool _isWeatherIdleElapsed;

    private enum HubVisualState
    {
        Compact,
        Expanding,
        Expanded,
        Collapsing
    }

    private HwndSource? _hwndSource;
    private bool _allowClose;
    private bool _isPointerDownForDrag;
    private bool _isDragging;
    private bool _isPreviewOpen;
    private bool _isExternalDragSession;
    private bool _hasGlassBlur;
    private bool _isTopBarVisible = true;
    private bool _isBottomBarVisible = true;
    private bool _isUserInteracting;
    private bool _wasCompactOnPointerDown;
    private bool _isAwakeningFromClick;
    private bool _suppressDoubleClickToggle;
    private bool _pendingReturnToDesktopBottom;
    private bool _isAutoReturningToOverview;
    private bool _suppressSelfSettingsReload;
    private bool _suppressContentSizeChanged;
    private bool _hasCompletedInitialLoad;
    private long _suppressActivateUntilTick;

    // Single unified transition clock & state machine (replaces competing BeginAnimations + delay timers)
    private HubVisualState _visualState = HubVisualState.Expanded;
    private bool _transitionActive;
    private bool _heightResizeActive;
    private readonly Stopwatch _transitionWatch = new();
    private double _transitionDurationMs = 210.0;
    private double _fadeStartTopBarOp;
    private double _fadeStartBottomBarOp;
    private double _fadeStartDetailOp;
    private double _animStartTopBarH;
    private double _animTargetTopBarH;
    private double _animStartBotBarH;
    private double _animTargetBotBarH;
    private double _animStartDetailScale;
    private double _animTargetDetailScale;
    private double _animStartHeight;
    private double _animTargetHeight;
    private double _animStartTop;
    private double _animTargetTop;
    private double _animCurrentHeight;
    private double _animCurrentTop;
    private double? _preExpandTop;
    private int _lastAnimPxY = int.MinValue;
    private int _lastAnimPxH = int.MinValue;
    private int _lastTabIndexForAnim = -1;
    private double _lastAnimatedTargetHeight;
    private double _cachedUnifiedExpandedHeight = UnifiedExpandedMinHeight;
    private uint _lastGlassTintAbgr;
    private bool _glassVisualInitialized;
    private string _lastAppearanceSignature = string.Empty;
    private readonly DispatcherTimer _deactivateTimer;
    private int _activePopupCount;
    private int _deactivateCheckVersion;
    private Win32WindowHelper.POINT _dragStartCursorPx;
    private double _dragStartLeft;
    private double _dragStartTop;
    private double _lastDraggedLeft;
    private double _lastDraggedTop;
    private bool _dragMoved;

    public event Action? RequestClosePreview;
    public event Action? HubBoundsChanged;
    public event Action? HubHidden;

    public DesktopHubWindow(
        MainViewModel viewModel,
        DesktopWidgetViewModel widgetViewModel,
        ScheduleViewModel scheduleViewModel,
        CourseViewModel courseViewModel,
        ServerViewModel serverViewModel,
        CountdownViewModel countdownViewModel,
        SettingsService settingsService,
        HotkeyAndStartupService hotkeyService)
    {
        InitializeComponent();

        _viewModel = viewModel;
        _widgetViewModel = widgetViewModel;
        _scheduleViewModel = scheduleViewModel;
        _courseViewModel = courseViewModel;
        _serverViewModel = serverViewModel;
        _countdownViewModel = countdownViewModel;
        _settingsService = settingsService;
        _hotkeyService = hotkeyService;

        DataContext = _viewModel;
        OverviewScrollViewer.DataContext = _widgetViewModel;
        ScheduleTabView.DataContext = _scheduleViewModel;
        CourseTabView.DataContext = _courseViewModel;
        CountdownTabView.DataContext = _countdownViewModel;
        ServerTabView.DataContext = _serverViewModel;

        HubContextMenu.Opened += (_, _) =>
        {
            SyncContextMenuChecks();
            BeginPopupGuard();
        };
        HubContextMenu.Closed += (_, _) => EndPopupGuard();

        _deactivateTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(140)
        };
        _deactivateTimer.Tick += OnDeactivateTimerTick;

        Activated += (_, _) =>
        {
            if (!_isTopBarVisible && Environment.TickCount64 < _suppressActivateUntilTick)
            {
                return;
            }
            ++_deactivateCheckVersion;
            _deactivateTimer.Stop();
            _isUserInteracting = true;
            if (!_viewModel.IsPinned && !_viewModel.IsElevated && !_isAwakeningFromClick)
            {
                _viewModel.IsElevated = true;
                Win32WindowHelper.SetDesktopCardZOrderMode(this, elevatedTopmost: true, activate: false);
            }
            UpdateHubChromeVisibility(animate: _hasCompletedInitialLoad);
        };

        PreviewMouseDown += (_, e) =>
        {
            if (!_isTopBarVisible && e.OriginalSource is DependencyObject dep && IsInsideOverviewTaskCheckBox(dep))
            {
                return;
            }
            if (e.ClickCount == 1)
            {
                _wasCompactOnPointerDown = !_widgetViewModel.IsHubExpanded;
                _suppressDoubleClickToggle = !_viewModel.IsPinned && !_viewModel.IsElevated;
            }
            WakeUpForInteraction();
        };

        _viewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MainViewModel.ActiveTabIndex))
            {
                int prevIndex = _lastTabIndexForAnim;
                _lastTabIndexForAnim = _viewModel.ActiveTabIndex;
                CloseAllChildPopups();
                if (_isAutoReturningToOverview)
                {
                    UpdateActiveTabIndicator(animate: false);
                    UpdateHubChromeVisibility(animate: true);
                }
                else
                {
                    UpdateHubChromeVisibility(animate: true);
                    AnimateIncomingTab(prevIndex, _viewModel.ActiveTabIndex);
                    UpdateActiveTabIndicator(animate: true);
                    AnimateHeightForActiveTab();
                }
                SyncActiveTabBackgroundPolling();
                if (_viewModel.IsScheduleTabActive)
                {
                    _scheduleViewModel.RefreshTimeSensitiveViews();
                }
            }
            else if (args.PropertyName == nameof(MainViewModel.IsDrawerOpen))
            {
                SyncActiveTabBackgroundPolling();
            }
            else if (args.PropertyName == nameof(MainViewModel.IsPinned))
            {
                ApplyCurrentZOrder();
            }
            else if (args.PropertyName == nameof(MainViewModel.HasMultipleVisibleTabs))
            {
                UpdateHubChromeVisibility(animate: true);
                UpdateActiveTabIndicator(animate: false);
            }
        };

        _viewModel.VisibleTabsChanged += () =>
        {
            Dispatcher.InvokeAsync(() =>
            {
                UpdateHubChromeVisibility(animate: true);
                UpdateActiveTabIndicator(animate: false);
            }, DispatcherPriority.Loaded);
        };

        _settingsService.SettingsChanged += OnSettingsChanged;

        _scheduleRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(60)
        };
        _scheduleRefreshTimer.Tick += (_, _) =>
        {
            if (_viewModel.IsDrawerOpen && _viewModel.IsScheduleTabActive)
            {
                _scheduleViewModel.RefreshTimeSensitiveViews();
            }
        };

        _weatherIdleTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(WeatherIdleDelaySeconds)
        };
        _weatherIdleTimer.Tick += (_, _) =>
        {
            _weatherIdleTimer.Stop();
            _isWeatherIdleElapsed = true;
            SyncWeatherBackdropLifecycle();
        };

        _weatherOcclusionTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1500)
        };
        _weatherOcclusionTimer.Tick += (_, _) => CheckWeatherBackdropOcclusion();

        _widgetViewModel.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(DesktopWidgetViewModel.CurrentWeatherScene) or nameof(DesktopWidgetViewModel.IsWeatherDay))
            {
                if (WeatherBackdrop.IsActive)
                {
                    WeatherBackdrop.UpdateSceneIfRunning(ResolveEffectiveWeatherScene(), ResolveEffectiveIsDay(), IsLightGlassTheme());
                }
                else
                {
                    SyncWeatherBackdropLifecycle();
                }
            }
        };

        SourceInitialized += OnSourceInitialized;
        Loaded += (_, _) =>
        {
            _lastTabIndexForAnim = _viewModel.ActiveTabIndex;
            if (!_isUserInteracting)
            {
                _isUserInteracting = IsActive;
            }
            ApplyAppearanceFromSettings();
            UpdateHubChromeVisibility(animate: false);
            RestoreSavedPosition();
            ApplyHeightImmediateForActiveTab();
            ApplyCurrentZOrder();
            _hasCompletedInitialLoad = true;
            Dispatcher.InvokeAsync(() =>
            {
                if (!_transitionActive && !_isDragging)
                {
                    ApplyHeightImmediateForActiveTab();
                    UpdateActiveTabIndicator(animate: false);
                }
            }, DispatcherPriority.Loaded);
        };
        StateChanged += OnWindowStateChanged;
        Deactivated += OnWindowDeactivated;
        LocationChanged += (_, _) =>
        {
            if (_isPreviewOpen) HubBoundsChanged?.Invoke();
        };
        SizeChanged += (_, _) =>
        {
            if (_isPreviewOpen) HubBoundsChanged?.Invoke();
        };
        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HideHub();
            }
        };

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch += OnSessionSwitch;
    }

    private void OnSettingsChanged()
    {
        if (_suppressSelfSettingsReload) return;
        Dispatcher.InvokeAsync(() =>
        {
            bool visualChanged = ApplyAppearanceFromSettings();
            SyncActiveTabBackgroundPolling();
            if (WeatherBackdrop.IsActive)
            {
                WeatherBackdrop.UpdateSceneIfRunning(ResolveEffectiveWeatherScene(), ResolveEffectiveIsDay(), IsLightGlassTheme());
            }
            SyncWeatherBackdropLifecycle();
            if (visualChanged && IsLoaded && !_transitionActive && !_isDragging && _viewModel.IsOverviewTabActive)
            {
                AnimateHeightForActiveTab();
            }
        });
    }

    public void InitializeHost()
    {
        var interop = new WindowInteropHelper(this);
        IntPtr hwnd = interop.EnsureHandle();

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);

        ApplyAppearanceFromSettings();
        _hotkeyService.RegisterToggleHotkey(hwnd, _viewModel.ToggleHotkeyText);
    }

    public bool RebindToggleHotkey(string hotkeyText)
    {
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return false;
        return _hotkeyService.RegisterToggleHotkey(hwnd, hotkeyText);
    }

    public void ShowHub(bool elevate)
    {
        _viewModel.IsDrawerOpen = true;
        _viewModel.IsElevated = elevate && !_viewModel.IsPinned;
        _isUserInteracting = elevate;

        ApplyAppearanceFromSettings();
        UpdateHubChromeVisibility(animate: false);
        ApplyHeightImmediateForActiveTab();
        RestoreSavedPosition();

        if (!IsVisible)
        {
            Show();
        }

        ApplyCurrentZOrder();
        UpdateActiveTabIndicator(animate: false);

        if (elevate)
        {
            Win32WindowHelper.BringWindowToFront(this);
        }

        _widgetViewModel.StartUpdates();
        _scheduleRefreshTimer.Start();
        SyncActiveTabBackgroundPolling();
    }

    public void HideHub()
    {
        CloseAllChildPopups();
        _isExternalDragSession = false;
        _viewModel.IsFileDragOverlayVisible = false;
        if (_isPreviewOpen)
        {
            RequestClosePreview?.Invoke();
        }

        _viewModel.IsElevated = false;
        _viewModel.IsDrawerOpen = false;
        _widgetViewModel.StopUpdates();
        _courseViewModel.SetLiveUpdatesActive(false);
        _scheduleRefreshTimer.Stop();
        _deactivateTimer.Stop();
        _weatherIdleTimer.Stop();
        _weatherOcclusionTimer.Stop();
        _isWeatherIdleElapsed = false;
        WeatherBackdrop.StopAndFadeOut(immediate: true);
        StopUnifiedTransition();
        SyncActiveTabBackgroundPolling();
        Hide();

        _settingsService.Current.ShowDesktopWidget = false;
        _settingsService.Save();
        HubHidden?.Invoke();
    }

    private void CloseAllChildPopups()
    {
        _widgetViewModel.IsCountUpPickerOpen = false;
        _scheduleViewModel.ClosePopups();
        _countdownViewModel.IsDatePickerOpen = false;
    }

    public void ElevateToFront(bool activate = true)
    {
        if (!IsVisible)
        {
            _settingsService.Current.ShowDesktopWidget = true;
            _settingsService.Save();
            ShowHub(elevate: true);
            return;
        }

        _viewModel.IsElevated = !_viewModel.IsPinned;
        Win32WindowHelper.SetDesktopCardZOrderMode(this, elevatedTopmost: true, activate: activate);
        if (activate)
        {
            Win32WindowHelper.BringWindowToFront(this);
        }
        SyncActiveTabBackgroundPolling();
    }

    private void WakeUpForInteraction()
    {
        ++_deactivateCheckVersion;
        _deactivateTimer.Stop();
        _isUserInteracting = true;

        bool alreadyElevated = _viewModel.IsPinned || _viewModel.IsElevated;
        if (!alreadyElevated && !_isAwakeningFromClick)
        {
            _isAwakeningFromClick = true;
            try
            {
                ElevateToFront(activate: true);
            }
            finally
            {
                _isAwakeningFromClick = false;
            }
        }

        UpdateHubChromeVisibility(animate: true);
    }

    public void ReturnToDesktopBottom()
    {
        if (_viewModel.IsPinned) return;
        DismissToDesktop(animate: true);
    }

    private void DismissToDesktop(bool animate)
    {
        if (_viewModel.IsPinned) return;
        ++_deactivateCheckVersion;
        _deactivateTimer.Stop();

        if (_isPreviewOpen) RequestClosePreview?.Invoke();
        _isUserInteracting = false;
        CloseAllChildPopups();

        if (_settingsService.Current.EnableOverviewTab && !_viewModel.IsOverviewTabActive)
        {
            _isAutoReturningToOverview = true;
            try
            {
                _viewModel.ActiveTabIndex = MainViewModel.TabOverview;
            }
            finally
            {
                _isAutoReturningToOverview = false;
            }
        }
        else
        {
            UpdateHubChromeVisibility(animate: animate);
        }

        if (animate && _settingsService.Current.EnableAnimations && _transitionActive)
        {
            _pendingReturnToDesktopBottom = true;
        }
        else
        {
            _pendingReturnToDesktopBottom = false;
            _viewModel.IsElevated = false;
            ApplyCurrentZOrder();
        }
    }

    public void ToggleElevation()
    {
        if (!IsVisible)
        {
            ShowHub(elevate: true);
            return;
        }
        if (_viewModel.IsPinned)
        {
            Win32WindowHelper.BringWindowToFront(this);
            return;
        }
        if (_viewModel.IsElevated)
        {
            ReturnToDesktopBottom();
        }
        else
        {
            ElevateToFront(activate: true);
        }
    }

    public void ResetPosition()
    {
        _preExpandTop = null;
        var workArea = Win32WindowHelper.GetPrimaryWorkAreaInDips(this);
        double targetLeft = Math.Max(workArea.Left + 16, workArea.Right - Width - 24);
        double targetTop = workArea.Top + 24;
        Left = targetLeft;
        Top = Math.Clamp(targetTop, workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - Height - 8));

        SaveWidgetPositionSilently();

        if (_isPreviewOpen) HubBoundsChanged?.Invoke();
    }

    private void SaveWidgetPositionSilently()
    {
        _suppressSelfSettingsReload = true;
        try
        {
            _settingsService.Current.WidgetLeft = Math.Round(Left);
            _settingsService.Current.WidgetTop = Math.Round(Top);
            _settingsService.Save();
        }
        finally
        {
            _suppressSelfSettingsReload = false;
        }
    }

    public void SetPreviewOpenState(bool isOpen)
    {
        _isPreviewOpen = isOpen;
        if (isOpen && !_viewModel.IsPinned && !_viewModel.IsElevated)
        {
            _viewModel.IsElevated = true;
            ApplyCurrentZOrder();
        }
    }

    public void BeginPopupGuard()
    {
        _activePopupCount++;
        UpdateHubChromeVisibility(animate: true);
    }

    public void EndPopupGuard()
    {
        _activePopupCount = Math.Max(0, _activePopupCount - 1);
        if (_activePopupCount == 0 && !IsActive && !_isDragging && !_isPreviewOpen)
        {
            ScheduleDeactivateCheck();
        }
        else
        {
            UpdateHubChromeVisibility(animate: true);
        }
    }

    private void OnOverviewCoursesCardClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideInteractiveControl(dep))
        {
            return;
        }
        if (_wasCompactOnPointerDown)
        {
            _wasCompactOnPointerDown = false;
            return;
        }
        _widgetViewModel.OpenCoursesCommand.Execute(null);
        e.Handled = true;
    }

    private void UpdateHubChromeVisibility(bool animate)
    {
        bool shouldShowTop = !_viewModel.IsOverviewTabActive
                             || _isUserInteracting
                             || IsActive
                             || _activePopupCount > 0
                             || _isDragging;
        bool shouldShowBottom = shouldShowTop && _viewModel.HasMultipleVisibleTabs;

        bool changed = shouldShowTop != _isTopBarVisible || shouldShowBottom != _isBottomBarVisible;
        HubVisualState desiredSteady = shouldShowTop ? HubVisualState.Expanded : HubVisualState.Compact;

        if (!changed && _widgetViewModel.IsHubExpanded == shouldShowTop && !(!animate && IsLoaded))
        {
            // Self-heal if anything ever drifted while in steady state
            if (!_transitionActive && _visualState == desiredSteady)
            {
                ApplyChromeSteadyVisuals(shouldShowTop, shouldShowBottom);
            }
            return;
        }

        _isTopBarVisible = shouldShowTop;
        _isBottomBarVisible = shouldShowBottom;

        if (shouldShowTop)
        {
            _pendingReturnToDesktopBottom = false;
            // Immediately pause & fade out live weather when expanding for interaction
            _weatherIdleTimer.Stop();
            _weatherOcclusionTimer.Stop();
            _isWeatherIdleElapsed = false;
            WeatherBackdrop.StopAndFadeOut(immediate: false);
        }

        TopBarBorder.IsHitTestVisible = shouldShowTop;
        BottomTabBarBorder.IsHitTestVisible = shouldShowBottom;

        bool doAnim = animate && IsLoaded && _settingsService.Current.EnableAnimations;
        if (!doAnim)
        {
            StopUnifiedTransition();
            _widgetViewModel.IsHubExpanded = shouldShowTop;
            OverviewScrollViewer.Padding = new Thickness(14, 10, 14, 10);
            TopBarBorder.Height = shouldShowTop ? TopBarExpandedHeight : 0;
            BottomTabBarBorder.Height = shouldShowBottom ? BottomTabBarExpandedHeight : 0;
            ApplyChromeSteadyVisuals(shouldShowTop, shouldShowBottom);
            _visualState = desiredSteady;

            if (IsLoaded)
            {
                ApplyHeightImmediateForActiveTab();
            }
            SyncWeatherBackdropLifecycle();
            return;
        }

        if (!changed) return;

        // Capture actual current chrome visuals BEFORE switching state so rapid reversals never snap
        double curTopOp = TopBarBorder.Opacity;
        double curBotOp = BottomTabBarBorder.Opacity;
        double curDetailOp = WeatherDetailsPanel.Opacity;
        double curTopH = double.IsNaN(TopBarBorder.Height) ? TopBarBorder.ActualHeight : TopBarBorder.Height;
        double curBotH = double.IsNaN(BottomTabBarBorder.Height) ? BottomTabBarBorder.ActualHeight : BottomTabBarBorder.Height;
        double curDetailScale = _visualState == HubVisualState.Compact ? 0.0 : WeatherDetailsScale.ScaleY;

        // Clear any leftover WPF storyboards on chrome elements (unified clock owns them exclusively)
        ClearChromeAnimations();

        _fadeStartTopBarOp = _visualState == HubVisualState.Compact && shouldShowTop ? 0.0 : curTopOp;
        _fadeStartBottomBarOp = _visualState == HubVisualState.Compact && shouldShowTop ? 0.0 : curBotOp;
        _fadeStartDetailOp = _visualState == HubVisualState.Compact && shouldShowTop ? 0.0 : curDetailOp;
        _animStartTopBarH = curTopH;
        _animTargetTopBarH = shouldShowTop ? TopBarExpandedHeight : 0.0;
        _animStartBotBarH = curBotH;
        _animTargetBotBarH = shouldShowBottom ? BottomTabBarExpandedHeight : 0.0;
        _animStartDetailScale = curDetailScale;
        _animTargetDetailScale = shouldShowTop ? 1.0 : 0.0;

        if (shouldShowTop)
        {
            if (_visualState == HubVisualState.Compact && !_preExpandTop.HasValue)
            {
                _preExpandTop = Top;
            }

            // Start opacity at 0.25 from compact so unfolding regions are immediately filled (zero blank-air flash!)
            _fadeStartTopBarOp = _visualState == HubVisualState.Compact ? 0.25 : curTopOp;
            _fadeStartBottomBarOp = _visualState == HubVisualState.Compact ? 0.25 : curBotOp;
            _fadeStartDetailOp = _visualState == HubVisualState.Compact ? 0.25 : curDetailOp;

            TopBarBorder.Opacity = _fadeStartTopBarOp;
            BottomTabBarBorder.Opacity = _fadeStartBottomBarOp;
            SetExpandedDetailsOpacity(_fadeStartDetailOp);

            // Measure exact expanded height with ScaleY=1 without triggering OnOverviewContentSizeChanged re-entrancy
            _suppressContentSizeChanged = true;
            try
            {
                _widgetViewModel.IsHubExpanded = true;
                SetExpandedDetailsScale(1.0);
                if (_viewModel.IsOverviewTabActive)
                {
                    OverviewContentStack.InvalidateMeasure();
                    OverviewContentStack.UpdateLayout();
                }
                PrepareHeightEndpoints();
                SetExpandedDetailsScale(_animStartDetailScale);
            }
            finally
            {
                _suppressContentSizeChanged = false;
            }

            StartUnifiedTransition(HubVisualState.Expanding, durationMs: 200.0);
        }
        else
        {
            // Measure exact compact height with ScaleY=0 without triggering OnOverviewContentSizeChanged re-entrancy
            _suppressContentSizeChanged = true;
            try
            {
                SetExpandedDetailsScale(0.0);
                if (_viewModel.IsOverviewTabActive)
                {
                    OverviewContentStack.InvalidateMeasure();
                    OverviewContentStack.UpdateLayout();
                }
                PrepareHeightEndpoints(desiredTopOverride: _preExpandTop);
                SetExpandedDetailsScale(_animStartDetailScale);
            }
            finally
            {
                _suppressContentSizeChanged = false;
            }

            StartUnifiedTransition(HubVisualState.Collapsing, durationMs: 185.0);
            _heightResizeActive = true;
        }
    }

    private void ClearChromeAnimations()
    {
        TopBarBorder.BeginAnimation(HeightProperty, null);
        TopBarBorder.BeginAnimation(OpacityProperty, null);
        TopBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
        BottomTabBarBorder.BeginAnimation(HeightProperty, null);
        BottomTabBarBorder.BeginAnimation(OpacityProperty, null);
        BottomTabBarTransform.BeginAnimation(TranslateTransform.YProperty, null);
        ContentAreaTransform.BeginAnimation(TranslateTransform.YProperty, null);
        BeginAnimation(HeightProperty, null);
        BeginAnimation(TopProperty, null);
        foreach (var el in GetExpandedDetailElements())
        {
            el.BeginAnimation(OpacityProperty, null);
        }
        OverviewCoursesSection.BeginAnimation(OpacityProperty, null);
        OverviewTasksSection.BeginAnimation(OpacityProperty, null);
        OverviewCountUpsSection.BeginAnimation(OpacityProperty, null);
    }

    private void ApplyChromeSteadyVisuals(bool expanded, bool showBottom)
    {
        ClearChromeAnimations();
        TopBarBorder.Opacity = expanded ? 1.0 : 0.0;
        TopBarTransform.Y = 0;
        BottomTabBarBorder.Opacity = (expanded && showBottom) ? 1.0 : 0.0;
        BottomTabBarTransform.Y = 0;
        ContentAreaTransform.Y = 0;
        SetExpandedDetailsScale(expanded ? 1.0 : 0.0);
        SetExpandedDetailsOpacityImmediate(expanded ? 1.0 : 0.0);
    }

    private void PrepareHeightEndpoints(double? desiredTopOverride = null)
    {
        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(this);
        double curH = _transitionActive && _heightResizeActive ? _animCurrentHeight : (ActualHeight > 0 ? ActualHeight : Height);
        double curT = _transitionActive && _heightResizeActive ? _animCurrentTop : Top;
        double targetH = TargetHeightForCurrentTab();
        double baseTop = desiredTopOverride ?? curT;
        double maxTop = Math.Max(workArea.Top + 8, workArea.Bottom - targetH - 8);
        double targetT = Math.Clamp(baseTop, workArea.Top + 8, maxTop);

        _animStartHeight = curH;
        _animStartTop = curT;
        _animCurrentHeight = curH;
        _animCurrentTop = curT;
        _animTargetHeight = targetH;
        _animTargetTop = targetT;
        _lastAnimatedTargetHeight = targetH;
        _lastAnimPxY = int.MinValue;
        _lastAnimPxH = int.MinValue;
    }

    private void StartUnifiedTransition(HubVisualState state, double durationMs)
    {
        _visualState = state;
        _transitionDurationMs = Math.Max(80.0, durationMs);
        _transitionActive = true;
        _heightResizeActive = state == HubVisualState.Expanding;
        _transitionWatch.Restart();

        CompositionTarget.Rendering -= OnUnifiedTransitionTick;
        CompositionTarget.Rendering += OnUnifiedTransitionTick;
    }

    private void StopUnifiedTransition()
    {
        CompositionTarget.Rendering -= OnUnifiedTransitionTick;
        _transitionWatch.Stop();
        _transitionActive = false;
        _heightResizeActive = false;
    }

    private void CommitTransitionImmediate()
    {
        if (!_transitionActive) return;
        CommitTransitionComplete(expanded: _isTopBarVisible);
    }

    private void OnUnifiedTransitionTick(object? sender, EventArgs e)
    {
        if (!_transitionActive || !IsVisible)
        {
            StopUnifiedTransition();
            return;
        }

        double elapsed = _transitionWatch.Elapsed.TotalMilliseconds;

        if (_visualState == HubVisualState.Expanding)
        {
            // Single continuous smooth unfold: Opacity leads slightly so unfolding areas are never empty air
            double t = Math.Clamp(elapsed / _transitionDurationMs, 0.0, 1.0);
            double ease = EaseOutCubic(t);
            double opEase = EaseOutCubic(Math.Clamp(elapsed / (_transitionDurationMs * 0.65), 0.0, 1.0));

            TopBarBorder.Height = Lerp(_animStartTopBarH, _animTargetTopBarH, ease);
            BottomTabBarBorder.Height = Lerp(_animStartBotBarH, _animTargetBotBarH, ease);
            SetExpandedDetailsScale(Lerp(_animStartDetailScale, _animTargetDetailScale, ease));

            TopBarBorder.Opacity = Lerp(_fadeStartTopBarOp, 1.0, opEase);
            TopBarTransform.Y = 0;

            if (_isBottomBarVisible)
            {
                BottomTabBarBorder.Opacity = Lerp(_fadeStartBottomBarOp, 1.0, opEase);
                BottomTabBarTransform.Y = 0;
            }

            SetExpandedDetailsOpacity(Lerp(_fadeStartDetailOp, 1.0, opEase));

            _animCurrentHeight = _animStartHeight + (_animTargetHeight - _animStartHeight) * ease;
            _animCurrentTop = _animStartTop + (_animTargetTop - _animStartTop) * ease;
            Win32WindowHelper.ResizeWindowFastDips(this, Left, _animCurrentTop, Width, _animCurrentHeight, ref _lastAnimPxY, ref _lastAnimPxH);

            if (t >= 1.0)
            {
                CommitTransitionComplete(expanded: true);
            }
        }
        else if (_visualState == HubVisualState.Collapsing)
        {
            // Single continuous smooth fold: opacity fades in lockstep with height (no early blank-gap flash)
            double t = Math.Clamp(elapsed / _transitionDurationMs, 0.0, 1.0);
            double ease = EaseOutCubic(t);
            double invOp = 1.0 - ease;

            TopBarBorder.Opacity = _fadeStartTopBarOp * invOp;
            BottomTabBarBorder.Opacity = _fadeStartBottomBarOp * invOp;
            SetExpandedDetailsOpacity(_fadeStartDetailOp * invOp);

            TopBarBorder.Height = Lerp(_animStartTopBarH, 0.0, ease);
            BottomTabBarBorder.Height = Lerp(_animStartBotBarH, 0.0, ease);
            SetExpandedDetailsScale(Lerp(_animStartDetailScale, 0.0, ease));

            _animCurrentHeight = _animStartHeight + (_animTargetHeight - _animStartHeight) * ease;
            _animCurrentTop = _animStartTop + (_animTargetTop - _animStartTop) * ease;
            Win32WindowHelper.ResizeWindowFastDips(this, Left, _animCurrentTop, Width, _animCurrentHeight, ref _lastAnimPxY, ref _lastAnimPxH);

            if (t >= 1.0)
            {
                CommitTransitionComplete(expanded: false);
            }
        }
        else
        {
            // Pure height-only transition (e.g. switching between Workspace tabs or content resize)
            double ht = Math.Clamp(elapsed / _transitionDurationMs, 0.0, 1.0);
            double hEase = EaseOutCubic(ht);
            _animCurrentHeight = _animStartHeight + (_animTargetHeight - _animStartHeight) * hEase;
            _animCurrentTop = _animStartTop + (_animTargetTop - _animStartTop) * hEase;
            Win32WindowHelper.ResizeWindowFastDips(this, Left, _animCurrentTop, Width, _animCurrentHeight, ref _lastAnimPxY, ref _lastAnimPxH);

            if (ht >= 1.0)
            {
                CommitTransitionComplete(expanded: _isTopBarVisible);
            }
        }
    }

    private void CommitTransitionComplete(bool expanded)
    {
        StopUnifiedTransition();
        _visualState = expanded ? HubVisualState.Expanded : HubVisualState.Compact;
        _widgetViewModel.IsHubExpanded = expanded;
        TopBarBorder.Height = expanded ? TopBarExpandedHeight : 0;
        BottomTabBarBorder.Height = (expanded && _isBottomBarVisible) ? BottomTabBarExpandedHeight : 0;
        OverviewScrollViewer.Padding = new Thickness(14, 10, 14, 10);
        ApplyChromeSteadyVisuals(expanded, _isBottomBarVisible);

        if (_viewModel.IsOverviewTabActive)
        {
            OverviewContentStack.InvalidateMeasure();
            OverviewContentStack.UpdateLayout();
        }

        // Single atomic final snap so WPF Height/Top and Win32 HWND match with zero bounce
        double finalHeight = TargetHeightForCurrentTab();
        _lastAnimatedTargetHeight = finalHeight;
        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(this);
        double desiredTop = (!expanded && _preExpandTop.HasValue) ? _preExpandTop.Value : Top;
        double maxTop = Math.Max(workArea.Top + 8, workArea.Bottom - finalHeight - 8);
        double finalTop = Math.Clamp(desiredTop, workArea.Top + 8, maxTop);
        double maxLeft = Math.Max(workArea.Left + 8, workArea.Right - Width - 8);
        double finalLeft = Math.Clamp(Left, workArea.Left + 8, maxLeft);

        if (!expanded)
        {
            _preExpandTop = null;
        }

        _lastAnimPxY = int.MinValue;
        _lastAnimPxH = int.MinValue;
        Win32WindowHelper.ResizeWindowFastDips(this, finalLeft, finalTop, Width, finalHeight, ref _lastAnimPxY, ref _lastAnimPxH);
        if (Math.Abs(Height - finalHeight) > 0.5) Height = finalHeight;
        if (Math.Abs(Top - finalTop) > 0.5) Top = finalTop;
        if (Math.Abs(Left - finalLeft) > 0.5) Left = finalLeft;

        if (_isPreviewOpen) HubBoundsChanged?.Invoke();

        FlushPendingReturnToDesktopBottom();
        SyncWeatherBackdropLifecycle();
    }

    private static double EaseOutCubic(double t) => 1.0 - Math.Pow(1.0 - t, 3.0);
    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    private UIElement[] GetExpandedDetailElements() =>
    [
        WeatherDetailsPanel,
        WeatherRefreshButton,
        CoursesHeaderGrid,
        TasksHeaderGrid,
        HolidayHeaderPanel,
        CountUpsHeaderGrid
    ];

    private void SetExpandedDetailsScale(double scaleY)
    {
        double clamped = Math.Clamp(scaleY, 0.0, 1.0);
        WeatherDetailsScale.ScaleY = clamped;
        WeatherRefreshScale.ScaleY = clamped;
        CoursesHeaderScale.ScaleY = clamped;
        TasksHeaderScale.ScaleY = clamped;
        HolidayHeaderScale.ScaleY = clamped;
        CountUpsHeaderScale.ScaleY = clamped;
    }

    private void SetExpandedDetailsOpacity(double opacity)
    {
        double clamped = Math.Clamp(opacity, 0.0, 1.0);
        WeatherDetailsPanel.Opacity = clamped;
        WeatherRefreshButton.Opacity = clamped * 0.68;
        CoursesHeaderGrid.Opacity = clamped;
        TasksHeaderGrid.Opacity = clamped;
        HolidayHeaderPanel.Opacity = clamped;
        CountUpsHeaderGrid.Opacity = clamped;
    }

    private void SetExpandedDetailsOpacityImmediate(double opacity)
    {
        foreach (var el in GetExpandedDetailElements())
        {
            el.BeginAnimation(OpacityProperty, null);
        }
        SetExpandedDetailsOpacity(opacity);
        OverviewCoursesSection.BeginAnimation(OpacityProperty, null);
        OverviewCoursesSection.Opacity = 1.0;
        OverviewTasksSection.BeginAnimation(OpacityProperty, null);
        OverviewTasksSection.Opacity = 1.0;
        OverviewCountUpsSection.BeginAnimation(OpacityProperty, null);
        OverviewCountUpsSection.Opacity = 1.0;
    }

    private static void AnimateDouble(IAnimatable target, DependencyProperty prop, double from, double to, TimeSpan duration, IEasingFunction easing)
    {
        var anim = new DoubleAnimation(from, to, duration) { EasingFunction = easing };
        target.BeginAnimation(prop, anim);
    }

    private void AnimateIncomingTab(int prevTabId, int newTabId)
    {
        if (!IsLoaded || !_settingsService.Current.EnableAnimations) return;

        FrameworkElement? incoming = newTabId switch
        {
            MainViewModel.TabOverview => Tab0Panel,
            MainViewModel.TabSchedule => Tab1Panel,
            MainViewModel.TabCourses => Tab2Panel,
            MainViewModel.TabCountdown => Tab3Panel,
            MainViewModel.TabServer => Tab4Panel,
            _ => Tab0Panel
        };
        if (incoming == null) return;

        int prevPos = _viewModel.GetTabPosition(prevTabId);
        int newPos = _viewModel.GetTabPosition(newTabId);
        double fromX = newPos >= prevPos ? 14 : -14;

        if (incoming.RenderTransform is not TranslateTransform tt)
        {
            tt = new TranslateTransform();
            incoming.RenderTransform = tt;
        }

        var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(180);

        AnimateDouble(incoming, OpacityProperty, 0.0, 1.0, dur, ease);
        AnimateDouble(tt, TranslateTransform.XProperty, fromX, 0.0, dur, ease);
    }

    private void OnBottomTabBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
        {
            UpdateActiveTabIndicator(animate: false);
        }
    }

    private void UpdateActiveTabIndicator(bool animate)
    {
        int count = _viewModel.VisibleTabs.Count;
        if (count <= 0 || BottomTabTrack.ActualWidth <= 0)
        {
            ActiveTabIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        ActiveTabIndicator.Visibility = Visibility.Visible;
        double slotWidth = BottomTabTrack.ActualWidth / count;
        double pillWidth = Math.Max(28, slotWidth);
        int activePos = _viewModel.GetTabPosition(_viewModel.ActiveTabIndex);
        double targetX = activePos * slotWidth;

        ActiveTabIndicator.Width = pillWidth;

        if (!animate || !IsLoaded || !_settingsService.Current.EnableAnimations)
        {
            ActiveTabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, null);
            ActiveTabIndicatorTransform.X = targetX;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = TimeSpan.FromMilliseconds(240);
        var xAnim = new DoubleAnimation(targetX, dur) { EasingFunction = ease };
        ActiveTabIndicatorTransform.BeginAnimation(TranslateTransform.XProperty, xAnim);
    }

    private void OnOverviewContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!IsLoaded || !_viewModel.IsOverviewTabActive || _isDragging || _transitionActive || _suppressContentSizeChanged) return;
        double target = TargetHeightForCurrentTab();
        if (Math.Abs(target - Height) > 1.5)
        {
            if (_hasCompletedInitialLoad && _settingsService.Current.EnableAnimations)
            {
                AnimateHeightForActiveTab();
            }
            else
            {
                ApplyHeightImmediateForActiveTab();
            }
        }
    }

    private void OnOverviewPopupOpened(object? sender, EventArgs e) => BeginPopupGuard();
    private void OnOverviewPopupClosed(object? sender, EventArgs e) => EndPopupGuard();

    private void OnQuickCountUpKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            _widgetViewModel.CreateAndPinCountUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            _widgetViewModel.IsCountUpPickerOpen = false;
            e.Handled = true;
        }
    }

    public void CloseForExit()
    {
        _allowClose = true;
        _deactivateTimer.Stop();
        StopUnifiedTransition();
        _widgetViewModel.StopUpdates();
        _courseViewModel.SetLiveUpdatesActive(false);
        _scheduleRefreshTimer.Stop();
        _weatherIdleTimer.Stop();
        _weatherOcclusionTimer.Stop();
        WeatherBackdrop.StopAndFadeOut(immediate: true);
        _serverViewModel.SetMonitoringActive(false);
        _countdownViewModel.SetLiveTickActive(false);
        _hotkeyService.UnregisterToggleHotkey();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        _hwndSource?.RemoveHook(WndProc);
        Close();
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (_hwndSource == null)
        {
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(WndProc);
        }

        ApplyAppearanceFromSettings();
        ApplyCurrentZOrder();
    }

    private bool ApplyAppearanceFromSettings()
    {
        var s = _settingsService.Current;
        string signature = $"{s.GlassTheme}|{s.GlassOpacityPreset}|{s.AccentColorHex}|{s.CardWidth:0.#}|{string.Join(",", s.OverviewSectionOrder)}|{s.WidgetShowWeather}|{s.WidgetShowCourses}|{s.WidgetShowTodayTasks}|{s.WidgetShowNetwork}|{s.WidgetShowHolidays}|{s.WidgetShowCountUps}|{s.EnableLiveWeatherBackdrop}|{s.WeatherBackdropOverride}";
        if (_glassVisualInitialized && string.Equals(signature, _lastAppearanceSignature, StringComparison.Ordinal))
        {
            return false;
        }
        _lastAppearanceSignature = signature;

        bool isLight = string.Equals(s.GlassTheme, "Light", StringComparison.OrdinalIgnoreCase);

        if (Math.Abs(Width - s.CardWidth) > 0.5)
        {
            Width = s.CardWidth;
            ClampToWorkArea();
        }

        // Lock outer corner to 8px to match Win11 DWM DWMWCP_ROUND exactly (no double rounded corners)
        HubSurface.CornerRadius = new CornerRadius(8);
        Resources["HubCardCornerRadius"] = new CornerRadius(8);

        uint tintAbgr = Win32WindowHelper.GetAcrylicTintAbgr(s.GlassTheme, s.GlassOpacityPreset);
        if (!_glassVisualInitialized || _lastGlassTintAbgr != tintAbgr)
        {
            _hasGlassBlur = Win32WindowHelper.ApplyLayeredTranslucentGlass(this, tintAbgr);
            _lastGlassTintAbgr = tintAbgr;
            _glassVisualInitialized = true;
        }

        // Resolve accent color & derived tones
        Color accent = ParseColorOrDefault(s.AccentColorHex, Color.FromRgb(0x52, 0xC5, 0xFF));
        Color accentFill = Color.FromRgb(
            (byte)Math.Clamp(accent.R * 0.85, 0, 255),
            (byte)Math.Clamp(accent.G * 0.85, 0, 255),
            (byte)Math.Clamp(accent.B * 0.88, 0, 255));
        Color accentText = isLight
            ? Color.FromRgb(
                (byte)Math.Clamp(accent.R * 0.62, 0, 255),
                (byte)Math.Clamp(accent.G * 0.58, 0, 255),
                (byte)Math.Clamp(accent.B * 0.72, 0, 255))
            : Color.FromRgb(
                (byte)Math.Clamp(accent.R + (255 - accent.R) * 0.22, 0, 255),
                (byte)Math.Clamp(accent.G + (255 - accent.G) * 0.22, 0, 255),
                (byte)Math.Clamp(accent.B + (255 - accent.B) * 0.12, 0, 255));

        SetBrush("SystemAccentColorPrimaryBrush", accent);
        SetBrush("SystemAccentColorSecondaryBrush", accentFill);
        SetBrush("AccentFillColorDefaultBrush", accentFill);
        SetBrush("AccentTextFillColorPrimaryBrush", accentText);
        SetBrush("AccentSoftFillBrush", Color.FromArgb(isLight ? (byte)0x26 : (byte)0x24, accent.R, accent.G, accent.B));
        SetBrush("AccentSoftBorderBrush", Color.FromArgb(isLight ? (byte)0x4A : (byte)0x46, accent.R, accent.G, accent.B));

        if (isLight)
        {
            SetBrush("TextFillColorPrimaryBrush", Color.FromArgb(0xEC, 0x12, 0x16, 0x20));
            SetBrush("TextFillColorSecondaryBrush", Color.FromArgb(0xBC, 0x1E, 0x24, 0x32));
            SetBrush("TextFillColorTertiaryBrush", Color.FromArgb(0x88, 0x28, 0x30, 0x42));
            SetBrush("TextFillColorDisabledBrush", Color.FromArgb(0x52, 0x28, 0x30, 0x42));

            SetBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0x64, 0xFF, 0xFF, 0xFF));
            SetBrush("CardBackgroundFillColorSecondaryBrush", Color.FromArgb(0x46, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorDefaultBrush", Color.FromArgb(0x58, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorSecondaryBrush", Color.FromArgb(0x74, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorTertiaryBrush", Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorInputActiveBrush", Color.FromArgb(0x82, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlStrokeColorDefaultBrush", Color.FromArgb(0x28, 0x00, 0x00, 0x00));
            SetBrush("ControlStrokeColorSecondaryBrush", Color.FromArgb(0x1C, 0x00, 0x00, 0x00));
            SetBrush("SurfaceStrokeColorDefaultBrush", Color.FromArgb(0x22, 0x00, 0x00, 0x00));
            SetBrush("DividerStrokeColorDefaultBrush", Color.FromArgb(0x1A, 0x00, 0x00, 0x00));
            SetBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(0x14, 0x00, 0x00, 0x00));
            SetBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(0x20, 0x00, 0x00, 0x00));

            SetBrush("SolidBackgroundFillColorBaseBrush", Color.FromArgb(0xF6, 0xF5, 0xF7, 0xFA));
            SetBrush("SolidBackgroundFillColorSecondaryBrush", Color.FromArgb(0xF6, 0xEE, 0xF1, 0xF6));
            SetBrush("SolidBackgroundFillColorTertiaryBrush", Color.FromArgb(0xF6, 0xE6, 0xEA, 0xF2));
            SetBrush("HubBorderBrush", Color.FromArgb(0x28, 0x00, 0x00, 0x00));
            SetBrush("PopupSurfaceBrush", Color.FromArgb(0xF8, 0xF7, 0xF9, 0xFC));
            SetBrush("ChromeBottomBgBrush", Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF));
            SetBrush("DragOverlayBgBrush", Color.FromArgb(0xDC, 0xF2, 0xF6, 0xFC));

            HubSurface.Background = _hasGlassBlur
                ? new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0xE2, 0xF2, 0xF4, 0xF8));
        }
        else
        {
            SetBrush("TextFillColorPrimaryBrush", Color.FromArgb(0xF5, 0xFF, 0xFF, 0xFF));
            SetBrush("TextFillColorSecondaryBrush", Color.FromArgb(0xC8, 0xFF, 0xFF, 0xFF));
            SetBrush("TextFillColorTertiaryBrush", Color.FromArgb(0x8E, 0xFF, 0xFF, 0xFF));
            SetBrush("TextFillColorDisabledBrush", Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));

            SetBrush("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
            SetBrush("CardBackgroundFillColorSecondaryBrush", Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorDefaultBrush", Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorSecondaryBrush", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorTertiaryBrush", Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlFillColorInputActiveBrush", Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlStrokeColorDefaultBrush", Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
            SetBrush("ControlStrokeColorSecondaryBrush", Color.FromArgb(0x1E, 0xFF, 0xFF, 0xFF));
            SetBrush("SurfaceStrokeColorDefaultBrush", Color.FromArgb(0x2A, 0xFF, 0xFF, 0xFF));
            SetBrush("DividerStrokeColorDefaultBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            SetBrush("SubtleFillColorSecondaryBrush", Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF));
            SetBrush("SubtleFillColorTertiaryBrush", Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));

            SetBrush("SolidBackgroundFillColorBaseBrush", Color.FromArgb(0xF2, 0x18, 0x1A, 0x22));
            SetBrush("SolidBackgroundFillColorSecondaryBrush", Color.FromArgb(0xF4, 0x1D, 0x20, 0x2A));
            SetBrush("SolidBackgroundFillColorTertiaryBrush", Color.FromArgb(0xF2, 0x24, 0x28, 0x34));
            SetBrush("HubBorderBrush", Color.FromArgb(0x2C, 0xFF, 0xFF, 0xFF));
            SetBrush("PopupSurfaceBrush", Color.FromArgb(0xF6, 0x18, 0x1C, 0x28));
            SetBrush("ChromeBottomBgBrush", Color.FromArgb(0x10, 0x00, 0x00, 0x00));
            SetBrush("DragOverlayBgBrush", Color.FromArgb(0xDA, 0x12, 0x15, 0x1E));

            HubSurface.Background = _hasGlassBlur
                ? new SolidColorBrush(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF))
                : new SolidColorBrush(Color.FromArgb(0xCC, 0x16, 0x18, 0x20));
        }

        ReorderOverviewSections(s.OverviewSectionOrder);
        return true;
    }

    private void ReorderOverviewSections(List<string> order)
    {
        var sectionMap = new Dictionary<string, UIElement>(StringComparer.Ordinal)
        {
            [AppSettings.SectionWeather] = OverviewWeatherSection,
            [AppSettings.SectionCourses] = OverviewCoursesSection,
            [AppSettings.SectionTasks] = OverviewTasksSection,
            [AppSettings.SectionNetworkHoliday] = OverviewNetHolidaySection,
            [AppSettings.SectionCountUps] = OverviewCountUpsSection
        };

        var ordered = new List<UIElement>(sectionMap.Count);
        foreach (var key in order)
        {
            if (sectionMap.TryGetValue(key, out var el) && !ordered.Contains(el))
            {
                ordered.Add(el);
            }
        }
        foreach (var el in sectionMap.Values)
        {
            if (!ordered.Contains(el)) ordered.Add(el);
        }

        bool needsReorder = OverviewContentStack.Children.Count != ordered.Count;
        if (!needsReorder)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (!ReferenceEquals(OverviewContentStack.Children[i], ordered[i]))
                {
                    needsReorder = true;
                    break;
                }
            }
        }

        if (needsReorder)
        {
            OverviewContentStack.Children.Clear();
            foreach (var el in ordered)
            {
                OverviewContentStack.Children.Add(el);
            }
        }
    }

    private void SetBrush(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        Resources[key] = brush;
    }

    private static Color ParseColorOrDefault(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex) && ColorConverter.ConvertFromString(hex) is Color c)
            {
                return c;
            }
        }
        catch { }
        return fallback;
    }

    private void ApplyCurrentZOrder()
    {
        bool elevatedOrPinned = _viewModel.IsPinned || _viewModel.IsElevated || _isPreviewOpen;
        Win32WindowHelper.SetDesktopCardZOrderMode(this, elevatedTopmost: elevatedOrPinned);
    }

    private double TargetHeightForCurrentTab()
    {
        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(this);
        double maxWorkHeight = Math.Max(360, workArea.Height - 24);

        // All expanded tabs (Overview + Schedule/Courses/Countdown/Server) share one unified height
        // so switching tabs never resizes the HWND or flashes DWM Acrylic.
        if (!_viewModel.IsOverviewTabActive)
        {
            return Math.Clamp(_cachedUnifiedExpandedHeight, 420, maxWorkHeight);
        }

        double availableWidth = Math.Max(200, (ActualWidth > 0 ? ActualWidth : Width) - 30);
        OverviewContentStack.Measure(new Size(availableWidth, double.PositiveInfinity));
        double measuredHeight = OverviewContentStack.DesiredSize.Height;
        double contentHeight = measuredHeight > 20
            ? measuredHeight
            : (OverviewContentStack.ActualHeight > 20 ? OverviewContentStack.ActualHeight : 80);

        double verticalPad = 22;
        double topH = _isTopBarVisible ? TopBarExpandedHeight : 0;
        double botH = _isBottomBarVisible ? BottomTabBarExpandedHeight : 0;
        double desired = Math.Ceiling(contentHeight + verticalPad + topH + botH);

        if (_isTopBarVisible)
        {
            double unified = Math.Clamp(Math.Max(UnifiedExpandedMinHeight, desired + 8), 420, Math.Min(640, maxWorkHeight));
            _cachedUnifiedExpandedHeight = unified;
            return unified;
        }

        double minCompact = 72;
        double maxCompact = Math.Min(560, Math.Max(minCompact, maxWorkHeight));
        return Math.Clamp(desired, minCompact, maxCompact);
    }

    private void ApplyHeightImmediateForActiveTab()
    {
        StopUnifiedTransition();
        if (_viewModel.IsOverviewTabActive && IsLoaded)
        {
            OverviewContentStack.UpdateLayout();
        }
        double target = TargetHeightForCurrentTab();
        _lastAnimatedTargetHeight = target;
        BeginAnimation(HeightProperty, null);
        Height = target;
        ClampToWorkArea();
    }

    private void AnimateHeightForActiveTab()
    {
        if (_viewModel.IsOverviewTabActive && IsLoaded)
        {
            OverviewContentStack.UpdateLayout();
        }

        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(this);
        double targetHeight = TargetHeightForCurrentTab();
        _lastAnimatedTargetHeight = targetHeight;
        double maxTop = Math.Max(workArea.Top + 8, workArea.Bottom - targetHeight - 8);
        double targetTop = Math.Clamp(Top, workArea.Top + 8, maxTop);

        if (!_settingsService.Current.EnableAnimations)
        {
            ApplyHeightImmediateForActiveTab();
            if (_isPreviewOpen) HubBoundsChanged?.Invoke();
            return;
        }

        // If a full expand/collapse transition is already running, let it seamlessly track the new target
        if (_transitionActive && (_visualState == HubVisualState.Expanding || _visualState == HubVisualState.Collapsing))
        {
            _animTargetHeight = targetHeight;
            _animTargetTop = targetTop;
            return;
        }

        double currentHeight = _transitionActive && _heightResizeActive ? _animCurrentHeight : (ActualHeight > 0 ? ActualHeight : Height);
        double currentTop = _transitionActive && _heightResizeActive ? _animCurrentTop : Top;
        if (Math.Abs(targetHeight - currentHeight) < 1.0 && Math.Abs(targetTop - currentTop) < 1.0)
        {
            return;
        }

        _animStartHeight = currentHeight;
        _animStartTop = currentTop;
        _animCurrentHeight = currentHeight;
        _animCurrentTop = currentTop;
        _animTargetHeight = targetHeight;
        _animTargetTop = targetTop;
        _lastAnimPxY = int.MinValue;
        _lastAnimPxH = int.MinValue;

        StartUnifiedTransition(_isTopBarVisible ? HubVisualState.Expanded : HubVisualState.Compact, targetHeight > currentHeight ? 190.0 : 165.0);
        _heightResizeActive = true;
    }

    private void FlushPendingReturnToDesktopBottom()
    {
        if (_pendingReturnToDesktopBottom && !_isTopBarVisible && !_isUserInteracting)
        {
            _pendingReturnToDesktopBottom = false;
            if (!_viewModel.IsPinned)
            {
                _viewModel.IsElevated = false;
                ApplyCurrentZOrder();
            }
        }
    }

    private void RestoreSavedPosition()
    {
        var primaryWorkArea = Win32WindowHelper.GetPrimaryWorkAreaInDips(this);
        double defaultLeft = Math.Max(primaryWorkArea.Left + 16, primaryWorkArea.Right - Width - 24);
        double defaultTop = primaryWorkArea.Top + 24;

        Left = _settingsService.Current.WidgetLeft ?? defaultLeft;
        Top = _settingsService.Current.WidgetTop ?? defaultTop;
        ClampToWorkArea();
    }

    private void ClampToWorkArea()
    {
        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(this);
        double maxLeft = Math.Max(workArea.Left + 8, workArea.Right - Width - 8);
        double maxTop = Math.Max(workArea.Top + 8, workArea.Bottom - Math.Max(60, Height) - 8);

        Left = Math.Clamp(Left, workArea.Left + 8, maxLeft);
        Top = Math.Clamp(Top, workArea.Top + 8, maxTop);
    }

    private void SyncActiveTabBackgroundPolling()
    {
        bool visible = _viewModel.IsDrawerOpen && IsVisible;
        bool sServer = _settingsService.Current.EnableServerTab;
        bool coursesNeeded = visible && (_viewModel.IsCoursesTabActive || (_viewModel.IsOverviewTabActive && _settingsService.Current.WidgetShowCourses));
        _serverViewModel.SetMonitoringActive(visible && sServer && _viewModel.IsServerTabActive);
        _countdownViewModel.SetLiveTickActive(visible && _viewModel.IsCountdownTabActive);
        _courseViewModel.SetLiveUpdatesActive(coursesNeeded);
    }

    private bool IsLightGlassTheme() =>
        string.Equals(_settingsService.Current.GlassTheme, "Light", StringComparison.OrdinalIgnoreCase);

    private bool ResolveEffectiveIsDay()
    {
        var scene = ResolveEffectiveWeatherScene();
        if (scene == WeatherSceneType.SunnyDay) return true;
        if (scene == WeatherSceneType.ClearNight) return false;
        return _widgetViewModel.IsWeatherDay;
    }

    private WeatherSceneType ResolveEffectiveWeatherScene()
    {
        var s = _settingsService.Current;
        if (!s.EnableLiveWeatherBackdrop)
        {
            return WeatherSceneType.None;
        }

        if (!string.IsNullOrWhiteSpace(s.WeatherBackdropOverride) &&
            Enum.TryParse<WeatherSceneType>(s.WeatherBackdropOverride, ignoreCase: true, out var overrideScene) &&
            overrideScene != WeatherSceneType.None)
        {
            return overrideScene;
        }

        return _widgetViewModel.CurrentWeatherScene;
    }

    private void SyncWeatherBackdropLifecycle()
    {
        var scene = ResolveEffectiveWeatherScene();
        bool eligible = IsVisible
                        && IsLoaded
                        && !_isSessionLocked
                        && scene != WeatherSceneType.None
                        && _viewModel.IsOverviewTabActive
                        && !_isTopBarVisible
                        && !_isUserInteracting
                        && !_isDragging
                        && !_isPointerDownForDrag
                        && _activePopupCount == 0
                        && !_isPreviewOpen;

        if (!eligible)
        {
            _weatherIdleTimer.Stop();
            _weatherOcclusionTimer.Stop();
            _isWeatherIdleElapsed = false;
            WeatherBackdrop.StopAndFadeOut(immediate: !IsVisible || _isSessionLocked);
            return;
        }

        if (!_isWeatherIdleElapsed)
        {
            bool isPreviewOverride = !string.IsNullOrWhiteSpace(_settingsService.Current.WeatherBackdropOverride);
            var desiredInterval = TimeSpan.FromSeconds(isPreviewOverride ? 1.5 : WeatherIdleDelaySeconds);
            if (_weatherIdleTimer.Interval != desiredInterval)
            {
                _weatherIdleTimer.Interval = desiredInterval;
                if (_weatherIdleTimer.IsEnabled)
                {
                    _weatherIdleTimer.Stop();
                }
            }
            if (!_weatherIdleTimer.IsEnabled)
            {
                _weatherIdleTimer.Start();
            }
            return;
        }

        if (!_weatherOcclusionTimer.IsEnabled)
        {
            _weatherOcclusionTimer.Start();
        }

        CheckWeatherBackdropOcclusion();
    }

    private void CheckWeatherBackdropOcclusion()
    {
        if (!_isWeatherIdleElapsed || !IsVisible || _isSessionLocked || _isTopBarVisible || _isUserInteracting)
        {
            _weatherOcclusionTimer.Stop();
            WeatherBackdrop.StopAndFadeOut(immediate: true);
            return;
        }

        var scene = ResolveEffectiveWeatherScene();
        if (scene == WeatherSceneType.None)
        {
            _weatherOcclusionTimer.Stop();
            WeatherBackdrop.StopAndFadeOut(immediate: true);
            return;
        }

        bool occluded = Win32WindowHelper.IsWindowOccluded(this, thresholdRatio: 0.45);
        if (occluded)
        {
            if (WeatherBackdrop.IsActive)
            {
                WeatherBackdrop.StopAndFadeOut(immediate: true);
            }
        }
        else
        {
            if (!WeatherBackdrop.IsActive)
            {
                WeatherBackdrop.Start(scene, ResolveEffectiveIsDay(), IsLightGlassTheme());
            }
            else
            {
                WeatherBackdrop.UpdateSceneIfRunning(scene, ResolveEffectiveIsDay(), IsLightGlassTheme());
            }
        }
    }

    private void OnSessionSwitch(object? sender, SessionSwitchEventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            {
                _isSessionLocked = true;
                SyncWeatherBackdropLifecycle();
            }
            else if (e.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            {
                _isSessionLocked = false;
                SyncWeatherBackdropLifecycle();
            }
        });
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            RestoreSavedPosition();
            if (!_viewModel.IsPinned && !_viewModel.IsElevated) ApplyCurrentZOrder();
        });
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
            ApplyCurrentZOrder();
        }
    }

    public void ScheduleDeactivateCheck() => OnWindowDeactivated(this, EventArgs.Empty);

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        _isExternalDragSession = false;
        _viewModel.IsFileDragOverlayVisible = false;

        if (!IsVisible || _isAwakeningFromClick || _activePopupCount > 0 || _isPreviewOpen || _isDragging)
        {
            return;
        }

        _deactivateTimer.Tag = ++_deactivateCheckVersion;
        _deactivateTimer.Stop();
        _deactivateTimer.Start();
    }

    private void OnDeactivateTimerTick(object? sender, EventArgs e)
    {
        _deactivateTimer.Stop();
        if (_deactivateTimer.Tag is int version && version != _deactivateCheckVersion) return;
        if (!IsVisible) return;
        if (Win32WindowHelper.IsLeftMouseButtonDown() && Win32WindowHelper.IsCursorInsideWindow(this, paddingPx: 4))
        {
            return;
        }

        if (!IsActive && _activePopupCount == 0 && !_isPreviewOpen && !_isDragging && !_isExternalDragSession)
        {
            _isUserInteracting = false;
            CloseAllChildPopups();

            if (_settingsService.Current.EnableOverviewTab && !_viewModel.IsOverviewTabActive)
            {
                _isAutoReturningToOverview = true;
                try
                {
                    _viewModel.ActiveTabIndex = MainViewModel.TabOverview;
                }
                finally
                {
                    _isAutoReturningToOverview = false;
                }
            }
            else
            {
                UpdateHubChromeVisibility(animate: true);
            }

            if (_viewModel.IsElevated && !_viewModel.IsPinned)
            {
                if (_settingsService.Current.EnableAnimations && _transitionActive)
                {
                    _pendingReturnToDesktopBottom = true;
                }
                else
                {
                    _viewModel.IsElevated = false;
                    ApplyCurrentZOrder();
                }
            }
        }
    }

    private void OnDragSurfaceMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject dep && IsInsideInteractiveControl(dep)) return;

        if (e.ClickCount == 2)
        {
            if (_suppressDoubleClickToggle)
            {
                _suppressDoubleClickToggle = false;
                e.Handled = true;
                return;
            }
            ToggleElevation();
            e.Handled = true;
            return;
        }

        if (_widgetViewModel.IsLocked) return;

        // Do NOT kill an active expand animation on plain MouseDown — wait until pointer moves past DragThresholdDip
        if (Win32WindowHelper.GetCursorPos(out _dragStartCursorPx))
        {
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _lastDraggedLeft = Left;
            _lastDraggedTop = Top;
            _dragMoved = false;
            _isPointerDownForDrag = true;
            CaptureMouse();
            e.Handled = true;
        }
    }

    private void OnDragSurfaceMouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPointerDownForDrag && !_isDragging) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            EndManualDrag();
            return;
        }
        if (!Win32WindowHelper.GetCursorPos(out var cur)) return;

        var dpi = VisualTreeHelper.GetDpi(this);
        double dx = (cur.X - _dragStartCursorPx.X) / dpi.DpiScaleX;
        double dy = (cur.Y - _dragStartCursorPx.Y) / dpi.DpiScaleY;

        if (!_isDragging)
        {
            if (Math.Abs(dx) < DragThresholdDip && Math.Abs(dy) < DragThresholdDip)
            {
                return;
            }

            // Threshold crossed: finalize any running transition cleanly so visuals are never left half-baked
            CommitTransitionImmediate();
            _isDragging = true;
            _dragStartLeft = Left;
            _dragStartTop = Top;
            _lastDraggedLeft = Left;
            _lastDraggedTop = Top;
            _dragStartCursorPx = cur;
            return;
        }

        double newLeft = _dragStartLeft + dx;
        double newTop = _dragStartTop + dy;
        if (Math.Abs(newLeft - _lastDraggedLeft) < 0.25 && Math.Abs(newTop - _lastDraggedTop) < 0.25) return;

        _lastDraggedLeft = newLeft;
        _lastDraggedTop = newTop;
        _dragMoved = true;

        Win32WindowHelper.MoveWindowFastDips(this, newLeft, newTop);
        if (_isPreviewOpen) HubBoundsChanged?.Invoke();
    }

    private void OnDragSurfaceMouseLeftButtonUp(object sender, MouseButtonEventArgs e) => EndManualDrag();
    private void OnDragSurfaceLostMouseCapture(object sender, MouseEventArgs e) => EndManualDrag();

    private void EndManualDrag()
    {
        bool wasActive = _isDragging || _isPointerDownForDrag;
        _isPointerDownForDrag = false;
        _isDragging = false;
        if (!wasActive) return;

        if (IsMouseCaptured) ReleaseMouseCapture();

        if (_dragMoved)
        {
            _preExpandTop = null;
            Left = _lastDraggedLeft;
            Top = _lastDraggedTop;
            SaveWidgetPositionSilently();
            if (_isPreviewOpen) HubBoundsChanged?.Invoke();
        }

        if (_dragMoved && !_viewModel.IsPinned && !_viewModel.IsElevated)
        {
            ApplyCurrentZOrder();
        }
    }

    private static bool IsInsideInteractiveControl(DependencyObject source)
    {
        var current = source;
        while (current != null)
        {
            if (current is ButtonBase
                or TextBoxBase
                or Slider
                or ComboBox
                or PasswordBox
                or Wpf.Ui.Controls.PasswordBox)
            {
                return true;
            }
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;

        if (_isExternalDragSession)
        {
            _isExternalDragSession = false;
            _viewModel.IsFileDragOverlayVisible = false;
            e.Handled = true;
            return;
        }
        if (_activePopupCount > 0)
        {
            CloseAllChildPopups();
            e.Handled = true;
            return;
        }
        if (_isPreviewOpen)
        {
            RequestClosePreview?.Invoke();
            e.Handled = true;
        }
        else if (_viewModel.IsElevated && !_viewModel.IsPinned)
        {
            ReturnToDesktopBottom();
            e.Handled = true;
        }
    }

    private void OnWindowDragEnter(object sender, DragEventArgs e)
    {
        if (!_settingsService.Current.EnableServerTab) return;
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            _isExternalDragSession = true;
            _viewModel.IsFileDragOverlayVisible = true;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        if (!_settingsService.Current.EnableServerTab) return;
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    private void OnWindowDragLeave(object sender, DragEventArgs e)
    {
        if (!Win32WindowHelper.IsCursorInsideWindow(this, paddingPx: 2))
        {
            _isExternalDragSession = false;
            _viewModel.IsFileDragOverlayVisible = false;
        }
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        _isExternalDragSession = false;
        _viewModel.IsFileDragOverlayVisible = false;

        if (!_settingsService.Current.EnableServerTab) return;
        if (e.Data.GetDataPresent(DataFormats.FileDrop) &&
            e.Data.GetData(DataFormats.FileDrop) is string[] paths &&
            paths.Length > 0)
        {
            e.Handled = true;
            _viewModel.ActiveTabIndex = MainViewModel.TabServer;
            _ = _serverViewModel.EnqueueUploadAsync(paths);
        }
    }

    private void SyncContextMenuChecks()
    {
        MenuPinned.IsChecked = _viewModel.IsPinned;
        MenuLocked.IsChecked = _widgetViewModel.IsLocked;
        MenuShowWeather.IsChecked = _widgetViewModel.ShowWeather;
        MenuShowCourses.IsChecked = _widgetViewModel.ShowCourses;
        MenuShowTodayTasks.IsChecked = _widgetViewModel.ShowTodayTasks;
        MenuShowNetwork.IsChecked = _widgetViewModel.ShowNetwork;
        MenuShowHolidays.IsChecked = _widgetViewModel.ShowHolidays;
        MenuShowCountUps.IsChecked = _widgetViewModel.ShowCountUps;
    }

    private void OnMenuRefreshClicked(object sender, RoutedEventArgs e) => _ = _widgetViewModel.RefreshAllAsync();
    private void OnMenuPinnedClicked(object sender, RoutedEventArgs e) => _viewModel.IsPinned = MenuPinned.IsChecked;
    private void OnMenuLockedClicked(object sender, RoutedEventArgs e) => _widgetViewModel.IsLocked = MenuLocked.IsChecked;

    private void OnMenuToggleModuleClicked(object sender, RoutedEventArgs e)
    {
        _widgetViewModel.ShowWeather = MenuShowWeather.IsChecked;
        _widgetViewModel.ShowCourses = MenuShowCourses.IsChecked;
        _widgetViewModel.ShowTodayTasks = MenuShowTodayTasks.IsChecked;
        _widgetViewModel.ShowNetwork = MenuShowNetwork.IsChecked;
        _widgetViewModel.ShowHolidays = MenuShowHolidays.IsChecked;
        _widgetViewModel.ShowCountUps = MenuShowCountUps.IsChecked;
    }

    private void OnMenuResetPositionClicked(object sender, RoutedEventArgs e) => ResetPosition();
    private void OnMenuOpenStudioClicked(object sender, RoutedEventArgs e) => _viewModel.TriggerOpenStudio();
    private void OnMenuHideHubClicked(object sender, RoutedEventArgs e) => HideHub();

    private const int WM_MOUSEACTIVATE = 0x0021;
    private const int MA_NOACTIVATE = 3;

    private bool IsCursorOverOverviewTaskCheckBox()
    {
        if (!_viewModel.IsOverviewTabActive) return false;
        if (Mouse.DirectlyOver is DependencyObject direct && IsInsideOverviewTaskCheckBox(direct))
        {
            return true;
        }
        if (!Win32WindowHelper.GetCursorPos(out var pt)) return false;
        try
        {
            var clientPt = PointFromScreen(new Point(pt.X, pt.Y));
            var hit = VisualTreeHelper.HitTest(this, clientPt);
            return hit?.VisualHit != null && IsInsideOverviewTaskCheckBox(hit.VisualHit);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsInsideOverviewTaskCheckBox(DependencyObject? source)
    {
        var current = source;
        while (current != null)
        {
            if (current is CheckBox cb && cb.DataContext is WidgetTaskItem)
            {
                return true;
            }
            current = current is Visual
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }
        return false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE)
        {
            // Allow clicking task checkboxes directly in compact resting state without activating/expanding the card
            if (!_isTopBarVisible && IsCursorOverOverviewTaskCheckBox())
            {
                _suppressActivateUntilTick = Environment.TickCount64 + 300;
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            }

            ++_deactivateCheckVersion;
            _deactivateTimer.Stop();
            bool needWake = !_isUserInteracting || (!_viewModel.IsPinned && !_viewModel.IsElevated);
            _isUserInteracting = true;
            if (needWake)
            {
                Dispatcher.InvokeAsync(() =>
                {
                    if (!_isUserInteracting) return;
                    WakeUpForInteraction();
                });
            }
        }

        if (msg == Win32WindowHelper.WM_HOTKEY && HotkeyAndStartupService.IsToggleHotkeyMessage(wParam))
        {
            ToggleElevation();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == (int)App.ShowExistingInstanceMessage)
        {
            ElevateToFront(activate: true);
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == Win32WindowHelper.WM_WINDOWPOSCHANGING &&
            !_viewModel.IsPinned &&
            !_viewModel.IsElevated &&
            !_isUserInteracting &&
            !_isDragging &&
            !_isPreviewOpen)
        {
            Win32WindowHelper.KeepWindowAtBottomOnPosChanging(lParam);
        }

        return IntPtr.Zero;
    }
}
