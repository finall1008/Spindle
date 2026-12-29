using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace Spindle.App;

public partial class App : Application
{
    public AppModel? Model { get; private set; }
    public MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += OnUnhandledException;
    }

    /// <summary>
    /// Resolves a theme-dependent brush matching <paramref name="element"/>'s effective theme
    /// (rather than only the OS application theme) so in-app Light/Dark overrides stay consistent.
    /// </summary>
    public static Brush ResolveThemeBrush(FrameworkElement element, string key)
    {
        var resources = Current?.Resources;
        if (resources is not null)
        {
            var themeKey = new AccessibilitySettings().HighContrast
                ? "HighContrast"
                : element.ActualTheme == ElementTheme.Light
                    ? "Light"
                    : "Dark";

            if (TryGetBrushFromTheme(resources, themeKey, key, out var themedBrush)
                || (themeKey == "Dark" && TryGetBrushFromTheme(resources, "Default", key, out themedBrush)))
            {
                return themedBrush;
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
