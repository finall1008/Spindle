using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace Spindle.App.Controls;

public sealed partial class InspectorPanelView : UserControl
{
    private bool _subscribed;
    private bool _syncingTab;
    private InspectorTab? _lastRenderedTab;
    private Storyboard? _tabStoryboard;

    public InspectorPanelView()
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
            app.PropertyChanged += OnAppPropertyChanged;
        }

        SyncFromAppModel(animate: false);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.PropertyChanged -= OnAppPropertyChanged;
        }
    }

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppModel.InspectorTab))
        {
            SyncFromAppModel(animate: true);
        }
    }

    private void SyncFromAppModel(bool animate)
    {
        var tab = AppModel.Current?.InspectorTab ?? InspectorTab.Queue;
        _syncingTab = true;
        try
        {
            TabSelectorBar.SelectedItem = tab == InspectorTab.Lyrics
                ? LyricsSelectorItem
                : QueueSelectorItem;
        }
        finally
        {
            _syncingTab = false;
        }

        UpdatePaneVisibility(tab, animate);
    }

    private void OnTabSelectorBarSelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (_syncingTab) return;

        var selectedTab = ReferenceEquals(sender.SelectedItem, LyricsSelectorItem)
            ? InspectorTab.Lyrics
            : InspectorTab.Queue;

        if (AppModel.Current is { } app && app.InspectorTab != selectedTab)
        {
            app.InspectorTab = selectedTab;
        }

        UpdatePaneVisibility(selectedTab, animate: true);
    }

    private void UpdatePaneVisibility(InspectorTab tab, bool animate)
    {
        var changed = _lastRenderedTab != tab;
        _lastRenderedTab = tab;

        LyricsPane.Visibility = tab == InspectorTab.Lyrics ? Visibility.Visible : Visibility.Collapsed;
        QueuePane.Visibility = tab == InspectorTab.Queue ? Visibility.Visible : Visibility.Collapsed;

        if (tab == InspectorTab.Lyrics) LyricsPane.RefreshIfNeeded();
        else QueuePane.RefreshIfNeeded();

        if (!animate || !changed) return;

        _tabStoryboard?.Stop();
        var targetElement = tab == InspectorTab.Lyrics ? (UIElement)LyricsPane : QueuePane;
        var targetTransform = tab == InspectorTab.Lyrics ? LyricsPaneTransform : QueuePaneTransform;
        targetElement.Opacity = 0;
        targetTransform.Y = 10;

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();
        var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = ease };
        Storyboard.SetTarget(fade, targetElement);
        Storyboard.SetTargetProperty(fade, "Opacity");

        var slide = new DoubleAnimation { From = 10, To = 0, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
        Storyboard.SetTarget(slide, targetTransform);
        Storyboard.SetTargetProperty(slide, "Y");

        sb.Children.Add(fade);
        sb.Children.Add(slide);
        _tabStoryboard = sb;
        sb.Begin();
    }
}
