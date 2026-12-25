using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Spindle.Core.Settings;

namespace Spindle.App.Dialogs;

public sealed partial class EqualizerDialog : ContentDialog
{
    private bool _subscribed;

    public EqualizerDialog()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
        }
        RefreshSummary();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.Equalizer))
        {
            RefreshSummary();
        }
    }

    private void RefreshSummary()
    {
        var summary = AppModel.Current?.Settings.Equalizer.Summary ?? "关闭";
        SummaryText.Text = $"10 段图形均衡 · {summary}";
    }
}
