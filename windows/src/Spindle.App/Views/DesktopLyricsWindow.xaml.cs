using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Settings;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;

namespace Spindle.App.Views;

/// <summary>
/// Pure WinUI 3 SystemBackdrop that renders a truly transparent Windows.UI.Composition surface so the
/// floating lyrics window supports both zero-background transparent text and customizable card mode.
/// </summary>
internal sealed class TransparentWinUIBackdrop : SystemBackdrop
{
    private static object? _dispatcherQueueController;
    private Windows.UI.Composition.Compositor? _compositor;
    private Windows.UI.Composition.CompositionColorBrush? _brush;

    private static void EnsureWindowsDispatcherQueue()
    {
        if (Windows.System.DispatcherQueue.GetForCurrentThread() is not null)
            return;

        var options = new DispatcherQueueOptions
        {
            DwSize = Marshal.SizeOf<DispatcherQueueOptions>(),
            ThreadType = 2, // DQTYPE_THREAD_CURRENT
            ApartmentType = 2 // DQTAT_COM_STA
        };
        CreateDispatcherQueueController(options, out _dispatcherQueueController);
    }

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        EnsureWindowsDispatcherQueue();
        _compositor ??= new Windows.UI.Composition.Compositor();
        _brush ??= _compositor.CreateColorBrush(Color.FromArgb(0, 0, 0, 0));
        connectedTarget.SystemBackdrop = _brush;
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        disconnectedTarget.SystemBackdrop = null;
        _brush?.Dispose();
        _brush = null;
        _compositor?.Dispose();
        _compositor = null;
        base.OnTargetDisconnected(disconnectedTarget);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DispatcherQueueOptions
    {
        public int DwSize;
        public int ThreadType;
        public int ApartmentType;
    }

    [DllImport("CoreMessaging.dll")]
    private static extern int CreateDispatcherQueueController(
        DispatcherQueueOptions options,
        [MarshalAs(UnmanagedType.IUnknown)] out object? dispatcherQueueController);
}

/// <summary>
/// Pure WinUI 3 floating desktop / taskbar lyrics window with true transparent background toggle,
/// customizable font size, text color, background opacity, subtitle toggle, taskbar snap,
/// free drag-to-move, hover Fluent controls, and Win32 click-through lock.
/// </summary>
public sealed partial class DesktopLyricsWindow : Window
{
    private const int DefaultLogicalWidth = 760;
    private const int DefaultLogicalHeight = 96;
    private const int DefaultBottomMargin = 20;

    private const int GwlStyle = -16;
    private const int GwlExStyle = -20;
    private const nint WsCaption = 0x00C00000;
    private const nint WsThickFrame = 0x00040000;
    private const nint WsExTransparent = 0x00000020;
    private const nint WsExToolWindow = 0x00000080;
    private const nint WsExAppWindow = 0x00040000;
    private const nint WsExLayered = 0x00080000;

    private const uint LwaAlpha = 0x00000002;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;
    private const uint SwpFrameChanged = 0x0020;

    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaBorderColor = 34;
    private const int DwmwcpDoNotRound = 1;
    private const int DwmwcpRound = 2;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    private readonly AppModel _model;
    private readonly nint _hwnd;

    private bool _isLocked;
    private bool _isHovered;
    private bool _isDragging;
    private bool _isClosed;
    private NativePoint _dragStartCursor;
    private PointInt32 _dragStartWindowPos;

    public bool IsLocked => _isLocked;
    public bool IsClosed => _isClosed;

    public DesktopLyricsWindow()
        : this(AppModel.Current)
    {
    }

    public DesktopLyricsWindow(AppModel model)
    {
        _model = model;
        InitializeComponent();

        _hwnd = WindowNative.GetWindowHandle(this);
        SystemBackdrop = new TransparentWinUIBackdrop();

        ConfigureWindowChrome();
        RestoreOrComputePosition();

        _model.Player.ActiveLyricChanged += OnPlayerContentChanged;
        _model.Player.TrackChanged += OnPlayerContentChanged;
        _model.Player.StateChanged += OnPlayerStateChanged;
        _model.Settings.PropertyChanged += OnSettingsPropertyChanged;
        Closed += OnWindowClosed;

        RefreshLyricsText();
        RefreshPlayPauseGlyph();
        ApplyVisualStyle();
        SetLocked(_model.Settings.DesktopLyricsLocked);
    }

    public void ShowWithoutActivating()
    {
        if (_isClosed) return;
        try
        {
            AppWindow.Show(false);
        }
        catch
        {
            Activate();
        }
    }

    public void HideWindow()
    {
        if (_isClosed) return;
        try
        {
            AppWindow.Hide();
        }
        catch { }
    }

    public void SetLocked(bool locked)
    {
        if (_isClosed) return;
        _isLocked = locked;
        if (locked)
        {
            _isDragging = false;
            _isHovered = false;
            SetToolbarVisible(false);
        }

        if (_hwnd != 0)
        {
            try
            {
                var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle);
                exStyle |= WsExToolWindow | WsExLayered;
                exStyle &= ~WsExAppWindow;

                if (locked)
                    exStyle |= WsExTransparent;
                else
                    exStyle &= ~WsExTransparent;

                SetWindowLongPtr(_hwnd, GwlExStyle, exStyle);
                SetLayeredWindowAttributes(_hwnd, 0, 255, LwaAlpha);
                SetWindowPos(_hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch { }
        }

        ApplyVisualStyle();
    }

    public void SnapToTaskbar()
    {
        if (_isClosed || _hwnd == 0) return;

        var taskbarHwnd = FindWindowW("Shell_TrayWnd", null);
        if (taskbarHwnd != 0 && GetWindowRect(taskbarHwnd, out var tbRect))
        {
            var size = AppWindow.Size;
            var tbWidth = tbRect.Right - tbRect.Left;
            var tbHeight = tbRect.Bottom - tbRect.Top;
            var x = tbRect.Left + Math.Max(16, (tbWidth - size.Width) / 2);
            var y = tbRect.Top + (tbHeight - size.Height) / 2;
            AppWindow.Move(new PointInt32(x, y));
            _model.Settings.DesktopLyricsPositionX = x;
            _model.Settings.DesktopLyricsPositionY = y;
        }
        else
        {
            ResetToBottomCenter();
            return;
        }

        _model.Settings.DesktopLyricsShowBackground = false;
        _model.Settings.DesktopLyricsShowSubtitle = false;
        _model.Settings.DesktopLyricsEnabled = true;
        ApplyVisualStyle();
        RefreshLyricsText();
    }

    public void ResetToBottomCenter()
    {
        if (_isClosed) return;
        _model.Settings.DesktopLyricsPositionX = null;
        _model.Settings.DesktopLyricsPositionY = null;
        PositionAtBottomCenter();
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        AppWindow.IsShownInSwitchers = false;

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.SetBorderAndTitleBar(false, false);
        }

        var scale = GetScaleFactor();
        AppWindow.Resize(new SizeInt32(
            (int)Math.Round(DefaultLogicalWidth * scale),
            (int)Math.Round(DefaultLogicalHeight * scale)));

        if (_hwnd != 0)
        {
            try
            {
                // Strip any residual frame chrome so DWM produces zero border/shadow around transparent mode
                var style = GetWindowLongPtr(_hwnd, GwlStyle);
                style &= ~(WsCaption | WsThickFrame);
                SetWindowLongPtr(_hwnd, GwlStyle, style);

                var exStyle = GetWindowLongPtr(_hwnd, GwlExStyle);
                exStyle |= WsExToolWindow | WsExLayered;
                exStyle &= ~WsExAppWindow;
                SetWindowLongPtr(_hwnd, GwlExStyle, exStyle);
                SetLayeredWindowAttributes(_hwnd, 0, 255, LwaAlpha);

                var margins = new Margins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                DwmExtendFrameIntoClientArea(_hwnd, ref margins);

                uint noBorder = DwmwaColorNone;
                DwmSetWindowAttribute(_hwnd, DwmwaBorderColor, ref noBorder, sizeof(uint));

                int corner = DwmwcpDoNotRound;
                DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

                SetWindowPos(_hwnd, 0, 0, 0, 0, 0, SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
            }
            catch { }
        }
    }

    private void RestoreOrComputePosition()
    {
        if (_model.Settings.DesktopLyricsPositionX is { } sx &&
            _model.Settings.DesktopLyricsPositionY is { } sy)
        {
            AppWindow.Move(new PointInt32(sx, sy));
            return;
        }
        PositionAtBottomCenter();
    }

    private void PositionAtBottomCenter()
    {
        try
        {
            var displayArea = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
            var work = displayArea.WorkArea;
            var size = AppWindow.Size;
            var scale = GetScaleFactor();
            var x = work.X + Math.Max(0, (work.Width - size.Width) / 2);
            var y = work.Y + Math.Max(0, work.Height - size.Height - (int)Math.Round(DefaultBottomMargin * scale));
            AppWindow.Move(new PointInt32(x, y));
        }
        catch { }
    }

    private double GetScaleFactor()
    {
        try
        {
            var dpi = _hwnd != 0 ? GetDpiForWindow(_hwnd) : 96u;
            return dpi > 0 ? dpi / 96.0 : 1.0;
        }
        catch
        {
            return 1.0;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsStore.DesktopLyricsShowBackground)
            or nameof(SettingsStore.DesktopLyricsBackgroundOpacity)
            or nameof(SettingsStore.DesktopLyricsFontSize)
            or nameof(SettingsStore.DesktopLyricsTextColor)
            or nameof(SettingsStore.DesktopLyricsShowSubtitle))
        {
            RunOnUi(() =>
            {
                ApplyVisualStyle();
                RefreshLyricsText();
            });
        }
    }

    private void ApplyVisualStyle()
    {
        if (_isClosed) return;

        var s = _model.Settings;
        var showHoverChrome = _isHovered && !_isLocked;
        var showBg = s.DesktopLyricsShowBackground || showHoverChrome;

        if (showBg)
        {
            var opacity = s.DesktopLyricsShowBackground
                ? Math.Clamp(s.DesktopLyricsBackgroundOpacity, 0.15, 0.95)
                : 0.56;
            if (showHoverChrome) opacity = Math.Max(opacity, 0.60);

            var alpha = (byte)Math.Round(opacity * 255);
            LyricsCard.Background = new SolidColorBrush(Color.FromArgb(alpha, 16, 18, 26));
            LyricsCard.BorderBrush = new SolidColorBrush(Color.FromArgb((byte)(showHoverChrome ? 80 : 40), 255, 255, 255));
        }
        else
        {
            LyricsCard.Background = new SolidColorBrush(Colors.Transparent);
            LyricsCard.BorderBrush = new SolidColorBrush(Colors.Transparent);
        }

        ToggleBgLabel.Text = s.DesktopLyricsShowBackground ? "关背景" : "开背景";

        var fontSize = Math.Clamp(s.DesktopLyricsFontSize, 14.0, 48.0);
        PrimaryLyricText.FontSize = fontSize;
        PrimaryLyricShadow1.FontSize = fontSize;
        PrimaryLyricShadow2.FontSize = fontSize;

        var subSize = Math.Max(11.0, fontSize * 0.48);
        SecondaryLyricText.FontSize = subSize;
        SecondaryLyricShadow.FontSize = subSize;

        var color = ParseHexColor(s.DesktopLyricsTextColor);
        PrimaryLyricText.Foreground = new SolidColorBrush(color);

        // Keep window corners unrounded when transparent so DWM adds zero frame artifact
        if (_hwnd != 0)
        {
            try
            {
                int pref = showBg ? DwmwcpRound : DwmwcpDoNotRound;
                DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref pref, sizeof(int));
            }
            catch { }
        }
    }

    private void OnPlayerContentChanged() => RunOnUi(RefreshLyricsText);
    private void OnPlayerStateChanged() => RunOnUi(RefreshPlayPauseGlyph);

    private void RefreshLyricsText()
    {
        if (_isClosed) return;

        var player = _model.Player;
        var track = player.CurrentTrack;
        var lyric = player.ActiveLyricLine?.Trim();

        string primary;
        string secondary = "";

        if (!string.IsNullOrEmpty(lyric))
        {
            primary = lyric;
            if (_model.Settings.DesktopLyricsShowSubtitle && track is not null)
            {
                secondary = string.IsNullOrWhiteSpace(track.ArtistText)
                    ? track.Name
                    : $"{track.Name} · {track.ArtistText}";
            }
        }
        else if (track is not null)
        {
            primary = string.IsNullOrWhiteSpace(track.ArtistText)
                ? track.Name
                : $"{track.Name} - {track.ArtistText}";
        }
        else
        {
            primary = "留声 Spindle";
        }

        PrimaryLyricText.Text = primary;
        PrimaryLyricShadow1.Text = primary;
        PrimaryLyricShadow2.Text = primary;

        if (!string.IsNullOrEmpty(secondary))
        {
            SecondaryLyricText.Text = secondary;
            SecondaryLyricShadow.Text = secondary;
            SubtitleHost.Visibility = Visibility.Visible;
        }
        else
        {
            SubtitleHost.Visibility = Visibility.Collapsed;
        }
    }

    private void RefreshPlayPauseGlyph()
    {
        if (_isClosed) return;
        PlayPauseIcon.Glyph = _model.Player.IsPlaying ? "\uE769" : "\uE768";
    }

    private void SetToolbarVisible(bool visible)
    {
        HoverToolbar.Opacity = visible ? 1.0 : 0.0;
        HoverToolbar.IsHitTestVisible = visible;
    }

    // MARK: - Drag & Hover

    private void OnRootPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (_isLocked) return;
        _isHovered = true;
        SetToolbarVisible(true);
        ApplyVisualStyle();
    }

    private void OnRootPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging) return;
        _isHovered = false;
        SetToolbarVisible(false);
        ApplyVisualStyle();
    }

    private void OnRootPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isLocked) return;
        if (e.OriginalSource is DependencyObject src && IsInsideButton(src)) return;

        var point = e.GetCurrentPoint(RootGrid);
        if (!point.Properties.IsLeftButtonPressed) return;

        if (GetCursorPos(out _dragStartCursor))
        {
            _dragStartWindowPos = AppWindow.Position;
            _isDragging = true;
            RootGrid.CapturePointer(e.Pointer);
            e.Handled = true;
        }
    }

    private void OnRootPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isDragging || _isLocked) return;
        if (GetCursorPos(out var cur))
        {
            var nx = _dragStartWindowPos.X + (cur.X - _dragStartCursor.X);
            var ny = _dragStartWindowPos.Y + (cur.Y - _dragStartCursor.Y);
            AppWindow.Move(new PointInt32(nx, ny));
        }
    }

    private void OnRootPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            RootGrid.ReleasePointerCapture(e.Pointer);
            var pos = AppWindow.Position;
            _model.Settings.DesktopLyricsPositionX = pos.X;
            _model.Settings.DesktopLyricsPositionY = pos.Y;
        }
    }

    private void OnRootPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isDragging)
        {
            _isDragging = false;
            var pos = AppWindow.Position;
            _model.Settings.DesktopLyricsPositionX = pos.X;
            _model.Settings.DesktopLyricsPositionY = pos.Y;
        }
    }

    private static bool IsInsideButton(DependencyObject element)
    {
        var cur = element;
        while (cur is not null)
        {
            if (cur is ButtonBase) return true;
            cur = VisualTreeHelper.GetParent(cur);
        }
        return false;
    }

    // MARK: - Hover Toolbar Actions

    private void OnPrevClick(object sender, RoutedEventArgs e) => _model.Player.PreviousTrack();
    private void OnPlayPauseClick(object sender, RoutedEventArgs e) => _model.Player.TogglePlayPause();
    private void OnNextClick(object sender, RoutedEventArgs e) => _model.Player.NextTrack();
    private void OnToggleBackgroundClick(object sender, RoutedEventArgs e) =>
        _model.Settings.DesktopLyricsShowBackground = !_model.Settings.DesktopLyricsShowBackground;
    private void OnLockClick(object sender, RoutedEventArgs e) => _model.Settings.DesktopLyricsLocked = true;
    private void OnCloseClick(object sender, RoutedEventArgs e) => _model.Settings.DesktopLyricsEnabled = false;

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _isClosed = true;
        _model.Player.ActiveLyricChanged -= OnPlayerContentChanged;
        _model.Player.TrackChanged -= OnPlayerContentChanged;
        _model.Player.StateChanged -= OnPlayerStateChanged;
        _model.Settings.PropertyChanged -= OnSettingsPropertyChanged;
    }

    private void RunOnUi(Action action)
    {
        if (_isClosed) return;
        if (_model.Dispatcher.HasThreadAccess) action();
        else _model.Dispatcher.TryEnqueue(() => { if (!_isClosed) action(); });
    }

    private static Color ParseHexColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            var s = hex.Trim().TrimStart('#');
            if (s.Length == 6 &&
                byte.TryParse(s[0..2], System.Globalization.NumberStyles.HexNumber, null, out var r) &&
                byte.TryParse(s[2..4], System.Globalization.NumberStyles.HexNumber, null, out var g) &&
                byte.TryParse(s[4..6], System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                return Color.FromArgb(255, r, g, b);
            }
        }
        return Colors.White;
    }

    // MARK: - Minimal Win32 Interop (Transparent DWM + Click-through + Taskbar Rect)

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct Margins { public int Left, Right, Top, Bottom; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint lpPoint);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowW(string? lpClassName, string? lpWindowName);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint hWnd, out NativeRect lpRect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref Margins pMarInset);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref uint pvAttribute, int cbAttribute);
}
