using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Spindle.App.Services;
using Spindle.App.Views;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Spindle.App;

public sealed partial class MainWindow : Window
{
    private readonly AppModel _appModel;
    private readonly SmtcService _smtc;
    private readonly TrayAndLyricsService _trayAndLyrics;
    private readonly Dictionary<(ElementTheme Theme, string Key), Border> _themeBrushProbes = new();
    private bool _forceExit;

    public ElementTheme CurrentActualTheme => RootHost.ActualTheme;

    public MainWindow(AppModel appModel)
    {
        InitializeComponent();
        _appModel = appModel;

        (Application.Current as App)?.RegisterThemeWindow(this);
        Closed += OnWindowClosed;

        ConfigureWindowChrome();

        _smtc = new SmtcService(this, _appModel);
        _trayAndLyrics = new TrayAndLyricsService(this, _appModel, RequestFullExit, TrayHost);

        _appModel.SessionChanged += UpdateRootPage;
        _appModel.ThemeChanged += ApplyTheme;
        _appModel.PropertyChanged += OnAppModelPropertyChanged;

        ApplyTheme();
        UpdateRootPage();
    }

    /// <summary>
    /// Resolves a WinUI system theme brush (from XamlControlsResources) for the requested
    /// <paramref name="theme"/> using live visual-tree <c>{ThemeResource}</c> probes.
    /// This avoids WinUI 3's limitation where direct <c>Application.Current.Resources</c>
    /// lookups stay pinned to the startup <see cref="ApplicationTheme"/> after runtime OS or
    /// in-app theme changes.
    /// </summary>
    internal bool TryResolveSystemThemeBrush(ElementTheme theme, string resourceKey, out Brush brush)
    {
        var effectiveTheme = theme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var cacheKey = (effectiveTheme, resourceKey);
        if (_themeBrushProbes.TryGetValue(cacheKey, out var cached) && cached.Background is { } cachedBrush)
        {
            brush = cachedBrush;
            return true;
        }

        if (!IsSafeResourceKey(resourceKey))
        {
            brush = null!;
            return false;
        }

        try
        {
            var host = effectiveTheme == ElementTheme.Light ? ThemeProbeLightHost : ThemeProbeDarkHost;
            var opposite = effectiveTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
            var xaml = $"<Border xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Background=\"{{ThemeResource {resourceKey}}}\" />";
            if (XamlReader.Load(xaml) is Border probe)
            {
                host.Children.Add(probe);
                // Force immediate ThemeResource re-evaluation in the probe host's theme scope.
                probe.RequestedTheme = opposite;
                probe.RequestedTheme = effectiveTheme;
                _themeBrushProbes[cacheKey] = probe;
                if (probe.Background is { } resolved)
                {
                    brush = resolved;
                    return true;
                }
            }
        }
        catch
        {
        }

        brush = null!;
        return false;
    }

    private static bool IsSafeResourceKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return false;
        foreach (var ch in key)
        {
            if (!char.IsAsciiLetterOrDigit(ch) && ch is not ('_' or '.'))
                return false;
        }
        return true;
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        (Application.Current as App)?.UnregisterThemeWindow(this);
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
                titleBar.ButtonPressedForegroundColor = Color.FromArgb(200, 255, 255, 255);
                titleBar.ButtonInactiveForegroundColor = Color.FromArgb(140, 255, 255, 255);
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(16, 255, 255, 255);
            }
            else if (theme == ElementTheme.Light)
            {
                titleBar.ButtonForegroundColor = Colors.Black;
                titleBar.ButtonHoverForegroundColor = Colors.Black;
                titleBar.ButtonPressedForegroundColor = Color.FromArgb(180, 0, 0, 0);
                titleBar.ButtonInactiveForegroundColor = Color.FromArgb(120, 0, 0, 0);
                titleBar.ButtonHoverBackgroundColor = Color.FromArgb(18, 0, 0, 0);
                titleBar.ButtonPressedBackgroundColor = Color.FromArgb(12, 0, 0, 0);
            }
            else
            {
                titleBar.ButtonForegroundColor = null;
                titleBar.ButtonHoverForegroundColor = null;
                titleBar.ButtonPressedForegroundColor = null;
                titleBar.ButtonInactiveForegroundColor = null;
                titleBar.ButtonHoverBackgroundColor = null;
                titleBar.ButtonPressedBackgroundColor = null;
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
