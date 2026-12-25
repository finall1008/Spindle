using System.Numerics;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Audio;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed partial class EqualizerGraphControl : UserControl
{
    private const float VerticalPadding = 12f;

    public static readonly DependencyProperty GainsProperty =
        DependencyProperty.Register(
            nameof(Gains),
            typeof(float[]),
            typeof(EqualizerGraphControl),
            new PropertyMetadata(null, OnGainsChanged));

    public static readonly DependencyProperty IsEqEnabledProperty =
        DependencyProperty.Register(
            nameof(IsEqEnabled),
            typeof(bool),
            typeof(EqualizerGraphControl),
            new PropertyMetadata(true, OnVisualPropertyChanged));

    public static readonly DependencyProperty ActiveBandProperty =
        DependencyProperty.Register(
            nameof(ActiveBand),
            typeof(int?),
            typeof(EqualizerGraphControl),
            new PropertyMetadata(null, OnVisualPropertyChanged));

    public float[] Gains
    {
        get => (float[]?)GetValue(GainsProperty) ?? EqualizerPreset.Flat.Gains();
        set => SetValue(GainsProperty, value);
    }

    public bool IsEqEnabled
    {
        get => (bool)GetValue(IsEqEnabledProperty);
        set => SetValue(IsEqEnabledProperty, value);
    }

    public int? ActiveBand
    {
        get => (int?)GetValue(ActiveBandProperty);
        set => SetValue(ActiveBandProperty, value);
    }

    public event Action<int, float>? BandGainChanged;
    public event Action<int?>? ActiveBandChanged;

    private readonly float[] _displayGains = new float[EqualizerBands.Count];
    private CanvasStrokeStyle? _roundCapStrokeStyle;
    private CanvasStrokeStyle? _curveStrokeStyle;
    private bool _isDrawSubscribed;
    private bool _isCanvasDetached;
    private int? _dragBand;
    private int? _hoverBand;
    private uint? _capturedPointerId;

    public EqualizerGraphControl()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    /// <summary>
    /// Forces a canvas redraw (useful if a caller mutates the Gains array in place).
    /// </summary>
    public void InvalidateGraph()
    {
        SyncDisplayGainsFromProperty();
        if (!_isCanvasDetached)
        {
            GraphCanvas.Invalidate();
        }
    }

    /// <summary>
    /// Permanently removes the underlying Win2D CanvasControl from the visual tree to release GPU resources immediately.
    /// Call only when the host control will not be re-loaded.
    /// </summary>
    public void DetachCanvas()
    {
        if (_isCanvasDetached) return;
        _isCanvasDetached = true;
        UnsubscribeDraw();
        DisposeStrokeStyles();
        GraphCanvas.RemoveFromVisualTree();
    }

    private static void OnGainsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EqualizerGraphControl ctrl)
        {
            ctrl.SyncDisplayGainsFromProperty();
            if (!ctrl._isCanvasDetached)
            {
                ctrl.GraphCanvas.Invalidate();
            }
        }
    }

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is EqualizerGraphControl ctrl && !ctrl._isCanvasDetached)
        {
            ctrl.GraphCanvas.Invalidate();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isCanvasDetached) return;

        SyncDisplayGainsFromProperty();
        EnsureStrokeStyles();
        if (!_isDrawSubscribed)
        {
            GraphCanvas.Draw += OnCanvasDraw;
            _isDrawSubscribed = true;
        }
        GraphCanvas.Invalidate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_dragBand.HasValue)
        {
            FinishDrag();
        }
        _hoverBand = null;
        ProtectedCursor = null;

        // Unhook Draw delegate on Unloaded to break WinRT/managed reference cycles while keeping the control reusable if re-loaded.
        UnsubscribeDraw();
        DisposeStrokeStyles();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        if (!_isCanvasDetached)
        {
            GraphCanvas.Invalidate();
        }
    }

    private void UnsubscribeDraw()
    {
        if (_isDrawSubscribed)
        {
            GraphCanvas.Draw -= OnCanvasDraw;
            _isDrawSubscribed = false;
        }
    }

    private void EnsureStrokeStyles()
    {
        _roundCapStrokeStyle ??= new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round
        };

        _curveStrokeStyle ??= new CanvasStrokeStyle
        {
            StartCap = CanvasCapStyle.Round,
            EndCap = CanvasCapStyle.Round,
            LineJoin = CanvasLineJoin.Round
        };
    }

    private void DisposeStrokeStyles()
    {
        _roundCapStrokeStyle?.Dispose();
        _roundCapStrokeStyle = null;
        _curveStrokeStyle?.Dispose();
        _curveStrokeStyle = null;
    }

    private void SyncDisplayGainsFromProperty()
    {
        var source = (float[]?)GetValue(GainsProperty);
        for (int i = 0; i < EqualizerBands.Count; i++)
        {
            var raw = source is not null && i < source.Length ? source[i] : 0f;
            _displayGains[i] = float.IsFinite(raw)
                ? Math.Clamp(raw, EqualizerBands.MinDb, EqualizerBands.MaxDb)
                : 0f;
        }
    }

    private void OnCanvasDraw(CanvasControl sender, CanvasDrawEventArgs args)
    {
        var width = (float)sender.Size.Width;
        var height = (float)sender.Size.Height;
        if (width <= 1f || height <= 1f) return;

        EnsureStrokeStyles();

        var ds = args.DrawingSession;
        var top = VerticalPadding;
        var bottom = height - VerticalPadding;
        var usable = MathF.Max(bottom - top, 1f);
        var colWidth = width / EqualizerBands.Count;
        var dbSpan = EqualizerBands.MaxDb - EqualizerBands.MinDb;
        var zeroY = top + (EqualizerBands.MaxDb / dbSpan) * usable;

        var isDark = ActualTheme == ElementTheme.Dark;
        var primary = isDark ? Colors.White : Colors.Black;
        var enabled = IsEqEnabled;
        var systemAccent = ResolveAccentColor(isDark);
        var accent = enabled ? systemAccent : WithAlpha(primary, isDark ? 0.48 : 0.42);

        // 1. Five horizontal grid lines (+12, +6, 0 emphasized, -6, -12 dB)
        for (int i = 0; i <= 4; i++)
        {
            var y = top + usable * i / 4f;
            var isZeroLine = i == 2;
            var lineColor = WithAlpha(primary, isZeroLine ? 0.24 : 0.10);
            var lineWidth = isZeroLine ? 1.4f : 1.0f;
            ds.DrawLine(new Vector2(0f, y), new Vector2(width, y), lineColor, lineWidth);
        }

        // 2. Ten vertical rails + gain bars from 0 dB center line
        Span<Vector2> points = stackalloc Vector2[EqualizerBands.Count];
        var railColor = WithAlpha(primary, enabled ? 0.09 : 0.05);
        var barColor = WithAlpha(accent, enabled ? 0.42 : 0.22);

        for (int band = 0; band < EqualizerBands.Count; band++)
        {
            var x = colWidth * (band + 0.5f);
            var gain = Math.Clamp(_displayGains[band], EqualizerBands.MinDb, EqualizerBands.MaxDb);
            var fraction = (EqualizerBands.MaxDb - gain) / dbSpan;
            var y = top + usable * fraction;
            points[band] = new Vector2(x, y);

            ds.DrawLine(new Vector2(x, top), new Vector2(x, bottom), railColor, 3.0f, _roundCapStrokeStyle);

            if (MathF.Abs(gain) > 0.01f)
            {
                ds.DrawLine(new Vector2(x, zeroY), new Vector2(x, y), barColor, 4.5f, _roundCapStrokeStyle);
            }
        }

        // 3. Smooth cubic Bezier frequency response curve + vertical gradient area fill
        using (var curveBuilder = new CanvasPathBuilder(sender))
        using (var areaBuilder = new CanvasPathBuilder(sender))
        {
            var first = points[0];
            var last = points[EqualizerBands.Count - 1];

            curveBuilder.BeginFigure(first);
            areaBuilder.BeginFigure(first);

            for (int i = 1; i < EqualizerBands.Count; i++)
            {
                var prev = points[i - 1];
                var cur = points[i];
                var midX = (prev.X + cur.X) * 0.5f;
                var c1 = new Vector2(midX, prev.Y);
                var c2 = new Vector2(midX, cur.Y);
                curveBuilder.AddCubicBezier(c1, c2, cur);
                areaBuilder.AddCubicBezier(c1, c2, cur);
            }

            curveBuilder.EndFigure(CanvasFigureLoop.Open);

            areaBuilder.AddLine(new Vector2(last.X, bottom));
            areaBuilder.AddLine(new Vector2(first.X, bottom));
            areaBuilder.EndFigure(CanvasFigureLoop.Closed);

            using var curveGeometry = CanvasGeometry.CreatePath(curveBuilder);
            using var areaGeometry = CanvasGeometry.CreatePath(areaBuilder);

            var gradientStops = new CanvasGradientStop[]
            {
                new() { Position = 0.0f, Color = WithAlpha(accent, enabled ? 0.28 : 0.12) },
                new() { Position = 1.0f, Color = WithAlpha(accent, 0.01) }
            };

            using var areaBrush = new CanvasLinearGradientBrush(sender, gradientStops)
            {
                StartPoint = new Vector2(0f, top),
                EndPoint = new Vector2(0f, bottom)
            };

            ds.FillGeometry(areaGeometry, areaBrush);
            ds.DrawGeometry(curveGeometry, accent, 2.2f, _curveStrokeStyle);
        }

        // 4. Circular drag handles with white fill, accent stroke, center dot, and active halo
        var activeBand = _dragBand ?? ActiveBand;
        for (int band = 0; band < EqualizerBands.Count; band++)
        {
            var pt = points[band];
            var isActive = activeBand == band;
            var isHovered = !isActive && _dragBand is null && _hoverBand == band;

            if (isActive)
            {
                ds.FillCircle(pt, 12.0f, WithAlpha(accent, 0.22));
            }
            else if (isHovered)
            {
                ds.FillCircle(pt, 10.0f, WithAlpha(accent, 0.12));
            }

            ds.FillCircle(pt, 6.5f, Colors.White);
            ds.DrawCircle(pt, 6.5f, accent, 2.2f);
            ds.FillCircle(pt, 2.0f, accent);
        }
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(RootGrid);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        var band = BandForX(point.Position.X);
        _dragBand = band;
        _hoverBand = band;
        _capturedPointerId = e.Pointer.PointerId;
        RootGrid.CapturePointer(e.Pointer);

        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        SetActiveBand(band);
        ApplyGainAtY(band, point.Position.Y);

        e.Handled = true;
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(RootGrid);

        if (_dragBand is int lockedBand)
        {
            if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;
            ApplyGainAtY(lockedBand, point.Position.Y);
            e.Handled = true;
            return;
        }

        var hovered = BandForX(point.Position.X);
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.Hand);
        if (_hoverBand != hovered)
        {
            _hoverBand = hovered;
            if (!_isCanvasDetached)
            {
                GraphCanvas.Invalidate();
            }
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_dragBand is not int lockedBand) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        var point = e.GetCurrentPoint(RootGrid);
        ApplyGainAtY(lockedBand, point.Position.Y);
        RootGrid.ReleasePointerCapture(e.Pointer);
        FinishDrag();
        e.Handled = true;
    }

    private void OnRootPointerCanceled(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragBand.HasValue) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        RootGrid.ReleasePointerCapture(e.Pointer);
        FinishDrag();
    }

    private void OnRootPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_dragBand.HasValue) return;
        if (_capturedPointerId is uint id && e.Pointer.PointerId != id) return;

        FinishDrag();
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_dragBand.HasValue) return;

        ProtectedCursor = null;
        if (_hoverBand is not null)
        {
            _hoverBand = null;
            if (!_isCanvasDetached)
            {
                GraphCanvas.Invalidate();
            }
        }
    }

    private void FinishDrag()
    {
        _dragBand = null;
        _capturedPointerId = null;
        SetActiveBand(null);

        if (!_isCanvasDetached)
        {
            GraphCanvas.Invalidate();
        }
    }

    private void SetActiveBand(int? band)
    {
        if (ActiveBand != band)
        {
            ActiveBand = band;
            ActiveBandChanged?.Invoke(band);
        }
    }

    private void ApplyGainAtY(int band, double y)
    {
        var db = GainForY(y);
        var changed = MathF.Abs(_displayGains[band] - db) > 1e-4f;
        _displayGains[band] = db;

        if (!_isCanvasDetached)
        {
            GraphCanvas.Invalidate();
        }

        if (changed)
        {
            BandGainChanged?.Invoke(band, db);
        }
    }

    private int BandForX(double x)
    {
        var width = Math.Max(RootGrid.ActualWidth, 1.0);
        var computed = (int)Math.Floor((x / width) * EqualizerBands.Count);
        return Math.Clamp(computed, 0, EqualizerBands.Count - 1);
    }

    private float GainForY(double y)
    {
        var height = Math.Max(RootGrid.ActualHeight, 1.0);
        var usable = Math.Max(height - VerticalPadding * 2.0, 1.0);
        var fraction = Math.Clamp(1.0 - (y - VerticalPadding) / usable, 0.0, 1.0);
        var raw = EqualizerBands.MinDb + (float)fraction * (EqualizerBands.MaxDb - EqualizerBands.MinDb);
        var stepped = MathF.Round(raw / EqualizerBands.StepDb) * EqualizerBands.StepDb;
        return stepped == 0f ? 0f : Math.Clamp(stepped, EqualizerBands.MinDb, EqualizerBands.MaxDb);
    }

    private static Color WithAlpha(Color color, double opacity)
    {
        var alpha = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0.0, 255.0);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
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
