using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Spindle.App.Services;
using Spindle.App.Views;
using Windows.Graphics;
using WinRT.Interop;

namespace Spindle.App;

public sealed partial class MainWindow : Window
{
    private readonly AppModel _appModel;
    private readonly SmtcService _smtc;
    private readonly TrayAndLyricsService _trayAndLyrics;
    private bool _forceExit;

    public MainWindow(AppModel appModel)
    {
        InitializeComponent();
        _appModel = appModel;

        ConfigureWindowChrome();

        _smtc = new SmtcService(this, _appModel);
        _trayAndLyrics = new TrayAndLyricsService(this, _appModel, RequestFullExit, TrayHost);

        _appModel.SessionChanged += UpdateRootPage;
        _appModel.ThemeChanged += ApplyTheme;
        _appModel.PropertyChanged += OnAppModelPropertyChanged;

        ApplyTheme();
        UpdateRootPage();
    }

    private void OnAppModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.NowPlayingExpanded))
        {
            ApplyTheme();
        }
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;

        var appWindow = AppWindow;
        appWindow.Title = "留声 Spindle";

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Spindle.ico");
        if (File.Exists(icoPath))
        {
            appWindow.SetIcon(icoPath);
        }

        appWindow.Resize(new SizeInt32(1280, 820));

        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 1020;
            presenter.PreferredMinimumHeight = 640;
        }

        appWindow.Closing += OnAppWindowClosing;
    }

    private void ApplyTheme()
    {
        var theme = _appModel.RequestedTheme;
        RootHost.RequestedTheme = theme;

        // Keep caption buttons legible over dark LoginPage and dark NowPlayingOverlay too
        var forceDarkSurface = !_appModel.IsLoggedIn || _appModel.NowPlayingExpanded;
        var titleBar = AppWindow.TitleBar;
        if (titleBar is not null)
        {
            titleBar.ButtonBackgroundColor = Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
            if (forceDarkSurface || theme == ElementTheme.Dark)
            {
                titleBar.ButtonForegroundColor = Colors.White;
                titleBar.ButtonHoverForegroundColor = Colors.White;
            }
            else if (theme == ElementTheme.Light)
            {
                titleBar.ButtonForegroundColor = Colors.Black;
                titleBar.ButtonHoverForegroundColor = Colors.Black;
            }
            else
            {
                titleBar.ButtonForegroundColor = null;
                titleBar.ButtonHoverForegroundColor = null;
            }
        }
    }

    private void UpdateRootPage()
    {
        if (_appModel.IsLoggedIn)
        {
            if (RootFrame.Content is not MainShellPage)
            {
                RootFrame.Navigate(typeof(MainShellPage));
                if (RootFrame.Content is MainShellPage shell)
                {
                    SetTitleBar(shell.TitleBarElement);
                }
            }
        }
        else
        {
            if (RootFrame.Content is not LoginPage)
            {
                RootFrame.Navigate(typeof(LoginPage));
                SetTitleBar(null);
            }
        }
        ApplyTheme();
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_forceExit && _appModel.IsLoggedIn && _appModel.Settings.CloseToTray)
        {
            args.Cancel = true;
            _appModel.Player.PersistState();
            sender.Hide();
            return;
        }

        CleanupServices();
    }

    public void RequestFullExit()
    {
        _forceExit = true;
        CleanupServices();
        Close();
        Application.Current.Exit();
    }

    private void CleanupServices()
    {
        _appModel.SessionChanged -= UpdateRootPage;
        _appModel.ThemeChanged -= ApplyTheme;
        _appModel.PropertyChanged -= OnAppModelPropertyChanged;
        _trayAndLyrics.Dispose();
        _smtc.Dispose();
        _appModel.Dispose();
    }
}
