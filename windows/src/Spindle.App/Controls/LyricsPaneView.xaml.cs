using System.Diagnostics;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Models;
using Windows.Foundation;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed partial class LyricsPaneView : UserControl
{
    private static readonly SolidColorBrush WhiteBrush = new(Colors.White);
    private static readonly SolidColorBrush TransparentBrush = new(Colors.Transparent);
    private static readonly SolidColorBrush LargeHoverBgBrush = new(Color.FromArgb(24, 255, 255, 255));

    public static readonly DependencyProperty LargeStyleProperty =
        DependencyProperty.Register(
            nameof(LargeStyle),
            typeof(bool),
            typeof(LyricsPaneView),
            new PropertyMetadata(false, OnLargeStyleChanged));

    public bool LargeStyle
    {
        get => (bool)GetValue(LargeStyleProperty);
        set => SetValue(LargeStyleProperty, value);
    }

    private sealed class LyricLineVisual
    {
        public required int Index { get; init; }
        public required LyricLine Line { get; init; }
        public required Border Container { get; init; }
        public required TextBlock TextBlock { get; init; }
        public bool IsHovered { get; set; }
    }

    private readonly List<LyricLineVisual> _visuals = [];
    private readonly PointerEventHandler _wheelHandler;
    private DispatcherQueueTimer? _resumeAutoScrollTimer;

    private bool _subscribed;
    private bool _needsRebuild = true;
    private string? _renderedTrackId;
    private int _renderedLineCount = -1;
    private int _activeIndex = -1;
    private bool _userScrolling;
    private long _programmaticScrollGuardUntilTicks;

    private bool IsPaneVisible =>
        IsLoaded && Visibility == Visibility.Visible && ActualHeight > 0 && ActualWidth > 0;

    public LyricsPaneView()
    {
        InitializeComponent();
        _wheelHandler = OnScrollViewerPointerWheelChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        SizeChanged += OnPaneSizeChanged;
        ActualThemeChanged += (_, _) => ApplyAllLineStyles();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) => RefreshIfNeeded());
    }

    private void OnPaneSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height > 0 && e.NewSize.Width > 0)
        {
            RefreshIfNeeded();
        }
    }

    public void RefreshIfNeeded()
    {
        if (!IsPaneVisible) return;
        if (_needsRebuild)
        {
            RebuildLyrics(force: true);
            UpdateActiveLine(scrollIntoView: true, disableAnimation: true);
        }
        else if (!_userScrolling && _activeIndex >= 0)
        {
            ScrollToLine(_activeIndex, disableAnimation: true);
        }
    }

    private static void OnLargeStyleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is LyricsPaneView view)
        {
            view.ApplyLayoutStyle();
            view.ApplyAllLineStyles();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Player.LyricsChanged += OnLyricsChanged;
            app.Player.TrackChanged += OnTrackChanged;
            app.Player.PositionChanged += OnPositionChanged;
            app.Player.StateChanged += OnStateChanged;
            LyricsScrollViewer.AddHandler(UIElement.PointerWheelChangedEvent, _wheelHandler, handledEventsToo: true);
        }

        EnsureResumeTimer();
        ApplyLayoutStyle();
        _needsRebuild = true;
        if (IsPaneVisible)
        {
            RebuildLyrics(force: true);
            UpdateActiveLine(scrollIntoView: true, disableAnimation: true);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelResumeTimer();
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Player.LyricsChanged -= OnLyricsChanged;
            app.Player.TrackChanged -= OnTrackChanged;
            app.Player.PositionChanged -= OnPositionChanged;
            app.Player.StateChanged -= OnStateChanged;
            LyricsScrollViewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheelHandler);
        }
    }

    private void EnsureResumeTimer()
    {
        if (_resumeAutoScrollTimer is not null) return;
        _resumeAutoScrollTimer = DispatcherQueue.CreateTimer();
        _resumeAutoScrollTimer.Interval = TimeSpan.FromSeconds(3);
        _resumeAutoScrollTimer.IsRepeating = false;
        _resumeAutoScrollTimer.Tick += (_, _) =>
        {
            _userScrolling = false;
            if (_activeIndex >= 0)
            {
                ScrollToLine(_activeIndex, disableAnimation: false);
            }
        };
    }

    private void CancelResumeTimer()
    {
        _resumeAutoScrollTimer?.Stop();
    }

    private void PauseAutoScroll()
    {
        CancelResumeTimer();
        _userScrolling = true;
    }

    private void ScheduleResumeAutoScroll()
    {
        EnsureResumeTimer();
        _resumeAutoScrollTimer?.Stop();
        _resumeAutoScrollTimer?.Start();
    }

    private void ApplyLayoutStyle()
    {
        if (LargeStyle)
        {
            LyricsStackPanel.Padding = new Thickness(28, 64, 28, 84);
            LyricsStackPanel.Spacing = 14;
            LoadingText.Foreground = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255));
            EmptyIcon.Foreground = new SolidColorBrush(Color.FromArgb(115, 255, 255, 255));
            EmptyText.Foreground = new SolidColorBrush(Color.FromArgb(160, 255, 255, 255));
        }
        else
        {
            LyricsStackPanel.Padding = new Thickness(14, 20, 14, 32);
            LyricsStackPanel.Spacing = 6;
            LoadingText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");
            EmptyIcon.Foreground = GetResourceBrush("TextFillColorTertiaryBrush");
            EmptyText.Foreground = GetResourceBrush("TextFillColorSecondaryBrush");
        }
    }

    private void OnTrackChanged()
    {
        CancelResumeTimer();
        _userScrolling = false;
        _needsRebuild = true;
        if (!IsPaneVisible) return;
        RebuildLyrics(force: true);
        UpdateActiveLine(scrollIntoView: true, disableAnimation: true);
    }

    private void OnLyricsChanged()
    {
        _needsRebuild = true;
        if (!IsPaneVisible) return;
        RebuildLyrics(force: true);
        UpdateActiveLine(scrollIntoView: true, disableAnimation: true);
    }

    private void OnStateChanged()
    {
        if (!IsPaneVisible) return;
        var app = AppModel.Current;
        if (app is null) return;

        if (_needsRebuild || app.Player.LyricsLoading != LoadingRing.IsActive)
        {
            RebuildLyrics(force: _needsRebuild);
        }
        UpdateActiveLine(scrollIntoView: !_userScrolling, disableAnimation: false);
    }

    private void OnPositionChanged()
    {
        if (!IsPaneVisible) return;
        if (_needsRebuild)
        {
            RebuildLyrics(force: true);
        }
        UpdateActiveLine(scrollIntoView: !_userScrolling, disableAnimation: false);
    }

    private void RebuildLyrics(bool force)
    {
        var app = AppModel.Current;
        if (app is null) return;

        _needsRebuild = false;

        var player = app.Player;
        if (player.LyricsLoading)
        {
            LoadingPanel.Visibility = Visibility.Visible;
            LoadingRing.IsActive = true;
            EmptyPanel.Visibility = Visibility.Collapsed;
            LyricsScrollViewer.Visibility = Visibility.Collapsed;
            return;
        }

        LoadingPanel.Visibility = Visibility.Collapsed;
        LoadingRing.IsActive = false;

        var lines = player.CurrentLyrics;
        if (lines.Count == 0)
        {
            EmptyPanel.Visibility = Visibility.Visible;
            LyricsScrollViewer.Visibility = Visibility.Collapsed;
            _visuals.Clear();
            LyricsStackPanel.Children.Clear();
            _renderedTrackId = player.CurrentTrack?.Id;
            _renderedLineCount = 0;
            _activeIndex = -1;
            return;
        }

        EmptyPanel.Visibility = Visibility.Collapsed;
        LyricsScrollViewer.Visibility = Visibility.Visible;

        var trackId = player.CurrentTrack?.Id;
        if (!force && _renderedTrackId == trackId && _renderedLineCount == lines.Count)
        {
            return;
        }

        _renderedTrackId = trackId;
        _renderedLineCount = lines.Count;
        _activeIndex = -1;
        _visuals.Clear();
        LyricsStackPanel.Children.Clear();

        for (int i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var displayText = string.IsNullOrEmpty(line.Text) ? "···" : line.Text;

            var tb = new TextBlock
            {
                Text = displayText,
                TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            var container = new Border
            {
                CornerRadius = new CornerRadius(LargeStyle ? 10 : 8),
                Padding = LargeStyle ? new Thickness(12, 6, 12, 6) : new Thickness(8, 5, 8, 5),
                Background = TransparentBrush,
                Child = tb
            };

            var visual = new LyricLineVisual
            {
                Index = i,
                Line = line,
                Container = container,
                TextBlock = tb
            };

            if (line.TimeMs is not null)
            {
                container.PointerEntered += (_, _) =>
                {
                    visual.IsHovered = true;
                    ApplyLineStyle(visual, visual.Index == _activeIndex);
                    ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
                };
                container.PointerExited += (_, _) =>
                {
                    visual.IsHovered = false;
                    ApplyLineStyle(visual, visual.Index == _activeIndex);
                    ProtectedCursor = null;
                };
                container.Tapped += (_, _) =>
                {
                    if (visual.Line.TimeMs is { } ms)
                    {
                        CancelResumeTimer();
                        _userScrolling = false;
                        AppModel.Current?.Player.Seek(ms);
                        UpdateActiveLine(scrollIntoView: true, disableAnimation: false);
                    }
                };
            }

            ApplyLineStyle(visual, isActive: false);
            _visuals.Add(visual);
            LyricsStackPanel.Children.Add(container);
        }

        MarkProgrammaticScroll();
        LyricsScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void UpdateActiveLine(bool scrollIntoView, bool disableAnimation)
    {
        var app = AppModel.Current;
        if (app is null || _visuals.Count == 0) return;

        var lines = app.Player.CurrentLyrics;
        var pos = app.Player.PositionMs;
        var best = -1;
        for (int i = 0; i < lines.Count; i++)
        {
            if (lines[i].TimeMs is { } t && t <= pos + 180)
            {
                best = i;
            }
        }

        if (best == _activeIndex) return;

        var previous = _activeIndex;
        _activeIndex = best;

        if (previous >= 0 && previous < _visuals.Count)
        {
            ApplyLineStyle(_visuals[previous], isActive: false);
        }
        if (_activeIndex >= 0 && _activeIndex < _visuals.Count)
        {
            ApplyLineStyle(_visuals[_activeIndex], isActive: true);
            if (scrollIntoView && !_userScrolling)
            {
                ScrollToLine(_activeIndex, disableAnimation);
            }
        }
    }

    private void ApplyAllLineStyles()
    {
        foreach (var v in _visuals)
        {
            v.Container.CornerRadius = new CornerRadius(LargeStyle ? 10 : 8);
            v.Container.Padding = LargeStyle ? new Thickness(12, 6, 12, 6) : new Thickness(8, 5, 8, 5);
            ApplyLineStyle(v, v.Index == _activeIndex);
        }
    }

    private void ApplyLineStyle(LyricLineVisual visual, bool isActive)
    {
        var tb = visual.TextBlock;
        var container = visual.Container;

        if (LargeStyle)
        {
            tb.FontSize = isActive ? 27 : 20.5;
            tb.FontWeight = isActive ? FontWeights.Bold : FontWeights.SemiBold;
            tb.Foreground = WhiteBrush;
            tb.Opacity = isActive ? 1.0 : (visual.IsHovered ? 0.76 : 0.42);
            container.Background = visual.IsHovered ? LargeHoverBgBrush : TransparentBrush;
        }
        else
        {
            tb.FontSize = isActive ? 15.5 : 13.5;
            tb.FontWeight = isActive ? FontWeights.Bold : FontWeights.Normal;
            tb.Foreground = isActive
                ? GetResourceBrush("TextFillColorPrimaryBrush")
                : GetResourceBrush("TextFillColorSecondaryBrush");
            tb.Opacity = isActive ? 1.0 : (visual.IsHovered ? 0.95 : 0.80);
            container.Background = visual.IsHovered
                ? GetResourceBrush("SubtleFillColorSecondaryBrush")
                : TransparentBrush;
        }
    }

    private void ScrollToLine(int index, bool disableAnimation)
    {
        if (index < 0 || index >= _visuals.Count) return;
        // Never self-enqueue when collapsed/unmeasured: OnScrollViewerSizeChanged will scroll once ViewportHeight > 0.
        if (LyricsScrollViewer.ViewportHeight <= 0 || Visibility != Visibility.Visible)
        {
            return;
        }

        var container = _visuals[index].Container;
        try
        {
            var transform = container.TransformToVisual(LyricsStackPanel);
            var pos = transform.TransformPoint(new Point(0, 0));
            var targetOffset = pos.Y + (container.ActualHeight * 0.5) - (LyricsScrollViewer.ViewportHeight * 0.44);
            var clamped = Math.Clamp(targetOffset, 0.0, Math.Max(0.0, LyricsScrollViewer.ScrollableHeight));

            MarkProgrammaticScroll();
            LyricsScrollViewer.ChangeView(null, clamped, null, disableAnimation);
        }
        catch
        {
            // Visual tree may not be fully measured yet
        }
    }

    private void MarkProgrammaticScroll()
    {
        _programmaticScrollGuardUntilTicks = Stopwatch.GetTimestamp() + (long)(Stopwatch.Frequency * 0.55);
    }

    private bool IsInProgrammaticScrollGuard =>
        Stopwatch.GetTimestamp() <= _programmaticScrollGuardUntilTicks;

    private void OnScrollViewerSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Height <= 0) return;

        if (_needsRebuild)
        {
            RebuildLyrics(force: true);
            UpdateActiveLine(scrollIntoView: true, disableAnimation: true);
        }
        else if (!_userScrolling && _activeIndex >= 0)
        {
            ScrollToLine(_activeIndex, disableAnimation: true);
        }
    }

    private void OnScrollViewerPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        PauseAutoScroll();
        ScheduleResumeAutoScroll();
    }

    private void OnDirectManipulationStarted(object? sender, object e)
    {
        PauseAutoScroll();
    }

    private void OnDirectManipulationCompleted(object? sender, object e)
    {
        if (_userScrolling)
        {
            ScheduleResumeAutoScroll();
        }
    }

    private void OnScrollViewerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (IsInProgrammaticScrollGuard) return;

        if (e.IsIntermediate)
        {
            PauseAutoScroll();
        }
        else if (_userScrolling)
        {
            ScheduleResumeAutoScroll();
        }
    }

    private static Brush GetResourceBrush(string key)
    {
        if (Application.Current?.Resources.TryGetValue(key, out var val) == true && val is Brush brush)
        {
            return brush;
        }
        return new SolidColorBrush(Colors.Gray);
    }
}
