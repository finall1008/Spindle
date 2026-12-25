using System.ComponentModel;
using System.Runtime.InteropServices;
using CommunityToolkit.Mvvm.Input;
using H.NotifyIcon;
using H.NotifyIcon.Core;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Spindle.App.Views;
using Spindle.Core.Settings;
using Windows.UI;
using WinRT.Interop;

namespace Spindle.App.Services;

/// <summary>
/// Manages the Windows system tray icon (<see cref="TaskbarIcon"/>) and the
/// <see cref="DesktopLyricsWindow"/> lifecycle synchronized with <see cref="SettingsStore"/>.
/// </summary>
public sealed class TrayAndLyricsService : IDisposable
{
    private const int MaxToolTipLength = 120;

    private readonly Window _mainWindow;
    private readonly AppModel _model;
    private readonly Action? _onExitRequested;
    private readonly Panel? _trayHost;

    private TaskbarIcon? _trayIcon;
    private System.Drawing.Icon? _ownedIcon;
    private DesktopLyricsWindow? _lyricsWindow;

    private MenuFlyoutItem? _trackHeaderItem;
    private MenuFlyoutItem? _playPauseItem;
    private FontIcon? _playPauseIcon;
    private ToggleMenuFlyoutItem? _desktopLyricsItem;
    private ToggleMenuFlyoutItem? _lyricsBgItem;
    private ToggleMenuFlyoutItem? _lockLyricsItem;

    private bool _syncingMenu;
    private bool _disposed;

    public DesktopLyricsWindow? LyricsWindow => _lyricsWindow;

    public TrayAndLyricsService(
        Window mainWindow,
        AppModel model,
        Action? onExitRequested = null,
        Panel? trayHost = null)
    {
        _mainWindow = mainWindow;
        _model = model;
        _onExitRequested = onExitRequested;
        _trayHost = trayHost;

        InitializeTrayIcon();

        _model.Player.TrackChanged += OnPlayerUpdated;
        _model.Player.StateChanged += OnPlayerUpdated;
        _model.Player.ActiveLyricChanged += OnPlayerUpdated;
        _model.Settings.PropertyChanged += OnSettingsPropertyChanged;
        _model.ThemeChanged += OnThemeChanged;
        _model.SnapDesktopLyricsToTaskbarRequested += OnSnapToTaskbarRequested;
        _model.ResetDesktopLyricsPositionRequested += OnResetPositionRequested;

        UpdateTrayState();
        SyncDesktopLyricsFromSettings();
    }

    /// <summary>
    /// Restores and brings the main application window to the foreground.
    /// </summary>
    public void ShowMainWindow()
    {
        if (_disposed) return;

        RunOnUi(() =>
        {
            if (_disposed) return;

            try
            {
                _mainWindow.AppWindow.Show();

                if (_mainWindow.AppWindow.Presenter is OverlappedPresenter presenter &&
                    presenter.State == OverlappedPresenterState.Minimized)
                {
                    presenter.Restore();
                }

                _mainWindow.Activate();

                var hwnd = WindowNative.GetWindowHandle(_mainWindow);
                if (hwnd != 0)
                {
                    SetForegroundWindow(hwnd);
                }
            }
            catch
            {
            }
        });
    }

    /// <summary>
    /// Hides the main application window to the system tray.
    /// </summary>
    public void HideMainWindowToTray()
    {
        if (_disposed) return;

        RunOnUi(() =>
        {
            if (_disposed) return;
            try
            {
                _mainWindow.AppWindow.Hide();
            }
            catch
            {
            }
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _model.Player.TrackChanged -= OnPlayerUpdated;
        _model.Player.StateChanged -= OnPlayerUpdated;
        _model.Player.ActiveLyricChanged -= OnPlayerUpdated;
        _model.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        _model.ThemeChanged -= OnThemeChanged;
        _model.SnapDesktopLyricsToTaskbarRequested -= OnSnapToTaskbarRequested;
        _model.ResetDesktopLyricsPositionRequested -= OnResetPositionRequested;

        if (_lyricsWindow is { IsClosed: false } lyrics)
        {
            try { lyrics.Close(); } catch { }
        }
        _lyricsWindow = null;

        if (_trayIcon is not null)
        {
            try
            {
                if (_trayHost is not null && _trayHost.Children.Contains(_trayIcon))
                {
                    _trayHost.Children.Remove(_trayIcon);
                }
            }
            catch
            {
            }

            try { _trayIcon.Dispose(); } catch { }
            _trayIcon = null;
        }

        if (_ownedIcon is not null)
        {
            try { _ownedIcon.Dispose(); } catch { }
            _ownedIcon = null;
        }
    }

    private void InitializeTrayIcon()
    {
        try
        {
            var restoreCommand = new RelayCommand(ShowMainWindow);
            var flyout = BuildContextMenu();

            var tray = new TaskbarIcon
            {
                ToolTipText = "留声 Spindle",
                NoLeftClickDelay = true,
                LeftClickCommand = restoreCommand,
                DoubleClickCommand = restoreCommand,
                MenuActivation = PopupActivationMode.RightClick,
                ContextMenuMode = ContextMenuMode.PopupMenu,
                ContextFlyout = flyout,
                RequestedTheme = _model.RequestedTheme
            };

            ApplyTrayIconGraphic(tray);

            if (_trayHost is not null)
            {
                _trayHost.Children.Add(tray);
            }
            else
            {
                tray.ForceCreate(enablesEfficiencyMode: false);
            }

            _trayIcon = tray;
        }
        catch
        {
            _trayIcon = null;
        }
    }

    private void ApplyTrayIconGraphic(TaskbarIcon tray)
    {
        try
        {
            var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Spindle.ico");
            if (File.Exists(icoPath))
            {
                _ownedIcon = new System.Drawing.Icon(icoPath);
                tray.Icon = _ownedIcon;
                return;
            }
        }
        catch
        {
            _ownedIcon?.Dispose();
            _ownedIcon = null;
        }

        try
        {
            var exePath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
            {
                var extracted = System.Drawing.Icon.ExtractAssociatedIcon(exePath);
                if (extracted is not null)
                {
                    _ownedIcon = extracted;
                    tray.Icon = _ownedIcon;
                    return;
                }
            }
        }
        catch
        {
            _ownedIcon?.Dispose();
            _ownedIcon = null;
        }

        try
        {
            tray.IconSource = new GeneratedIconSource
            {
                Text = "S",
                Foreground = new SolidColorBrush(Colors.White),
                Background = new SolidColorBrush(Color.FromArgb(255, 99, 102, 241)),
                CornerRadius = new CornerRadius(16)
            };
        }
        catch
        {
            try
            {
                tray.Icon = System.Drawing.SystemIcons.Application;
            }
            catch
            {
            }
        }
    }

    private MenuFlyout BuildContextMenu()
    {
        var flyout = new MenuFlyout();

        _trackHeaderItem = new MenuFlyoutItem
        {
            Text = "未在播放",
            IsEnabled = false,
            Icon = new FontIcon { Glyph = "\uE8D6" }
        };

        var prevItem = new MenuFlyoutItem
        {
            Text = "上一首",
            Icon = new FontIcon { Glyph = "\uE892" }
        };
        prevItem.Click += (_, _) => _model.Player.PreviousTrack();

        _playPauseIcon = new FontIcon { Glyph = "\uE768" };
        _playPauseItem = new MenuFlyoutItem
        {
            Text = "播放",
            Icon = _playPauseIcon
        };
        _playPauseItem.Click += (_, _) => _model.Player.TogglePlayPause();

        var nextItem = new MenuFlyoutItem
        {
            Text = "下一首",
            Icon = new FontIcon { Glyph = "\uE893" }
        };
        nextItem.Click += (_, _) => _model.Player.NextTrack();

        _desktopLyricsItem = new ToggleMenuFlyoutItem
        {
            Text = "桌面 / 任务栏悬浮歌词",
            IsChecked = _model.Settings.DesktopLyricsEnabled
        };
        _desktopLyricsItem.Click += (_, _) =>
        {
            if (_syncingMenu) return;
            _model.Settings.DesktopLyricsEnabled = _desktopLyricsItem.IsChecked;
        };

        _lyricsBgItem = new ToggleMenuFlyoutItem
        {
            Text = "显示悬浮歌词背景",
            IsChecked = _model.Settings.DesktopLyricsShowBackground
        };
        _lyricsBgItem.Click += (_, _) =>
        {
            if (_syncingMenu) return;
            _model.Settings.DesktopLyricsShowBackground = _lyricsBgItem.IsChecked;
        };

        _lockLyricsItem = new ToggleMenuFlyoutItem
        {
            Text = "锁定桌面歌词（鼠标穿透）",
            IsChecked = _model.Settings.DesktopLyricsLocked
        };
        _lockLyricsItem.Click += (_, _) =>
        {
            if (_syncingMenu) return;
            _model.Settings.DesktopLyricsLocked = _lockLyricsItem.IsChecked;
        };

        var snapTaskbarItem = new MenuFlyoutItem { Text = "贴靠歌词到任务栏" };
        snapTaskbarItem.Click += (_, _) => OnSnapToTaskbarRequested();

        var resetPosItem = new MenuFlyoutItem { Text = "重置歌词到底部居中" };
        resetPosItem.Click += (_, _) => OnResetPositionRequested();

        var showMainItem = new MenuFlyoutItem
        {
            Text = "显示主窗口",
            Icon = new FontIcon { Glyph = "\uE8A7" }
        };
        showMainItem.Click += (_, _) => ShowMainWindow();

        var exitItem = new MenuFlyoutItem
        {
            Text = "退出留声 Spindle",
            Icon = new FontIcon { Glyph = "\uE7E8" }
        };
        exitItem.Click += (_, _) => TriggerFullExit();

        flyout.Items.Add(_trackHeaderItem);
        flyout.Items.Add(prevItem);
        flyout.Items.Add(_playPauseItem);
        flyout.Items.Add(nextItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(_desktopLyricsItem);
        flyout.Items.Add(_lyricsBgItem);
        flyout.Items.Add(_lockLyricsItem);
        flyout.Items.Add(snapTaskbarItem);
        flyout.Items.Add(resetPosItem);
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(showMainItem);
        flyout.Items.Add(exitItem);

        return flyout;
    }

    private void TriggerFullExit()
    {
        if (_onExitRequested is not null)
        {
            _onExitRequested();
            return;
        }

        Dispose();
        try { _mainWindow.Close(); } catch { }
        try { Application.Current.Exit(); } catch { }
    }

    private void OnPlayerUpdated()
    {
        RunOnUi(UpdateTrayState);
    }

    private void OnThemeChanged()
    {
        RunOnUi(() =>
        {
            if (_trayIcon is not null)
            {
                _trayIcon.RequestedTheme = _model.RequestedTheme;
            }
        });
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsStore.DesktopLyricsEnabled)
            or nameof(SettingsStore.DesktopLyricsLocked)
            or nameof(SettingsStore.DesktopLyricsShowBackground))
        {
            RunOnUi(SyncDesktopLyricsFromSettings);
        }
    }

    private void OnSnapToTaskbarRequested()
    {
        RunOnUi(() =>
        {
            EnsureLyricsWindow();
            _lyricsWindow?.SnapToTaskbar();
            _lyricsWindow?.ShowWithoutActivating();
        });
    }

    private void OnResetPositionRequested()
    {
        RunOnUi(() =>
        {
            EnsureLyricsWindow();
            _lyricsWindow?.ResetToBottomCenter();
            if (_model.Settings.DesktopLyricsEnabled)
                _lyricsWindow?.ShowWithoutActivating();
        });
    }

    private void UpdateTrayState()
    {
        if (_disposed) return;

        var player = _model.Player;
        var track = player.CurrentTrack;
        var isPlaying = player.IsPlaying;

        if (_trackHeaderItem is not null)
        {
            if (track is null)
            {
                _trackHeaderItem.Text = "未在播放";
            }
            else
            {
                var label = string.IsNullOrWhiteSpace(track.ArtistText)
                    ? track.Name
                    : $"{track.Name} - {track.ArtistText}";
                _trackHeaderItem.Text = Truncate(label, 64);
            }
        }

        if (_playPauseItem is not null)
        {
            var nextText = isPlaying ? "暂停" : "播放";
            if (!string.Equals(_playPauseItem.Text, nextText, StringComparison.Ordinal))
                _playPauseItem.Text = nextText;

            var nextGlyph = isPlaying ? "\uE769" : "\uE768";
            if (_playPauseIcon is not null && !string.Equals(_playPauseIcon.Glyph, nextGlyph, StringComparison.Ordinal))
                _playPauseIcon.Glyph = nextGlyph;
        }

        if (_trayIcon is not null)
        {
            var tip = BuildToolTipText(track?.Name, track?.ArtistText, player.ActiveLyricLine);
            if (!string.Equals(_trayIcon.ToolTipText, tip, StringComparison.Ordinal))
            {
                try
                {
                    _trayIcon.ToolTipText = tip;
                }
                catch
                {
                }
            }
        }
    }

    private static string BuildToolTipText(string? trackName, string? artist, string? activeLyric)
    {
        if (string.IsNullOrWhiteSpace(trackName))
            return "留声 Spindle";

        var header = string.IsNullOrWhiteSpace(artist)
            ? trackName
            : $"{trackName} - {artist}";

        var full = !string.IsNullOrWhiteSpace(activeLyric)
            ? $"{header}\n{activeLyric.Trim()}"
            : $"留声 Spindle\n{header}";

        return Truncate(full, MaxToolTipLength);
    }

    private static string Truncate(string value, int maxLength)
    {
        if (string.IsNullOrEmpty(value) || value.Length <= maxLength)
            return value;
        return string.Concat(value.AsSpan(0, maxLength - 1), "…");
    }

    private void SyncDesktopLyricsFromSettings()
    {
        if (_disposed) return;

        var enabled = _model.Settings.DesktopLyricsEnabled;
        var locked = _model.Settings.DesktopLyricsLocked;

        _syncingMenu = true;
        try
        {
            if (_desktopLyricsItem is not null)
                _desktopLyricsItem.IsChecked = enabled;
            if (_lyricsBgItem is not null)
                _lyricsBgItem.IsChecked = _model.Settings.DesktopLyricsShowBackground;
            if (_lockLyricsItem is not null)
                _lockLyricsItem.IsChecked = locked;
        }
        finally
        {
            _syncingMenu = false;
        }

        if (enabled)
        {
            EnsureLyricsWindow();
            if (_lyricsWindow is not null)
            {
                _lyricsWindow.SetLocked(locked);
                _lyricsWindow.ShowWithoutActivating();
            }
        }
        else if (_lyricsWindow is { IsClosed: false } existing)
        {
            existing.HideWindow();
        }
    }

    private void EnsureLyricsWindow()
    {
        if (_lyricsWindow is { IsClosed: false })
            return;

        try
        {
            _lyricsWindow = new DesktopLyricsWindow(_model);
        }
        catch
        {
            _lyricsWindow = null;
        }
    }

    private void RunOnUi(Action action)
    {
        if (_disposed) return;
        if (_model.Dispatcher.HasThreadAccess)
        {
            action();
        }
        else
        {
            _model.Dispatcher.TryEnqueue(() =>
            {
                if (!_disposed) action();
            });
        }
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint hWnd);
}
