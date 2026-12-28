using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using MicaDesk.Helpers;
using MicaDesk.Models;
using MicaDesk.Services;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace MicaDesk.Views;

public partial class FilePreviewWindow : Window
{
    private const double GapToSidebar = 10;
    private readonly FilePreviewService _previewService;
    private readonly DispatcherTimer _mediaTimer;

    private static readonly HashSet<string> DangerousExternalExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".msi", ".msp", ".scr", ".lnk", ".reg", ".hta"
    };

    private HwndSource? _hwndSource;
    private Window? _anchorWindow;
    private RemoteFileItem? _currentItem;
    private string? _currentLocalPdfPath;
    private uint _currentPdfPageIndex;
    private uint _totalPdfPages;
    private double _imageZoom = 1.0;
    private bool _isImageFitMode = true;
    private bool _isMediaPlaying;
    private bool _isDraggingMediaSlider;
    private bool _allowClose;
    private bool _hasWin11Acrylic;
    private int _deactivateVersion;
    private CancellationTokenSource? _loadCts;

    public event Action<RemoteFileItem>? RequestDownloadFile;
    public event Action? PreviewClosed;

    public FilePreviewWindow(FilePreviewService previewService)
    {
        InitializeComponent();
        _previewService = previewService;

        _mediaTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _mediaTimer.Tick += OnMediaTimerTick;

        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            _hwndSource = HwndSource.FromHwnd(handle);
            _hwndSource?.AddHook(WndProc);
            Win32WindowHelper.ApplyToolWindowStyle(this, noActivate: false, stripSystemButtons: true);
            ApplyThemeVisuals(ApplicationThemeManager.GetAppTheme());
        };

        Closing += (_, e) =>
        {
            if (!_allowClose)
            {
                e.Cancel = true;
                HidePreview();
            }
        };

        ApplicationThemeManager.Changed += OnThemeChanged;
        Deactivated += OnWindowDeactivated;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (!IsVisible) return;
        int version = ++_deactivateVersion;
        _ = Task.Run(async () =>
        {
            await Task.Delay(140);
            await Dispatcher.InvokeAsync(() =>
            {
                if (version != _deactivateVersion || !IsVisible || IsActive) return;
                if (_anchorWindow != null && _anchorWindow.IsActive) return;
                HidePreview();
            });
        });
    }

    public async void ShowPreviewFor(Window sidebarWindow, RemoteFileItem item)
    {
        ++_deactivateVersion;
        _anchorWindow = sidebarWindow;
        _currentItem = item;
        ResetLoadCts();
        var ct = _loadCts!.Token;

        StopAndReleaseMedia();
        ClearPreviewContent();
        _currentLocalPdfPath = null;
        _currentPdfPageIndex = 0;
        _totalPdfPages = 0;

        HeaderFileIcon.Symbol = ParseSymbol(item.IconSymbolName);
        HeaderFileName.Text = item.Name;
        HeaderFileName.ToolTip = item.FullPath;
        HeaderFileSize.Text = item.DisplaySize;

        PositionAdjacentTo(sidebarWindow, animate: !IsVisible);

        if (!IsVisible)
        {
            Show();
        }

        ApplyThemeVisuals(ApplicationThemeManager.GetAppTheme());
        Win32WindowHelper.ApplyToolWindowStyle(this, noActivate: false, stripSystemButtons: true);
        Activate();

        try
        {
            await LoadContentAsync(item, ct);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ShowFallback(item, "无法加载预览", ex.Message);
            }
        }
    }

    private CancellationTokenSource ResetLoadCts()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        return _loadCts;
    }

    private void ClearPreviewContent()
    {
        PreviewImage.Source = null;
        PdfPageImage.Source = null;
        PreviewTextBox.Text = string.Empty;
    }

    public void RepositionLeftOf(Window sidebarWindow)
    {
        if (!IsVisible) return;
        PositionAdjacentTo(sidebarWindow, animate: false);
    }

    public void HidePreview()
    {
        ++_deactivateVersion;
        _loadCts?.Cancel();
        StopAndReleaseMedia();
        ClearPreviewContent();
        _currentLocalPdfPath = null;
        _currentItem = null;
        BeginAnimation(LeftProperty, null);
        BeginAnimation(OpacityProperty, null);

        if (IsVisible)
        {
            Hide();
            PreviewClosed?.Invoke();
        }
    }

    public void CloseForExit()
    {
        _allowClose = true;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
        StopAndReleaseMedia();
        ClearPreviewContent();
        ApplicationThemeManager.Changed -= OnThemeChanged;
        Deactivated -= OnWindowDeactivated;
        _hwndSource?.RemoveHook(WndProc);
        Close();
    }

    private void PositionAdjacentTo(Window anchor, bool animate)
    {
        var workArea = Win32WindowHelper.GetWorkAreaForWindowInDips(anchor);
        double targetWidth = Math.Clamp(workArea.Width - anchor.Width - 60, 440, 660);
        double targetHeight = Math.Clamp(Math.Max(460, anchor.Height), 420, Math.Max(420, workArea.Height - 16));
        double targetTop = Math.Clamp(anchor.Top, workArea.Top + 8, Math.Max(workArea.Top + 8, workArea.Bottom - targetHeight - 8));

        double spaceOnLeft = anchor.Left - workArea.Left;
        bool placeOnLeft = spaceOnLeft >= targetWidth + GapToSidebar + 8;
        double targetLeft = placeOnLeft
            ? Math.Max(workArea.Left + 8, anchor.Left - targetWidth - GapToSidebar)
            : Math.Min(workArea.Right - targetWidth - 8, anchor.Left + anchor.Width + GapToSidebar);

        Width = targetWidth;
        Height = targetHeight;
        Top = targetTop;

        BeginAnimation(LeftProperty, null);
        BeginAnimation(OpacityProperty, null);

        if (animate)
        {
            Left = placeOnLeft ? targetLeft + 24 : targetLeft - 24;
            Opacity = 0;

            var leftAnim = new DoubleAnimation(Left, targetLeft, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            leftAnim.Completed += (_, _) =>
            {
                BeginAnimation(LeftProperty, null);
                Left = targetLeft;
            };

            var opacityAnim = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            opacityAnim.Completed += (_, _) =>
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
            };

            BeginAnimation(LeftProperty, leftAnim);
            BeginAnimation(OpacityProperty, opacityAnim);
        }
        else
        {
            Left = targetLeft;
            Opacity = 1;
        }
    }

    private async Task LoadContentAsync(RemoteFileItem item, CancellationToken ct)
    {
        ShowPanel(LoadingPanel);
        LoadingStatusText.Text = $"正在读取 {item.Name}...";
        LoadingProgressBar.IsIndeterminate = item.PreviewKind == FilePreviewKind.Text;
        LoadingProgressBar.Value = 0;

        try
        {
            switch (item.PreviewKind)
            {
                case FilePreviewKind.Text:
                {
                    var (content, isTruncated) = await _previewService.LoadTextPreviewAsync(item, ct);
                    if (ct.IsCancellationRequested) return;

                    PreviewTextBox.Text = content;
                    PreviewTextBox.ScrollToHome();
                    TextMetaHint.Text = isTruncated
                        ? "内容较长，仅预览前 512 KB（点击右上角可下载完整文件）"
                        : $"{item.DisplaySize} · 只读预览";
                    ShowPanel(TextPanel);
                    break;
                }

                case FilePreviewKind.Image:
                {
                    var progress = new Progress<double>(p => LoadingProgressBar.Value = p);
                    LoadingStatusText.Text = "正在缓冲图片...";
                    string localPath = await _previewService.EnsureLocalCachedFileAsync(
                        item, FilePreviewService.MaxImagePreviewBytes, progress, ct);
                    if (ct.IsCancellationRequested) return;

                    var bitmap = FilePreviewService.LoadBitmapFromLocalFile(localPath);
                    PreviewImage.Source = bitmap;
                    _isImageFitMode = true;
                    _imageZoom = 1.0;
                    ApplyImageZoom();
                    ShowPanel(ImagePanel);
                    break;
                }

                case FilePreviewKind.Pdf:
                {
                    var progress = new Progress<double>(p => LoadingProgressBar.Value = p);
                    LoadingStatusText.Text = "正在缓冲 PDF 文档...";
                    string localPath = await _previewService.EnsureLocalCachedFileAsync(
                        item, FilePreviewService.MaxPdfPreviewBytes, progress, ct);
                    if (ct.IsCancellationRequested) return;

                    _currentLocalPdfPath = localPath;
                    LoadingProgressBar.IsIndeterminate = true;
                    LoadingStatusText.Text = "正在渲染首页...";
                    await RenderAndShowPdfPageAsync(0, ct);
                    if (ct.IsCancellationRequested) return;
                    ShowPanel(PdfPanel);
                    break;
                }

                case FilePreviewKind.Media:
                {
                    var progress = new Progress<double>(p => LoadingProgressBar.Value = p);
                    LoadingStatusText.Text = item.IsVideo ? "正在缓冲视频..." : "正在缓冲音频...";
                    string localPath = await _previewService.EnsureLocalCachedFileAsync(
                        item, FilePreviewService.MaxMediaPreviewBytes, progress, ct);
                    if (ct.IsCancellationRequested) return;

                    AudioBadge.Visibility = item.IsAudio ? Visibility.Visible : Visibility.Collapsed;
                    AudioTitleText.Text = item.Name;
                    MediaSeekSlider.Value = 0;
                    MediaCurrentTimeText.Text = "00:00";
                    MediaTotalTimeText.Text = "00:00";

                    PreviewMedia.Source = new Uri(localPath, UriKind.Absolute);
                    PreviewMedia.Play();
                    _isMediaPlaying = true;
                    MediaPlayIcon.Symbol = SymbolRegular.Pause16;
                    _mediaTimer.Start();
                    ShowPanel(MediaPanel);
                    break;
                }

                default:
                {
                    ShowFallback(
                        item,
                        "暂不支持内嵌预览此格式",
                        "可点击「用本机应用打开」调用系统关联程序查看，或直接下载到本地。");
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // User switched file or closed preview
        }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ShowFallback(item, "无法预览此文件", ex.Message);
            }
        }
    }

    private async Task RenderAndShowPdfPageAsync(uint pageIndex, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(_currentLocalPdfPath)) return;

        var (image, total) = await _previewService.RenderPdfPageAsync(_currentLocalPdfPath, pageIndex, ct);
        if (ct.IsCancellationRequested || total == 0) return;

        _currentPdfPageIndex = Math.Min(pageIndex, total - 1);
        _totalPdfPages = total;
        PdfPageImage.Source = image;
        PdfPageCounter.Text = $"第 {_currentPdfPageIndex + 1} / {_totalPdfPages} 页";
        PdfPrevBtn.IsEnabled = _currentPdfPageIndex > 0;
        PdfNextBtn.IsEnabled = _currentPdfPageIndex + 1 < _totalPdfPages;
        PdfScrollViewer.ScrollToTop();
    }

    private void ShowPanel(UIElement panel)
    {
        LoadingPanel.Visibility = Visibility.Collapsed;
        ImagePanel.Visibility = Visibility.Collapsed;
        TextPanel.Visibility = Visibility.Collapsed;
        PdfPanel.Visibility = Visibility.Collapsed;
        MediaPanel.Visibility = Visibility.Collapsed;
        FallbackPanel.Visibility = Visibility.Collapsed;
        panel.Visibility = Visibility.Visible;
    }

    private void ShowFallback(RemoteFileItem item, string title, string message)
    {
        FallbackIcon.Symbol = ParseSymbol(item.IconSymbolName);
        FallbackTitleText.Text = title;
        FallbackMessageText.Text = message;
        ShowPanel(FallbackPanel);
    }

    private void StopAndReleaseMedia()
    {
        _mediaTimer.Stop();
        _isMediaPlaying = false;
        try
        {
            PreviewMedia.Stop();
            PreviewMedia.Close();
            PreviewMedia.Source = null;
        }
        catch { }
        MediaPlayIcon.Symbol = SymbolRegular.Play16;
    }

    private void OnThemeChanged(ApplicationTheme currentTheme, Color systemAccent)
    {
        Dispatcher.InvokeAsync(() => ApplyThemeVisuals(currentTheme));
    }

    private void ApplyThemeVisuals(ApplicationTheme theme)
    {
        bool isDark = theme != ApplicationTheme.Light;
        _hasWin11Acrylic = Win32WindowHelper.ApplyWin11DrawerVisuals(this, isDark);

        if (_hasWin11Acrylic)
        {
            PreviewSurface.CornerRadius = new CornerRadius(0);
            PreviewSurface.BorderThickness = new Thickness(0);
            PreviewSurface.Background = isDark
                ? new SolidColorBrush(Color.FromArgb(0xD8, 0x1A, 0x1A, 0x1A))
                : new SolidColorBrush(Color.FromArgb(0xDE, 0xFA, 0xFA, 0xFA));
        }
        else
        {
            PreviewSurface.CornerRadius = new CornerRadius(8);
            PreviewSurface.BorderThickness = new Thickness(1);
            PreviewSurface.Background = isDark
                ? new SolidColorBrush(Color.FromArgb(0xF6, 0x20, 0x20, 0x20))
                : new SolidColorBrush(Color.FromArgb(0xF8, 0xFA, 0xFA, 0xFA));
        }
    }

    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HidePreview();
            e.Handled = true;
        }
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => HidePreview();

    private void OnCancelLoadClicked(object sender, RoutedEventArgs e) => HidePreview();

    private void OnDownloadClicked(object sender, RoutedEventArgs e)
    {
        if (_currentItem != null)
        {
            RequestDownloadFile?.Invoke(_currentItem);
        }
    }

    private async void OnOpenExternalClicked(object sender, RoutedEventArgs e)
    {
        if (_currentItem == null) return;
        var item = _currentItem;

        if (DangerousExternalExtensions.Contains(item.Extension))
        {
            ShowFallback(item, "已阻止直接运行可执行文件", "出于安全考虑，请先下载到本地后自行确认再运行。");
            return;
        }

        CancellationToken ct = default;
        try
        {
            StopAndReleaseMedia();
            var cts = ResetLoadCts();
            ct = cts.Token;

            ShowPanel(LoadingPanel);
            LoadingProgressBar.IsIndeterminate = false;
            LoadingStatusText.Text = $"正在下载以便本机打开：{item.Name}";
            var progress = new Progress<double>(p => LoadingProgressBar.Value = p);

            string localPath = await _previewService.EnsureLocalCachedFileAsync(
                item, FilePreviewService.MaxOpenExternalBytes, progress, ct);

            if (ct.IsCancellationRequested) return;
            Process.Start(new ProcessStartInfo(localPath) { UseShellExecute = true });
            ShowFallback(item, "已用本机应用打开", item.Name);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            if (!ct.IsCancellationRequested)
            {
                ShowFallback(item, "无法打开此文件", ex.Message);
            }
        }
    }

    private void OnWordWrapChanged(object sender, RoutedEventArgs e)
    {
        if (PreviewTextBox != null)
        {
            PreviewTextBox.TextWrapping = WordWrapToggle.IsChecked == true
                ? TextWrapping.Wrap
                : TextWrapping.NoWrap;
        }
    }

    private void OnImagePreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control && !_isImageFitMode && ImageScrollViewer.ScrollableHeight > 0)
        {
            return;
        }

        _isImageFitMode = false;
        double delta = e.Delta > 0 ? 0.2 : -0.2;
        _imageZoom = Math.Clamp(_imageZoom + delta, 0.25, 4.0);
        ApplyImageZoom();
        e.Handled = true;
    }

    private void OnImageFitClicked(object sender, RoutedEventArgs e)
    {
        _isImageFitMode = true;
        _imageZoom = 1.0;
        ApplyImageZoom();
    }

    private void OnImageActualSizeClicked(object sender, RoutedEventArgs e)
    {
        _isImageFitMode = false;
        _imageZoom = 1.0;
        ApplyImageZoom();
    }

    private void ApplyImageZoom()
    {
        if (_isImageFitMode)
        {
            PreviewImage.Stretch = Stretch.Uniform;
            ImageScaleTransform.ScaleX = 1.0;
            ImageScaleTransform.ScaleY = 1.0;
            ImageZoomText.Text = "适应";
        }
        else
        {
            PreviewImage.Stretch = Stretch.None;
            ImageScaleTransform.ScaleX = _imageZoom;
            ImageScaleTransform.ScaleY = _imageZoom;
            ImageZoomText.Text = $"{_imageZoom * 100:0}%";
        }
    }

    private async void OnPdfPrevPageClicked(object sender, RoutedEventArgs e)
    {
        if (_currentPdfPageIndex == 0 || string.IsNullOrEmpty(_currentLocalPdfPath)) return;
        try
        {
            var cts = ResetLoadCts();
            await RenderAndShowPdfPageAsync(_currentPdfPageIndex - 1, cts.Token);
        }
        catch { }
    }

    private async void OnPdfNextPageClicked(object sender, RoutedEventArgs e)
    {
        if (_currentPdfPageIndex + 1 >= _totalPdfPages || string.IsNullOrEmpty(_currentLocalPdfPath)) return;
        try
        {
            var cts = ResetLoadCts();
            await RenderAndShowPdfPageAsync(_currentPdfPageIndex + 1, cts.Token);
        }
        catch { }
    }

    private void OnMediaOpened(object sender, RoutedEventArgs e)
    {
        if (PreviewMedia.NaturalDuration.HasTimeSpan)
        {
            var dur = PreviewMedia.NaturalDuration.TimeSpan;
            MediaSeekSlider.Maximum = Math.Max(1, dur.TotalSeconds);
            MediaTotalTimeText.Text = FormatDuration(dur);
        }
    }

    private void OnMediaEnded(object sender, RoutedEventArgs e)
    {
        _mediaTimer.Stop();
        _isMediaPlaying = false;
        MediaPlayIcon.Symbol = SymbolRegular.Play16;
        PreviewMedia.Position = TimeSpan.Zero;
        MediaSeekSlider.Value = 0;
        MediaCurrentTimeText.Text = "00:00";
    }

    private void OnMediaFailed(object? sender, ExceptionRoutedEventArgs e)
    {
        StopAndReleaseMedia();
        if (_currentItem != null)
        {
            ShowFallback(_currentItem, "无法播放此音视频", "当前系统缺少解码器或格式受限，请点击「用本机应用打开」。");
        }
    }

    private void OnMediaPlayPauseClicked(object sender, RoutedEventArgs e)
    {
        if (_isMediaPlaying)
        {
            _mediaTimer.Stop();
            PreviewMedia.Pause();
            _isMediaPlaying = false;
            MediaPlayIcon.Symbol = SymbolRegular.Play16;
        }
        else
        {
            PreviewMedia.Play();
            _mediaTimer.Start();
            _isMediaPlaying = true;
            MediaPlayIcon.Symbol = SymbolRegular.Pause16;
        }
    }

    private void OnMediaTimerTick(object? sender, EventArgs e)
    {
        if (_isDraggingMediaSlider || !PreviewMedia.NaturalDuration.HasTimeSpan) return;
        var pos = PreviewMedia.Position;
        MediaSeekSlider.Value = pos.TotalSeconds;
        MediaCurrentTimeText.Text = FormatDuration(pos);
    }

    private void OnMediaSliderDragStart(object sender, MouseButtonEventArgs e)
    {
        _isDraggingMediaSlider = true;
    }

    private void OnMediaSliderDragEnd(object sender, MouseButtonEventArgs e)
    {
        _isDraggingMediaSlider = false;
        PreviewMedia.Position = TimeSpan.FromSeconds(MediaSeekSlider.Value);
    }

    private void OnMediaSliderValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isDraggingMediaSlider)
        {
            MediaCurrentTimeText.Text = FormatDuration(TimeSpan.FromSeconds(e.NewValue));
        }
        else if (MediaSeekSlider.IsKeyboardFocusWithin && Math.Abs(e.NewValue - PreviewMedia.Position.TotalSeconds) > 0.5)
        {
            PreviewMedia.Position = TimeSpan.FromSeconds(e.NewValue);
            MediaCurrentTimeText.Text = FormatDuration(TimeSpan.FromSeconds(e.NewValue));
        }
    }

    private static string FormatDuration(TimeSpan ts) =>
        ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}";

    private static SymbolRegular ParseSymbol(string name) =>
        Enum.TryParse<SymbolRegular>(name, out var sym) ? sym : SymbolRegular.Document20;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Win32WindowHelper.WM_NCCALCSIZE && wParam != IntPtr.Zero)
        {
            handled = true;
            return IntPtr.Zero;
        }

        return IntPtr.Zero;
    }
}
