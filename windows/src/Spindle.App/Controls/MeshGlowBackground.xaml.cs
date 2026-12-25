using System.Numerics;
using Microsoft.Graphics.Canvas.Brushes;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace Spindle.App.Controls;

public sealed partial class MeshGlowBackground : UserControl
{
    private const float ColorTransitionDurationSeconds = 0.70f;
    private static readonly Color BaseColor = Color.FromArgb(255, 15, 15, 23); // #0F0F17

    private static readonly Color DefaultColor0 = Color.FromArgb(255, 61, 46, 107);  // (0.24, 0.18, 0.42)
    private static readonly Color DefaultColor1 = Color.FromArgb(255, 117, 41, 87);  // (0.46, 0.16, 0.34)
    private static readonly Color DefaultColor2 = Color.FromArgb(255, 31, 66, 107);  // (0.12, 0.26, 0.42)
    private static readonly Color DefaultColor3 = Color.FromArgb(255, 20, 23, 38);   // (0.08, 0.09, 0.15)

    public static readonly DependencyProperty Color0Property =
        DependencyProperty.Register(
            nameof(Color0),
            typeof(Color),
            typeof(MeshGlowBackground),
            new PropertyMetadata(DefaultColor0, OnPaletteColorChanged));

    public static readonly DependencyProperty Color1Property =
        DependencyProperty.Register(
            nameof(Color1),
            typeof(Color),
            typeof(MeshGlowBackground),
            new PropertyMetadata(DefaultColor1, OnPaletteColorChanged));

    public static readonly DependencyProperty Color2Property =
        DependencyProperty.Register(
            nameof(Color2),
            typeof(Color),
            typeof(MeshGlowBackground),
            new PropertyMetadata(DefaultColor2, OnPaletteColorChanged));

    public static readonly DependencyProperty Color3Property =
        DependencyProperty.Register(
            nameof(Color3),
            typeof(Color),
            typeof(MeshGlowBackground),
            new PropertyMetadata(DefaultColor3, OnPaletteColorChanged));

    public static readonly DependencyProperty IsAnimatingProperty =
        DependencyProperty.Register(
            nameof(IsAnimating),
            typeof(bool),
            typeof(MeshGlowBackground),
            new PropertyMetadata(true, OnAnimationStateChanged));

    public static readonly DependencyProperty IsGlowEnabledProperty =
        DependencyProperty.Register(
            nameof(IsGlowEnabled),
            typeof(bool),
            typeof(MeshGlowBackground),
            new PropertyMetadata(true, OnGlowEnabledChanged));

    public Color Color0
    {
        get => (Color)GetValue(Color0Property);
        set => SetValue(Color0Property, value);
    }

    public Color Color1
    {
        get => (Color)GetValue(Color1Property);
        set => SetValue(Color1Property, value);
    }

    public Color Color2
    {
        get => (Color)GetValue(Color2Property);
        set => SetValue(Color2Property, value);
    }

    public Color Color3
    {
        get => (Color)GetValue(Color3Property);
        set => SetValue(Color3Property, value);
    }

    public bool IsAnimating
    {
        get => (bool)GetValue(IsAnimatingProperty);
        set => SetValue(IsAnimatingProperty, value);
    }

    public bool IsGlowEnabled
    {
        get => (bool)GetValue(IsGlowEnabledProperty);
        set => SetValue(IsGlowEnabledProperty, value);
    }

    private readonly object _stateLock = new();

    private Color _from0 = DefaultColor0;
    private Color _from1 = DefaultColor1;
    private Color _from2 = DefaultColor2;
    private Color _from3 = DefaultColor3;

    private Color _to0 = DefaultColor0;
    private Color _to1 = DefaultColor1;
    private Color _to2 = DefaultColor2;
    private Color _to3 = DefaultColor3;

    private Color _current0 = DefaultColor0;
    private Color _current1 = DefaultColor1;
    private Color _current2 = DefaultColor2;
    private Color _current3 = DefaultColor3;

    private float _transitionElapsed = ColorTransitionDurationSeconds;
    private float _phaseSeconds;
    private bool _isAnimatingState = true;
    private bool _isGlowEnabledState = true;
    private bool _isSubscribed;
    private bool _isCanvasDetached;
    private bool _pausePostPending;

    public MeshGlowBackground()
    {
        InitializeComponent();
        AnimatedCanvas.TargetElapsedTime = TimeSpan.FromMilliseconds(42);
        AnimatedCanvas.Paused = true;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>
    /// Permanently removes the underlying Win2D CanvasAnimatedControl from the visual tree.
    /// Call only when the host control will not be re-loaded.
    /// </summary>
    public void DetachCanvas()
    {
        if (_isCanvasDetached) return;
        _isCanvasDetached = true;
        AnimatedCanvas.Paused = true;
        UnsubscribeCanvasEvents();
        AnimatedCanvas.RemoveFromVisualTree();
    }

    private static void OnPaletteColorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is MeshGlowBackground control)
        {
            control.BeginColorTransition();
        }
    }

    private static void OnAnimationStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MeshGlowBackground control) return;

        lock (control._stateLock)
        {
            control._isAnimatingState = control.IsAnimating;
        }

        control.SyncCanvasPausedState();
    }

    private static void OnGlowEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not MeshGlowBackground control) return;

        lock (control._stateLock)
        {
            control._isGlowEnabledState = control.IsGlowEnabled;
        }

        control.SyncCanvasPausedState();
        if (!control._isCanvasDetached)
        {
            control.AnimatedCanvas.Invalidate();
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isCanvasDetached) return;

        lock (_stateLock)
        {
            _isAnimatingState = IsAnimating;
            _isGlowEnabledState = IsGlowEnabled;
            _to0 = Color0;
            _to1 = Color1;
            _to2 = Color2;
            _to3 = Color3;
            if (_transitionElapsed >= ColorTransitionDurationSeconds)
            {
                _current0 = _from0 = _to0;
                _current1 = _from1 = _to1;
                _current2 = _from2 = _to2;
                _current3 = _from3 = _to3;
            }
        }

        if (!_isSubscribed)
        {
            AnimatedCanvas.Update += OnCanvasUpdate;
            AnimatedCanvas.Draw += OnCanvasDraw;
            _isSubscribed = true;
        }

        SyncCanvasPausedState();
        AnimatedCanvas.Invalidate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_isCanvasDetached) return;

        AnimatedCanvas.Paused = true;
        UnsubscribeCanvasEvents();
    }

    private void UnsubscribeCanvasEvents()
    {
        if (_isSubscribed)
        {
            AnimatedCanvas.Update -= OnCanvasUpdate;
            AnimatedCanvas.Draw -= OnCanvasDraw;
            _isSubscribed = false;
        }
    }

    private void BeginColorTransition()
    {
        var next0 = Color0;
        var next1 = Color1;
        var next2 = Color2;
        var next3 = Color3;

        lock (_stateLock)
        {
            _from0 = _current0;
            _from1 = _current1;
            _from2 = _current2;
            _from3 = _current3;

            _to0 = next0;
            _to1 = next1;
            _to2 = next2;
            _to3 = next3;

            if (IsLoaded && _isGlowEnabledState)
            {
                _transitionElapsed = 0f;
            }
            else
            {
                _from0 = _current0 = next0;
                _from1 = _current1 = next1;
                _from2 = _current2 = next2;
                _from3 = _current3 = next3;
                _transitionElapsed = ColorTransitionDurationSeconds;
            }
        }

        SyncCanvasPausedState();
        if (!_isCanvasDetached)
        {
            AnimatedCanvas.Invalidate();
        }
    }

    private void SyncCanvasPausedState()
    {
        if (_isCanvasDetached || !IsLoaded) return;

        bool shouldRun;
        lock (_stateLock)
        {
            var isTransitioning = _isGlowEnabledState && _transitionElapsed < ColorTransitionDurationSeconds;
            shouldRun = (_isGlowEnabledState && _isAnimatingState) || isTransitioning;
            _pausePostPending = false;
        }

        AnimatedCanvas.Paused = !shouldRun;
    }

    private void OnCanvasUpdate(ICanvasAnimatedControl sender, CanvasAnimatedUpdateEventArgs args)
    {
        var dt = Math.Clamp((float)args.Timing.ElapsedTime.TotalSeconds, 0f, 0.1f);
        var shouldPauseAfterUpdate = false;

        lock (_stateLock)
        {
            if (_isGlowEnabledState && _isAnimatingState)
            {
                _phaseSeconds += dt;
            }

            if (_transitionElapsed < ColorTransitionDurationSeconds)
            {
                _transitionElapsed = MathF.Min(_transitionElapsed + dt, ColorTransitionDurationSeconds);
                var rawT = _transitionElapsed / ColorTransitionDurationSeconds;
                var easedT = EaseInOutCubic(rawT);

                _current0 = LerpColor(_from0, _to0, easedT);
                _current1 = LerpColor(_from1, _to1, easedT);
                _current2 = LerpColor(_from2, _to2, easedT);
                _current3 = LerpColor(_from3, _to3, easedT);
            }

            if ((!_isGlowEnabledState || !_isAnimatingState)
                && _transitionElapsed >= ColorTransitionDurationSeconds
                && !_pausePostPending)
            {
                _pausePostPending = true;
                shouldPauseAfterUpdate = true;
            }
        }

        if (shouldPauseAfterUpdate)
        {
            DispatcherQueue.TryEnqueue(SyncCanvasPausedState);
        }
    }

    private void OnCanvasDraw(ICanvasAnimatedControl sender, CanvasAnimatedDrawEventArgs args)
    {
        var ds = args.DrawingSession;
        ds.Clear(BaseColor);

        var width = (float)sender.Size.Width;
        var height = (float)sender.Size.Height;
        if (width <= 1f || height <= 1f) return;

        Color c0, c1, c2, c3;
        float phase;
        bool glowEnabled;

        lock (_stateLock)
        {
            glowEnabled = _isGlowEnabledState;
            c0 = _current0;
            c1 = _current1;
            c2 = _current2;
            c3 = _current3;
            phase = _phaseSeconds;
        }

        if (!glowEnabled) return;

        // Slow organic sinusoidal orbital drift matching macOS MeshGradient cadence
        var t = phase * 0.20f;
        var dx = MathF.Sin(t) * 0.14f;
        var dy = MathF.Cos(t * 0.85f) * 0.14f;
        var dx2 = MathF.Cos(t * 0.63f + 1.15f) * 0.10f;
        var dy2 = MathF.Sin(t * 0.71f + 0.65f) * 0.10f;

        // Layer 5 overlapping soft radial gradient blobs to emulate a 3x3 mesh gradient glow
        DrawGlowBlob(
            ds,
            sender,
            new Vector2(width * (0.20f + dx * 0.75f), height * (0.22f + dy * 0.75f)),
            width * 0.74f,
            height * 0.74f,
            c0,
            peakOpacity: 0.72f);

        DrawGlowBlob(
            ds,
            sender,
            new Vector2(width * (0.78f - dx * 0.60f), height * (0.20f + dy2 * 0.85f)),
            width * 0.68f,
            height * 0.70f,
            c1,
            peakOpacity: 0.68f);

        DrawGlowBlob(
            ds,
            sender,
            new Vector2(width * (0.24f + dx2 * 0.90f), height * (0.70f - dy * 0.70f)),
            width * 0.72f,
            height * 0.70f,
            c2,
            peakOpacity: 0.66f);

        DrawGlowBlob(
            ds,
            sender,
            new Vector2(width * (0.50f + dx), height * (0.50f + dy)),
            width * 0.62f,
            height * 0.62f,
            c0,
            peakOpacity: 0.52f);

        DrawGlowBlob(
            ds,
            sender,
            new Vector2(width * (0.76f - dx * 0.55f), height * (0.78f - dy * 0.60f)),
            width * 0.70f,
            height * 0.68f,
            LerpColor(c3, c1, 0.35f),
            peakOpacity: 0.62f);

        // Subtle vertical vignette to preserve contrast for foreground lyrics and controls
        var vignetteStops = new CanvasGradientStop[]
        {
            new() { Position = 0.0f, Color = Color.FromArgb(71, 0, 0, 0) },   // 0.28
            new() { Position = 0.5f, Color = Color.FromArgb(107, 0, 0, 0) },  // 0.42
            new() { Position = 1.0f, Color = Color.FromArgb(158, 0, 0, 0) }   // 0.62
        };

        using var vignetteBrush = new CanvasLinearGradientBrush(sender, vignetteStops)
        {
            StartPoint = new Vector2(0f, 0f),
            EndPoint = new Vector2(0f, height)
        };

        ds.FillRectangle(0f, 0f, width, height, vignetteBrush);
    }

    private static void DrawGlowBlob(
        Microsoft.Graphics.Canvas.CanvasDrawingSession ds,
        ICanvasAnimatedControl resourceCreator,
        Vector2 center,
        float radiusX,
        float radiusY,
        Color color,
        float peakOpacity)
    {
        var stops = new CanvasGradientStop[]
        {
            new() { Position = 0.00f, Color = WithAlpha(color, peakOpacity) },
            new() { Position = 0.42f, Color = WithAlpha(color, peakOpacity * 0.54f) },
            new() { Position = 0.76f, Color = WithAlpha(color, peakOpacity * 0.16f) },
            new() { Position = 1.00f, Color = WithAlpha(color, 0.0f) }
        };

        using var brush = new CanvasRadialGradientBrush(resourceCreator, stops)
        {
            Center = center,
            RadiusX = radiusX,
            RadiusY = radiusY
        };

        ds.FillEllipse(center, radiusX, radiusY, brush);
    }

    private static float EaseInOutCubic(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t < 0.5f
            ? 4f * t * t * t
            : 1f - MathF.Pow(-2f * t + 2f, 3f) * 0.5f;
    }

    private static Color LerpColor(Color from, Color to, float t)
    {
        return Color.FromArgb(
            (byte)Math.Clamp(MathF.Round(from.A + (to.A - from.A) * t), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(from.R + (to.R - from.R) * t), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(from.G + (to.G - from.G) * t), 0f, 255f),
            (byte)Math.Clamp(MathF.Round(from.B + (to.B - from.B) * t), 0f, 255f));
    }

    private static Color WithAlpha(Color color, float opacity)
    {
        var scaled = (color.A / 255f) * opacity;
        var alpha = (byte)Math.Clamp(MathF.Round(scaled * 255f), 0f, 255f);
        return Color.FromArgb(alpha, color.R, color.G, color.B);
    }
}
