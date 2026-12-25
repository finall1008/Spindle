using System.ComponentModel;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Audio;
using Spindle.Core.Settings;
using Windows.UI;

namespace Spindle.App.Views;

public sealed partial class EqualizerView : UserControl
{
    private readonly Dictionary<EqualizerPreset, Button> _presetButtons = new();
    private readonly TextBlock[] _freqLabels = new TextBlock[EqualizerBands.Count];
    private bool _subscribed;
    private bool _suppressEvents;
    private int? _activeBand;

    public EqualizerView()
    {
        _suppressEvents = true;
        InitializeComponent();
        BuildPresetChips();
        BuildFreqLabels();
        _suppressEvents = false;

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += OnActualThemeChanged;
    }

    private EqualizerConfig CurrentConfig =>
        AppModel.Current?.Settings.Equalizer ?? new EqualizerConfig();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_subscribed && AppModel.Current is { } app)
        {
            _subscribed = true;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
            EqGraph.BandGainChanged += OnGraphBandGainChanged;
            EqGraph.ActiveBandChanged += OnGraphActiveBandChanged;
        }
        RefreshUi();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed && AppModel.Current is { } app)
        {
            _subscribed = false;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
            EqGraph.BandGainChanged -= OnGraphBandGainChanged;
            EqGraph.ActiveBandChanged -= OnGraphActiveBandChanged;
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        RefreshUi();
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SettingsStore.Equalizer))
        {
            RefreshUi();
        }
    }

    private void BuildPresetChips()
    {
        PresetsPanel.Children.Clear();
        _presetButtons.Clear();

        foreach (var preset in Enum.GetValues<EqualizerPreset>())
        {
            var captured = preset;
            var btn = new Button
            {
                Content = preset.Label(),
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 12.5,
                BorderThickness = new Thickness(1)
            };
            btn.Click += (_, _) => ApplyConfig(CurrentConfig.WithPreset(captured));
            _presetButtons[preset] = btn;
            PresetsPanel.Children.Add(btn);
        }
    }

    private void BuildFreqLabels()
    {
        FreqLabelsGrid.Children.Clear();
        FreqLabelsGrid.ColumnDefinitions.Clear();

        for (int i = 0; i < EqualizerBands.Count; i++)
        {
            FreqLabelsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var tb = new TextBlock
            {
                Text = EqualizerBands.Labels[i],
                FontSize = 10.5,
                HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetColumn(tb, i);
            FreqLabelsGrid.Children.Add(tb);
            _freqLabels[i] = tb;
        }
    }

    private void ApplyConfig(EqualizerConfig next)
    {
        AppModel.Current?.Player.ApplyEqualizer(next);
        RefreshUi();
    }

    private void OnEnableToggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        ApplyConfig(CurrentConfig.WithEnabled(EnableToggle.IsOn));
    }

    private void OnResetClick(object sender, RoutedEventArgs e)
    {
        ApplyConfig(CurrentConfig.Reset());
    }

    private void OnGraphBandGainChanged(int index, float db)
    {
        var cur = CurrentConfig;
        var next = cur.WithGain(index, db);
        if (!next.Equals(cur))
        {
            ApplyConfig(next);
        }
        else
        {
            UpdateActiveBandDisplay();
        }
    }

    private void OnGraphActiveBandChanged(int? band)
    {
        _activeBand = band;
        UpdateActiveBandDisplay();
    }

    private void OnPreampValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_suppressEvents) return;
        var stepped = MathF.Round((float)e.NewValue / EqualizerBands.StepDb) * EqualizerBands.StepDb;
        var clean = stepped == 0f ? 0f : stepped;
        var cur = CurrentConfig;
        var next = cur.WithPreamp(clean);
        if (!next.Equals(cur))
        {
            ApplyConfig(next);
        }
    }

    private void RefreshUi()
    {
        var config = CurrentConfig;

        _suppressEvents = true;
        try
        {
            EnableToggle.IsOn = config.Enabled;
            PreampSlider.Value = config.PreampDb;
        }
        finally
        {
            _suppressEvents = false;
        }

        StatusText.Text = config.Enabled
            ? $"当前预设：{config.Preset.Label()}"
            : "已关闭，音频将直通输出";

        ResetButton.IsEnabled = !(config.IsFlat && config.Preset == EqualizerPreset.Flat);

        // Graph
        EqGraph.IsEqEnabled = config.Enabled;
        EqGraph.Gains = config.Gains;
        EqGraph.InvalidateGraph();

        // Preset pill buttons
        var accentFill = (Brush)Application.Current.Resources["AccentFillColorDefaultBrush"];
        var textOnAccent = (Brush)Application.Current.Resources["TextOnAccentFillColorPrimaryBrush"];
        var controlFill = (Brush)Application.Current.Resources["ControlFillColorDefaultBrush"];
        var controlStroke = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"];
        var textPrimary = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];

        foreach (var (preset, btn) in _presetButtons)
        {
            var selected = config.Preset == preset;
            if (selected)
            {
                btn.Background = accentFill;
                btn.Foreground = textOnAccent;
                btn.BorderBrush = accentFill;
                btn.FontWeight = FontWeights.SemiBold;
                btn.Opacity = config.Enabled ? 1.0 : 0.6;
            }
            else
            {
                btn.Background = controlFill;
                btn.Foreground = textPrimary;
                btn.BorderBrush = controlStroke;
                btn.FontWeight = FontWeights.Normal;
                btn.Opacity = 1.0;
            }
        }

        // Preamp badge
        PreampBadgeText.Text = EqualizerConfig.FormatDb(config.PreampDb);
        var hasPreamp = MathF.Abs(config.PreampDb) >= 0.01f;
        if (hasPreamp)
        {
            PreampBadge.Background = CreateAccentTintBrush(0.16);
            PreampBadgeText.Foreground = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        }
        else
        {
            PreampBadge.Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"];
            PreampBadgeText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
        }

        PreampSlider.Opacity = config.Enabled ? 1.0 : 0.6;
        UpdateActiveBandDisplay();
    }

    private void UpdateActiveBandDisplay()
    {
        var config = CurrentConfig;
        var accentText = (Brush)Application.Current.Resources["AccentTextFillColorPrimaryBrush"];
        var secondaryText = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];

        if (_activeBand is int band && band >= 0 && band < EqualizerBands.Count)
        {
            var gain = band < config.Gains.Length ? config.Gains[band] : 0f;
            ActiveBandBadgeText.Text = $"{EqualizerBands.Labels[band]} Hz · {EqualizerConfig.FormatDb(gain)}";
            ActiveBandBadge.Background = CreateAccentTintBrush(0.16);
            ActiveBandBadge.Visibility = Visibility.Visible;
            GraphHintText.Visibility = Visibility.Collapsed;
        }
        else
        {
            ActiveBandBadge.Visibility = Visibility.Collapsed;
            GraphHintText.Visibility = Visibility.Visible;
        }

        for (int i = 0; i < _freqLabels.Length; i++)
        {
            var isActive = _activeBand == i;
            _freqLabels[i].Foreground = isActive ? accentText : secondaryText;
            _freqLabels[i].FontWeight = isActive ? FontWeights.SemiBold : FontWeights.Normal;
        }
    }

    private SolidColorBrush CreateAccentTintBrush(double opacity)
    {
        var color = ResolveAccentColor();
        var alpha = (byte)Math.Clamp(Math.Round(opacity * 255.0), 0.0, 255.0);
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
    }

    private Color ResolveAccentColor()
    {
        var resources = Application.Current?.Resources;
        if (resources is not null)
        {
            var isDark = ActualTheme == ElementTheme.Dark;
            var key = isDark ? "SystemAccentColorLight2" : "SystemAccentColorDark1";
            if (resources.TryGetValue(key, out var c1) && c1 is Color col1) return col1;
            if (resources.TryGetValue("SystemAccentColor", out var c2) && c2 is Color col2) return col2;
        }
        return Color.FromArgb(255, 0, 120, 212);
    }
}
