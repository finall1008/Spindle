using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed partial class ScrubProgressBar : UserControl
{
    private const double RestTrackHeight = 3.5;
    private const double ActiveTrackHeight = 5.0;
    private const double ThumbDiameter = 10.0;
    private static readonly Duration TransitionDuration = new(TimeSpan.FromMilliseconds(140));

    public static readonly DependencyProperty ValueProperty =
        DependencyProperty.Register(
            nameof(Value),
            typeof(double),
            typeof(ScrubProgressBar),
            new PropertyMetadata(0.0, OnLayoutDependencyPropertyChanged));

    public static readonly DependencyProperty MaximumProperty =
        DependencyProperty.Register(
            nameof(Maximum),
            typeof(double),
            typeof(ScrubProgressBar),
            new PropertyMetadata(1.0, OnLayoutDependencyPropertyChanged));

    public static readonly DependencyProperty IsDisabledProperty =
        DependencyProperty.Register(
            nameof(IsDisabled),
            typeof(bool),
            typeof(ScrubProgressBar),
            new PropertyMetadata(false, OnAppearanceDependencyPropertyChanged));

    public static readonly DependencyProperty IsDarkSurfaceProperty =
        DependencyProperty.Register(
            nameof(IsDarkSurface),
            typeof(bool),
            typeof(ScrubProgressBar),
            new PropertyMetadata(false, OnAppearanceDependencyPropertyChanged));

    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public bool IsDisabled
    {
        get => (bool)GetValue(IsDisabledProperty);
        set => SetValue(IsDisabledProperty, value);
    }

    public bool IsDarkSurface
    {
        get => (bool)GetValue(IsDarkSurfaceProperty);
        set => SetValue(IsDarkSurfaceProperty, value);
    }

    public event Action<double>? ScrubChanged;
    public event Action<double>? ScrubCompleted;

    private bool _isHovered;
    private bool _isDragging;
    private bool _lastVisualActive;
    private uint? _capturedPointerId;
    private double _dragValue;
    private Storyboard? _activeStoryboard;

    public ScrubProgressBar()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    private static void OnLayoutDependencyPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScrubProgressBar bar && !bar._isDragging)
        {
            bar.UpdateProgressLayout();
        }
    }

    private static void OnAppearanceDependencyPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrubProgressBar bar) return;

        if (bar.IsDisabled && bar._isDragging)
        {
            bar.EndDrag(emitCompleted: false);
        }

        bar.UpdateCursor();
        bar.UpdateBrushes();
        bar.UpdateActiveVisualState(animate: true);
        bar.UpdateProgressLayout();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateCursor();
        UpdateBrushes();
        UpdateActiveVisualState(animate: false);
        UpdateProgressLayout();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _activeStoryboard?.Stop();
        _activeStoryboard = null;
        if (_isDragging)
        {
            EndDrag(emitCompleted: false);
        }
        _isHovered = false;
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        UpdateBrushes();
    }

    private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateProgressLayout();
    }

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        UpdateCursor();
        UpdateActiveVisualState(animate: true);
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        UpdateCursor();
        UpdateActiveVisualState(animate: true);
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (IsDisabled) return;

        var point = e.GetCurrentPoint(RootGrid);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _isDragging = true;
        _capturedPointerId = e.Pointer.PointerId;
        RootGrid.CapturePointer(e.Pointer);

        _dragValue = ComputeValueForX(point.Position.X);
        UpdateActiveVisualState(animate: true);
        UpdateProgressLayout();

        ScrubChanged?.Invoke(_dragValue);
        e.Handled = true;
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || IsDisabled) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        var point = e.GetCurrentPoint(RootGrid);
        _dragValue = ComputeValueForX(point.Position.X);
        UpdateProgressLayout();

        ScrubChanged?.Invoke(_dragValue);
        e.Handled = true;
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        var point = e.GetCurrentPoint(RootGrid);
        _dragValue = ComputeValueForX(point.Position.X);
        RootGrid.ReleasePointerCapture(e.Pointer);

        EndDrag(emitCompleted: true);
        e.Handled = true;
    }

    private void OnRootPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        RootGrid.ReleasePointerCapture(e.Pointer);
        EndDrag(emitCompleted: true);
    }

    private void OnRootPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        EndDrag(emitCompleted: true);
    }

    private void EndDrag(bool emitCompleted)
    {
        var finalValue = _dragValue;
        _isDragging = false;
        _capturedPointerId = null;

        UpdateActiveVisualState(animate: true);
        UpdateProgressLayout();

        if (emitCompleted)
        {
            ScrubCompleted?.Invoke(finalValue);
        }
    }

    private double ComputeValueForX(double x)
    {
        var width = Math.Max(RootGrid.ActualWidth, 1.0);
        var max = SafeMaximum();
        var ratio = Math.Clamp(x / width, 0.0, 1.0);
        return ratio * max;
    }

    private double SafeMaximum()
    {
        var max = Maximum;
        return double.IsFinite(max) && max > 0.0 ? max : 0.0;
    }

    private double ComputeFraction()
    {
        var max = SafeMaximum();
        if (max <= 0.0) return 0.0;

        var current = _isDragging ? _dragValue : Value;
        if (!double.IsFinite(current)) return 0.0;

        return Math.Clamp(current / max, 0.0, 1.0);
    }

    private void UpdateProgressLayout()
    {
        var width = RootGrid.ActualWidth;
        if (width <= 0.0 || !double.IsFinite(width))
        {
            FillBorder.Width = 0.0;
            ThumbTransform.TranslateX = 0.0;
            return;
        }

        var fraction = ComputeFraction();
        var fillWidth = Math.Max(0.0, width * fraction);
        FillBorder.Width = fillWidth;

        var maxThumbX = Math.Max(0.0, width - ThumbDiameter);
        ThumbTransform.TranslateX = Math.Clamp(fillWidth - ThumbDiameter * 0.5, 0.0, maxThumbX);
    }

    private void UpdateActiveVisualState(bool animate)
    {
        var active = (_isHovered || _isDragging) && !IsDisabled;
        if (animate && active == _lastVisualActive) return;
        _lastVisualActive = active;

        var targetHeight = active ? ActiveTrackHeight : RestTrackHeight;
        var targetOpacity = active ? 1.0 : 0.0;
        var targetScale = active ? 1.0 : 0.5;

        _activeStoryboard?.Stop();
        _activeStoryboard = null;

        if (!animate)
        {
            TrackBorder.Height = targetHeight;
            FillBorder.Height = targetHeight;
            ThumbContainer.Opacity = targetOpacity;
            ThumbTransform.ScaleX = targetScale;
            ThumbTransform.ScaleY = targetScale;
            return;
        }

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var sb = new Storyboard();

        AddAnimation(sb, TrackBorder, "Height", targetHeight, ease, dependent: true);
        AddAnimation(sb, FillBorder, "Height", targetHeight, ease, dependent: true);
        AddAnimation(sb, ThumbContainer, "Opacity", targetOpacity, ease, dependent: false);
        AddAnimation(sb, ThumbTransform, "ScaleX", targetScale, ease, dependent: false);
        AddAnimation(sb, ThumbTransform, "ScaleY", targetScale, ease, dependent: false);

        _activeStoryboard = sb;
        sb.Begin();
    }

    private static void AddAnimation(
        Storyboard sb,
        DependencyObject target,
        string propertyPath,
        double to,
        EasingFunctionBase easing,
        bool dependent)
    {
        var anim = new DoubleAnimation
        {
            To = to,
            Duration = TransitionDuration,
            EasingFunction = easing,
            EnableDependentAnimation = dependent
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, propertyPath);
        sb.Children.Add(anim);
    }

    private void UpdateCursor()
    {
        ProtectedCursor = !IsDisabled && (_isHovered || _isDragging)
            ? InputSystemCursor.Create(InputSystemCursorShape.Hand)
            : null;
    }

    private void UpdateBrushes()
    {
        var isDark = IsDarkSurface || ActualTheme == ElementTheme.Dark;
        var accent = ResolveAccentColor(isDark);

        if (IsDarkSurface)
        {
            TrackBorder.Background = new SolidColorBrush(Color.FromArgb(56, 255, 255, 255));
            FillBorder.Background = IsDisabled
                ? new SolidColorBrush(Color.FromArgb(72, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(245, 255, 255, 255));
            ThumbEllipse.Fill = new SolidColorBrush(Colors.White);
            ThumbEllipse.Stroke = new SolidColorBrush(Color.FromArgb(72, 0, 0, 0));
        }
        else
        {
            TrackBorder.Background = isDark
                ? new SolidColorBrush(Color.FromArgb(42, 255, 255, 255))
                : new SolidColorBrush(Color.FromArgb(36, 0, 0, 0));

            FillBorder.Background = IsDisabled
                ? new SolidColorBrush(isDark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(64, 0, 0, 0))
                : new SolidColorBrush(accent);

            ThumbEllipse.Fill = new SolidColorBrush(Colors.White);
            ThumbEllipse.Stroke = new SolidColorBrush(Color.FromArgb(168, accent.R, accent.G, accent.B));
        }
    }

    private static Color ResolveAccentColor(bool isDark)
    {
        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            var themedKey = isDark ? "SystemAccentColorLight2" : "SystemAccentColorDark1";
            if (resources.TryGetValue(themedKey, out var themedObj) && themedObj is Color themedColor)
            {
                return themedColor;
            }

            if (resources.TryGetValue("SystemAccentColor", out var accentObj) && accentObj is Color accentColor)
            {
                return accentColor;
            }

            if (resources.TryGetValue("AccentFillColorDefaultBrush", out var brushObj)
                && brushObj is SolidColorBrush solidBrush)
            {
                return solidBrush.Color;
            }
        }

        return isDark
            ? Color.FromArgb(255, 96, 205, 255)
            : Color.FromArgb(255, 0, 103, 192);
    }
}
