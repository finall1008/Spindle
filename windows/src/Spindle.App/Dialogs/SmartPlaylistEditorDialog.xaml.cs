using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Spindle.Core.Library;
using Spindle.Core.Sorting;

namespace Spindle.App.Dialogs;

public sealed partial class SmartPlaylistEditorDialog : ContentDialog
{
    private sealed record OptionItem<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed class EditableRule
    {
        public string Id { get; }
        public SmartField Field { get; set; }
        public SmartOp Op { get; set; }
        public string Value { get; set; }

        public EditableRule(SmartField field, SmartOp op, string value, string? id = null)
        {
            Id = string.IsNullOrEmpty(id) ? Guid.NewGuid().ToString() : id;
            Field = field;
            Op = op;
            Value = value;
        }

        public SmartRule ToSmartRule() => new(Field, Op, Value, Id);
    }

    private static readonly OptionItem<SmartField>[] FieldOptions =
        Enum.GetValues<SmartField>().Select(f => new OptionItem<SmartField>(f, f.Label())).ToArray();

    private static readonly OptionItem<TrackSortKey>[] SortOptions =
        Enum.GetValues<TrackSortKey>().Select(k => new OptionItem<TrackSortKey>(k, k.Label())).ToArray();

    private readonly SmartPlaylist? _existing;
    private readonly List<EditableRule> _rules = [];
    private bool _matchAll = true;
    private TrackSortKey _sort = TrackSortKey.Artist;
    private bool _descending;
    private bool _initializing;

    public SmartPlaylistEditorDialog(SmartPlaylist? existing = null)
    {
        _existing = existing;
        InitializeComponent();

        _initializing = true;
        try
        {
            DialogTitleText.Text = existing is null ? "新建智能歌单" : "编辑智能歌单";
            SortCombo.ItemsSource = SortOptions;

            if (existing is not null)
            {
                NameBox.Text = existing.Name;
                _matchAll = existing.MatchAll;
                _sort = existing.Sort;
                _descending = existing.Descending;
                LimitBox.Text = existing.Limit?.ToString(CultureInfo.InvariantCulture) ?? "";
                foreach (var r in existing.Rules)
                {
                    _rules.Add(new EditableRule(r.Field, r.Op, r.Value, r.Id));
                }
            }
            else
            {
                _rules.Add(new EditableRule(SmartField.Codec, SmartOp.Equals, "flac"));
            }

            MatchModeRadios.SelectedIndex = _matchAll ? 0 : 1;
            SortCombo.SelectedItem = Array.Find(SortOptions, o => o.Value == _sort) ?? SortOptions[0];
            DescendingCheckBox.IsChecked = _descending;
            DescendingCheckBox.IsEnabled = _sort != TrackSortKey.Random;

            RebuildRuleRows();
        }
        finally
        {
            _initializing = false;
        }

        UpdatePreviewCount();
    }

    private void RebuildRuleRows()
    {
        RulesPanel.Children.Clear();
        foreach (var rule in _rules)
        {
            RulesPanel.Children.Add(CreateRuleRowElement(rule));
        }
    }

    private Border CreateRuleRowElement(EditableRule rule)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(134) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(126) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var fieldCombo = new ComboBox
        {
            ItemsSource = FieldOptions,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedItem = Array.Find(FieldOptions, o => o.Value == rule.Field) ?? FieldOptions[0]
        };

        var opCombo = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var valueBox = new TextBox
        {
            Text = rule.Value,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };

        var deleteBtn = new Button
        {
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(6),
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon
            {
                Glyph = "\uE738",
                FontSize = 14,
                Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"]
            }
        };
        ToolTipService.SetToolTip(deleteBtn, "删除规则");

        var suppressRow = false;

        void PopulateOpsForField(SmartField field)
        {
            var validOps = SmartOp.ForKind(field.Kind());
            var opOptions = validOps.Select(o => new OptionItem<SmartOp>(o, o.Label())).ToArray();

            suppressRow = true;
            try
            {
                opCombo.ItemsSource = opOptions;
                if (!validOps.Contains(rule.Op) && validOps.Count > 0)
                {
                    rule.Op = validOps[0];
                }
                opCombo.SelectedItem = Array.Find(opOptions, o => o.Value == rule.Op) ?? opOptions.FirstOrDefault();

                var kind = field.Kind();
                valueBox.Visibility = kind == FieldKind.Bool ? Visibility.Collapsed : Visibility.Visible;
                valueBox.PlaceholderText = PlaceholderForKind(kind);
            }
            finally
            {
                suppressRow = false;
            }
        }

        PopulateOpsForField(rule.Field);

        fieldCombo.SelectionChanged += (_, _) =>
        {
            if (suppressRow) return;
            if (fieldCombo.SelectedItem is OptionItem<SmartField> opt)
            {
                rule.Field = opt.Value;
                PopulateOpsForField(opt.Value);
                UpdatePreviewCount();
            }
        };

        opCombo.SelectionChanged += (_, _) =>
        {
            if (suppressRow) return;
            if (opCombo.SelectedItem is OptionItem<SmartOp> opt)
            {
                rule.Op = opt.Value;
                UpdatePreviewCount();
            }
        };

        valueBox.TextChanged += (_, _) =>
        {
            if (suppressRow) return;
            rule.Value = valueBox.Text ?? "";
            UpdatePreviewCount();
        };

        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
            BorderBrush = (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
            BorderThickness = new Thickness(1),
            Child = grid
        };

        deleteBtn.Click += (_, _) =>
        {
            _rules.Remove(rule);
            RulesPanel.Children.Remove(border);
            UpdatePreviewCount();
        };

        Grid.SetColumn(fieldCombo, 0);
        Grid.SetColumn(opCombo, 1);
        Grid.SetColumn(valueBox, 2);
        Grid.SetColumn(deleteBtn, 3);

        grid.Children.Add(fieldCombo);
        grid.Children.Add(opCombo);
        grid.Children.Add(valueBox);
        grid.Children.Add(deleteBtn);

        return border;
    }

    private static string PlaceholderForKind(FieldKind kind) => kind switch
    {
        FieldKind.Text => "关键词",
        FieldKind.Number => "数字",
        FieldKind.Days => "天数（如 30）",
        _ => ""
    };

    private SmartPlaylist BuildDraft()
    {
        var trimmedName = (NameBox.Text ?? "").Trim();
        var effectiveName = string.IsNullOrEmpty(trimmedName) ? "未命名智能歌单" : trimmedName;

        int? limit = null;
        if (int.TryParse((LimitBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0)
        {
            limit = parsed;
        }

        return new SmartPlaylist(
            name: effectiveName,
            rules: _rules.Select(r => r.ToSmartRule()).ToList(),
            matchAll: _matchAll,
            sort: _sort,
            descending: _descending,
            limit: limit,
            id: _existing?.Id);
    }

    private void UpdatePreviewCount()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var count = BuildDraft().Evaluate(app.Library.Snapshot.Tracks.Values).Count;
        PreviewCountText.Text = $"{count} 首";
    }

    private void OnMatchModeChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        _matchAll = MatchModeRadios.SelectedIndex != 1;
        UpdatePreviewCount();
    }

    private void OnAddRuleClick(object sender, RoutedEventArgs e)
    {
        var rule = new EditableRule(SmartField.Artist, SmartOp.Contains, "");
        _rules.Add(rule);
        RulesPanel.Children.Add(CreateRuleRowElement(rule));
        UpdatePreviewCount();
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        if (SortCombo.SelectedItem is OptionItem<TrackSortKey> opt)
        {
            _sort = opt.Value;
            DescendingCheckBox.IsEnabled = _sort != TrackSortKey.Random;
            UpdatePreviewCount();
        }
    }

    private void OnDescendingChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        _descending = DescendingCheckBox.IsChecked == true;
        UpdatePreviewCount();
    }

    private void OnLimitTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        UpdatePreviewCount();
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var app = AppModel.Current;
        if (app is null) return;

        var saved = BuildDraft();
        app.SmartPlaylists.Save(saved);
        app.Selection = SidebarItem.SmartPlaylist(saved.Id);
    }
}
