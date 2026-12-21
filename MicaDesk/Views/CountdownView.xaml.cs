using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MicaDesk.Helpers;
using MicaDesk.ViewModels;

namespace MicaDesk.Views;

public partial class CountdownView : UserControl
{
    private IPopupGuardHost? _activeGuardHost;
    private int _openPopupCount;

    public CountdownView()
    {
        InitializeComponent();
        Unloaded += (_, _) => ReleaseAllPopupGuards();
    }

    private void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && DataContext is CountdownViewModel vm)
        {
            vm.AddCountdownCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && DataContext is CountdownViewModel vmEsc)
        {
            vmEsc.CloseComposerCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void OnQuickDateKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not CountdownViewModel vm) return;
        if (e.Key == Key.Enter)
        {
            vm.ApplyQuickDateInputCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.IsDatePickerOpen = false;
            e.Handled = true;
        }
    }

    private void OnTabRowMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CountdownCardViewModel card } &&
            DataContext is CountdownViewModel vm)
        {
            vm.SelectFeaturedCardCommand.Execute(card);
        }
    }

    private void OnActionButtonClicked(object sender, RoutedEventArgs e)
    {
        // Prevent hover action button clicks from bubbling up to select the tab row
        e.Handled = true;
    }

    private void OnPopupOpened(object? sender, EventArgs e)
    {
        if (_activeGuardHost == null)
        {
            _activeGuardHost = Window.GetWindow(this) as IPopupGuardHost;
        }
        if (_activeGuardHost != null)
        {
            _openPopupCount++;
            _activeGuardHost.BeginPopupGuard();
        }
    }

    private void OnPopupClosed(object? sender, EventArgs e)
    {
        if (_activeGuardHost != null && _openPopupCount > 0)
        {
            _openPopupCount--;
            _activeGuardHost.EndPopupGuard();
            if (_openPopupCount == 0) _activeGuardHost = null;
        }
    }

    private void ReleaseAllPopupGuards()
    {
        while (_activeGuardHost != null && _openPopupCount > 0)
        {
            _openPopupCount--;
            _activeGuardHost.EndPopupGuard();
        }
        _activeGuardHost = null;
    }
}
