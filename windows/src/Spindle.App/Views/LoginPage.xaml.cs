using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace Spindle.App.Views;

public sealed partial class LoginPage : Page
{
    private bool _isLoading;

    public LoginPage()
    {
        InitializeComponent();
        UpdateButtonState();
    }

    private void OnInputChanged(object sender, TextChangedEventArgs e)
    {
        UpdateButtonState();
    }

    private void OnServerUrlKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            UsernameBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnUsernameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            PasswordBox.Focus(FocusState.Programmatic);
        }
    }

    private void OnPasswordKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            _ = SubmitAsync();
        }
    }

    private void OnLoginClick(object sender, RoutedEventArgs e)
    {
        _ = SubmitAsync();
    }

    private void UpdateButtonState()
    {
        var hasServer = !string.IsNullOrWhiteSpace(ServerUrlBox.Text);
        var hasUser = !string.IsNullOrWhiteSpace(UsernameBox.Text);
        LoginButton.IsEnabled = !_isLoading && hasServer && hasUser;
        ServerUrlBox.IsEnabled = !_isLoading;
        UsernameBox.IsEnabled = !_isLoading;
        PasswordBox.IsEnabled = !_isLoading;
    }

    private async Task SubmitAsync()
    {
        if (_isLoading) return;

        var serverUrl = ServerUrlBox.Text.Trim();
        var username = UsernameBox.Text.Trim();
        var password = PasswordBox.Password;

        if (string.IsNullOrEmpty(serverUrl) || string.IsNullOrEmpty(username))
        {
            return;
        }

        _isLoading = true;
        ErrorInfoBar.IsOpen = false;
        ErrorInfoBar.Message = string.Empty;
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        LoginButtonText.Text = "正在连接并同步…";
        UpdateButtonState();

        try
        {
            await AppModel.Current.LoginAsync(serverUrl, username, password);
        }
        catch (Exception ex)
        {
            ErrorInfoBar.Message = ex.Message;
            ErrorInfoBar.IsOpen = true;
        }
        finally
        {
            _isLoading = false;
            LoadingRing.IsActive = false;
            LoadingRing.Visibility = Visibility.Collapsed;
            LoginButtonText.Text = "登录 Emby";
            UpdateButtonState();
        }
    }
}
