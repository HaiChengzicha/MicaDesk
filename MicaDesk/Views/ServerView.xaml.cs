using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MicaDesk.Helpers;
using MicaDesk.Models;
using MicaDesk.ViewModels;

namespace MicaDesk.Views;

public partial class ServerView : UserControl
{
    public ServerView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ServerViewModel oldVm)
        {
            oldVm.ReadPasswordInput = null;
            oldVm.ReadPassphraseInput = null;
            oldVm.ClearSecretBoxes = null;
            oldVm.BeginDialogGuard = null;
        }

        if (e.NewValue is ServerViewModel vm)
        {
            vm.ReadPasswordInput = () => PasswordInputBox.Password;
            vm.ReadPassphraseInput = () => PassphraseInputBox.Password;
            vm.ClearSecretBoxes = () =>
            {
                PasswordInputBox.Clear();
                PassphraseInputBox.Clear();
            };
            vm.BeginDialogGuard = () => new PopupDialogGuard(Window.GetWindow(this) as IPopupGuardHost);
        }
    }

    private void OnFileRowMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2 &&
            sender is FrameworkElement fe &&
            fe.DataContext is RemoteFileItem item &&
            DataContext is ServerViewModel vm)
        {
            vm.OpenRemoteItemCommand.Execute(item);
            e.Handled = true;
        }
    }

    private void OnToggleNewFolderClicked(object sender, RoutedEventArgs e)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (DataContext is ServerViewModel { IsCreatingFolder: true })
            {
                NewFolderTextBox.Focus();
                NewFolderTextBox.SelectAll();
            }
        });
    }

    private void OnNewFolderKeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not ServerViewModel vm) return;

        if (e.Key == Key.Enter)
        {
            vm.ConfirmCreateFolderCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelNewFolderCommand.Execute(null);
            e.Handled = true;
        }
    }

    private sealed class PopupDialogGuard : IDisposable
    {
        private readonly IPopupGuardHost? _host;
        private bool _disposed;

        public PopupDialogGuard(IPopupGuardHost? host)
        {
            _host = host;
            _host?.BeginPopupGuard();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _host?.EndPopupGuard();
        }
    }
}
