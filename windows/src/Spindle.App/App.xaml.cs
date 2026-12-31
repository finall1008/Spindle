using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Spindle.App;

public partial class App : Application
{
    private static readonly AccessibilitySettings AccessibilitySettings = new();

    private MainWindow? _themeWindow;

    public AppModel? Model { get; private set; }
    public MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    internal void RegisterThemeWindow(MainWindow window)
    {
        _themeWindow = window;
    }

    internal void UnregisterThemeWindow(MainWindow window)
    {
        if (ReferenceEquals(_themeWindow, window))
        {
            _themeWindow = null;
        }
    }

    /// <summary>
    /// Returns the effective concrete theme (<see cref="ElementTheme.Light"/> or
    /// <see cref="ElementTheme.Dark"/>) for <paramref name="element"/>, falling back to the
    /// active main window's live <see cref="FrameworkElement.ActualTheme"/> when the element
    /// is not yet loaded so runtime OS and in-app theme switches are always respected.
    /// </summary>
    public static ElementTheme GetEffectiveTheme(FrameworkElement? element = null)
    {
        if (element is not null)
        {
            if (element.RequestedTheme != ElementTheme.Default)
            {
                return element.RequestedTheme;
            }

            if (element.IsLoaded && element.ActualTheme != ElementTheme.Default)
            {
                return element.ActualTheme;
            }
        }

        if ((Current as App)?._themeWindow is { } window)
        {
            var rootTheme = window.CurrentActualTheme;
            if (rootTheme != ElementTheme.Default)
            {
                return rootTheme;
            }
        }

        return Current?.RequestedTheme == ApplicationTheme.Light
            ? ElementTheme.Light
            : ElementTheme.Dark;
    }

    /// <summary>
    /// Resolves a theme-dependent brush matching <paramref name="element"/>'s effective theme
    /// (handling both runtime OS Dark/Light transitions and in-app Light/Dark overrides).
    /// </summary>
    public static Brush ResolveThemeBrush(FrameworkElement? element, string key) =>
        ResolveThemeBrush(GetEffectiveTheme(element), key);

    /// <summary>
    /// Resolves a theme-dependent brush for a concrete <paramref name="theme"/>.
    /// </summary>
    public static Brush ResolveThemeBrush(ElementTheme theme, string key)
    {
        var effectiveTheme = theme == ElementTheme.Default ? GetEffectiveTheme() : theme;
        var resources = Current?.Resources;
        if (resources is not null)
        {
            var isHighContrast = false;
            try { isHighContrast = AccessibilitySettings.HighContrast; } catch { }

            var themeKey = isHighContrast
                ? "HighContrast"
                : effectiveTheme == ElementTheme.Light
                    ? "Light"
                    : "Dark";

            // 1. Prefer app-level overrides in App.xaml ThemeDictionaries (e.g. ACM dark surfaces)
            if (TryGetBrushFromTheme(resources, themeKey, key, out var themedBrush)
                || (themeKey == "Dark" && TryGetBrushFromTheme(resources, "Default", key, out themedBrush)))
            {
                return themedBrush;
            }

            // 2. Resolve WinUI 3 system theme brushes (from XamlControlsResources) via live
            //    ThemeResource probes so brushes never stay stuck on startup ApplicationTheme.
            if ((Current as App)?._themeWindow is { } window
                && window.TryResolveSystemThemeBrush(effectiveTheme, key, out var systemBrush))
            {
                return systemBrush;
            }

            if (resources.TryGetValue(key, out var fallbackVal) && fallbackVal is Brush fallbackBrush)
            {
                return fallbackBrush;
            }
        }

        return new SolidColorBrush(Colors.Transparent);
    }

    private static bool TryGetBrushFromTheme(
        ResourceDictionary resources,
        string themeKey,
        string resourceKey,
        out Brush brush)
    {
        if (resources.ThemeDictionaries.TryGetValue(themeKey, out var dictObj)
            && dictObj is ResourceDictionary themeDict
            && themeDict.TryGetValue(resourceKey, out var val)
            && val is Brush b)
        {
            brush = b;
            return true;
        }

        brush = null!;
        return false;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        Model = new AppModel(dispatcher);
        MainWindow = new MainWindow(Model);
        MainWindow.Activate();
    }

    private void OnUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            Model?.Player.PersistStateSync();
        }
        catch { }

        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Spindle");
            Directory.CreateDirectory(dir);
            var logPath = Path.Combine(dir, "crash.log");
            var entry = $"[{DateTimeOffset.Now:O}] {e.Message}\r\n{e.Exception}\r\n\r\n";
            File.AppendAllText(logPath, entry);
        }
        catch { }

        if (e.Exception is OperationCanceledException)
        {
            e.Handled = true;
        }
    }
}
