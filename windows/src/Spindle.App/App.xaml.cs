using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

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
