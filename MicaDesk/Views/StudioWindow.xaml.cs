using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MicaDesk.Helpers;
using MicaDesk.ViewModels;
using Wpf.Ui.Appearance;

namespace MicaDesk.Views;

public partial class StudioWindow : Window, IPopupGuardHost
{
    private readonly StudioViewModel _viewModel;

    public StudioWindow(StudioViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        DataContext = _viewModel;

        _viewModel.SectionChanged += AnimateSectionEntrance;
        SourceInitialized += (_, _) => ApplyThemeVisuals(ApplicationThemeManager.GetAppTheme());
        ApplicationThemeManager.Changed += OnThemeChanged;
        StateChanged += OnWindowStateChanged;
        Closed += (_, _) =>
        {
            _viewModel.SectionChanged -= AnimateSectionEntrance;
            ApplicationThemeManager.Changed -= OnThemeChanged;
            _viewModel.Dispose();
        };
    }

    public void BeginPopupGuard() { }
    public void EndPopupGuard() { }

    private void AnimateSectionEntrance()
    {
        Dispatcher.InvokeAsync(() =>
        {
            var ease = new QuarticEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(160);
            var opAnim = new DoubleAnimation(0.0, 1.0, dur) { EasingFunction = ease };
            var yAnim = new DoubleAnimation(10, 0, dur) { EasingFunction = ease };
            SectionContentHost.BeginAnimation(OpacityProperty, opAnim);
            SectionContentTransform.BeginAnimation(TranslateTransform.YProperty, yAnim);
        });
    }

    private void OnThemeChanged(ApplicationTheme currentTheme, Color systemAccent)
    {
        Dispatcher.InvokeAsync(() => ApplyThemeVisuals(currentTheme));
    }

    private void ApplyThemeVisuals(ApplicationTheme theme)
    {
        bool isDark = theme != ApplicationTheme.Light;
        bool micaApplied = Win32WindowHelper.ApplyStudioWindowVisuals(this, isDark);
        if (!micaApplied)
        {
            Background = new SolidColorBrush(isDark ? Color.FromRgb(0x1C, 0x1E, 0x24) : Color.FromRgb(0xF3, 0xF5, 0xF8));
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        RootLayoutGrid.Margin = WindowState == WindowState.Maximized
            ? new Thickness(7)
            : new Thickness(0);
    }

    private async void OnStudioServerTestClicked(object sender, RoutedEventArgs e)
    {
        string pwd = StudioServerPasswordBox.Password;
        string pass = StudioServerPassphraseBox.Password;
        await _viewModel.ServerVm.TestConnectionWithSecretsAsync(pwd, pass);
    }

    private async void OnStudioServerSaveClicked(object sender, RoutedEventArgs e)
    {
        string pwd = StudioServerPasswordBox.Password;
        string pass = StudioServerPassphraseBox.Password;
        await _viewModel.ServerVm.SaveAndConnectWithSecretsAsync(pwd, pass);
        StudioServerPasswordBox.Clear();
        StudioServerPassphraseBox.Clear();
    }
}
