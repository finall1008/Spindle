using System.ComponentModel;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Spindle.App.Dialogs;
using Spindle.Core.Models;
using Spindle.Core.Settings;
using Spindle.Core.Sorting;
using Windows.UI;

namespace Spindle.App.Views;

public sealed partial class MainShellPage : Page
{
    private static readonly SolidColorBrush SyncGreenBrush = new(Color.FromArgb(255, 34, 197, 94));
    private static readonly SolidColorBrush SyncOrangeBrush = new(Color.FromArgb(255, 245, 158, 11));

    private bool _subscribed;
    private bool _suppressNavSync;
    private bool _dialogOpen;
    private Storyboard? _nowPlayingStoryboard;
    private Storyboard? _inspectorStoryboard;
    private Storyboard? _toastStoryboard;
    private bool _lastInspectorVisible;
    private bool _lastNowPlayingExpanded;
    private NavigationViewItem? _downloadedNavItem;
    private int _lastDownloadedCount = -1;

    public UIElement TitleBarElement => TitleBarGrid;

    public MainShellPage()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => RefreshToolbarHighlights();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        if (app is null) return;

        if (!_subscribed)
        {
            _subscribed = true;
            app.PropertyChanged += OnAppPropertyChanged;
            app.DetailRequested += OnDetailRequested;
            app.AddToPlaylistRequested += OnAddToPlaylistRequested;
            app.EditMetadataRequested += OnEditMetadataRequested;
            app.EditSmartPlaylistRequested += OnEditSmartPlaylistRequested;
            app.CreatePlaylistRequested += OnCreatePlaylistRequested;
            app.RenamePlaylistRequested += OnRenamePlaylistRequested;
            app.EqualizerRequested += OnEqualizerRequested;

            app.Library.LibraryChanged += RebuildSidebar;
            app.Library.PendingChanged += OnLibraryPendingChanged;
            app.Library.SyncStateChanged += RefreshSyncStatus;
            app.Library.ToastChanged += RefreshToast;
            app.SmartPlaylists.ItemsChanged += RebuildSidebar;
            app.Cache.StateChanged += UpdateDownloadedBadge;
            app.Settings.PinnedPlaylistsChanged += RebuildSidebar;
            app.Settings.PropertyChanged += OnSettingsPropertyChanged;
        }

        RebuildSidebar();
        RefreshSyncStatus();
        RefreshInspectorLayout(animate: false);
        RefreshNowPlayingOverlay(animate: false);
        RefreshToolbarHighlights();
        RefreshToast();
        NavigateToSelection(app.Selection);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        var app = AppModel.Current;
        if (_subscribed && app is not null)
        {
            _subscribed = false;
            app.PropertyChanged -= OnAppPropertyChanged;
            app.DetailRequested -= OnDetailRequested;
            app.AddToPlaylistRequested -= OnAddToPlaylistRequested;
            app.EditMetadataRequested -= OnEditMetadataRequested;
            app.EditSmartPlaylistRequested -= OnEditSmartPlaylistRequested;
            app.CreatePlaylistRequested -= OnCreatePlaylistRequested;
            app.RenamePlaylistRequested -= OnRenamePlaylistRequested;
            app.EqualizerRequested -= OnEqualizerRequested;

            app.Library.LibraryChanged -= RebuildSidebar;
            app.Library.PendingChanged -= OnLibraryPendingChanged;
            app.Library.SyncStateChanged -= RefreshSyncStatus;
            app.Library.ToastChanged -= RefreshToast;
            app.SmartPlaylists.ItemsChanged -= RebuildSidebar;
            app.Cache.StateChanged -= UpdateDownloadedBadge;
            app.Settings.PinnedPlaylistsChanged -= RebuildSidebar;
            app.Settings.PropertyChanged -= OnSettingsPropertyChanged;
        }
    }

    // MARK: - Sidebar Construction

    private void RebuildSidebar()
    {
        var app = AppModel.Current;
        if (app is null) return;

        _suppressNavSync = true;
        try
        {
            var items = NavView.MenuItems;
            items.Clear();

            var snap = app.Library.Snapshot;

            items.Add(MakeNavItem("首页", "\uE80F", SidebarItem.Home));

            items.Add(new NavigationViewItemHeader { Content = "音乐库" });
            items.Add(MakeNavItem("全部歌曲", "\uE8D6", SidebarItem.Songs, snap.Tracks.Count));
            items.Add(MakeNavItem("专辑", "\uE93C", SidebarItem.Albums, snap.Albums.Count));
            items.Add(MakeNavItem("艺术家", "\uE720", SidebarItem.Artists, snap.Artists.Count));
            items.Add(MakeNavItem("流派", "\uEC4F", SidebarItem.Genres, snap.Genres.Count));

            items.Add(new NavigationViewItemHeader { Content = "精选" });
            items.Add(MakeNavItem("我喜欢", "\uEB51", SidebarItem.Favorites));
            items.Add(MakeNavItem("最近添加", "\uE823", SidebarItem.RecentlyAdded));
            items.Add(MakeNavItem("最常播放", "\uE734", SidebarItem.MostPlayed));
            items.Add(MakeNavItem("最近播放", "\uE81C", SidebarItem.RecentlyPlayed));
            var dlCount = app.Cache.DownloadedIds.Count;
            _lastDownloadedCount = dlCount;
            _downloadedNavItem = MakeNavItem("已下载", "\uE896", SidebarItem.Downloaded, dlCount);
            items.Add(_downloadedNavItem);

            // Smart Playlists
            items.Add(new NavigationViewItemHeader { Content = "智能歌单" });
            foreach (var sp in app.SmartPlaylists.Items)
            {
                var pinKey = $"smart:{sp.Id}";
                var isPinned = app.Settings.IsPinned(pinKey);
                var navItem = MakePlaylistNavItem(
                    sp.Name,
                    "\uE945",
                    SidebarItem.SmartPlaylist(sp.Id),
                    hasPendingDot: false,
                    isPinned: isPinned);

                var menu = new MenuFlyout();
                var edit = new MenuFlyoutItem { Text = "编辑规则…", Icon = new FontIcon { Glyph = "\uE9E9" } };
                edit.Click += (_, _) => app.RequestEditSmartPlaylist(sp);
                menu.Items.Add(edit);

                var pin = new MenuFlyoutItem
                {
                    Text = isPinned ? "取消固定" : "固定到首页",
                    Icon = new FontIcon { Glyph = isPinned ? "\uE77A" : "\uE718" }
                };
                pin.Click += (_, _) => app.Settings.TogglePinned(pinKey);
                menu.Items.Add(pin);

                menu.Items.Add(new MenuFlyoutSeparator());

                var del = new MenuFlyoutItem { Text = "删除", Icon = new FontIcon { Glyph = "\uE74D" } };
                del.Click += (_, _) =>
                {
                    if (app.Settings.IsPinned(pinKey)) app.Settings.TogglePinned(pinKey);
                    app.SmartPlaylists.Delete(sp.Id);
                    if (app.Selection == SidebarItem.SmartPlaylist(sp.Id))
                        app.Selection = SidebarItem.Home;
                };
                menu.Items.Add(del);
                navItem.ContextFlyout = menu;

                items.Add(navItem);
            }
            items.Add(MakeActionNavItem("新建智能歌单", "\uE710", () => app.RequestEditSmartPlaylist(null)));

            // Emby Playlists
            items.Add(new NavigationViewItemHeader { Content = "歌单" });
            foreach (var pl in snap.Playlists)
            {
                var isPinned = app.Settings.IsPinned(pl.Id);
                var hasPending = app.Library.Pending.Playlists.ContainsKey(pl.Id);
                var navItem = MakePlaylistNavItem(
                    pl.Name,
                    pl.IsFileBacked ? "\uE8A5" : "\uE90B",
                    SidebarItem.Playlist(pl.Id),
                    hasPendingDot: hasPending,
                    isPinned: isPinned);

                var menu = new MenuFlyout();
                var shuffle = new MenuFlyoutItem { Text = "随机播放", Icon = new FontIcon { Glyph = "\uE8B1" } };
                shuffle.Click += (_, _) =>
                {
                    var tracks = app.Library.GetTracks(app.Library.PlaylistTrackIds(pl.Id));
                    app.Player.PlayShuffled(tracks);
                };
                menu.Items.Add(shuffle);

                var pin = new MenuFlyoutItem
                {
                    Text = isPinned ? "取消固定" : "固定到首页",
                    Icon = new FontIcon { Glyph = isPinned ? "\uE77A" : "\uE718" }
                };
                pin.Click += (_, _) => app.Settings.TogglePinned(pl.Id);
                menu.Items.Add(pin);

                var rename = new MenuFlyoutItem { Text = "重命名…", Icon = new FontIcon { Glyph = "\uE70F" } };
                rename.Click += (_, _) => app.RequestRenamePlaylist(pl);
                menu.Items.Add(rename);

                menu.Items.Add(new MenuFlyoutSeparator());

                var dl = new MenuFlyoutItem { Text = "离线下载整单", Icon = new FontIcon { Glyph = "\uE896" } };
                dl.Click += (_, _) =>
                {
                    var tracks = app.Library.GetTracks(app.Library.PlaylistTrackIds(pl.Id));
                    app.Cache.Download(tracks);
                    app.Library.Toast($"已开始下载「{pl.Name}」");
                };
                menu.Items.Add(dl);

                if (pl.CanDelete || !pl.IsFileBacked)
                {
                    menu.Items.Add(new MenuFlyoutSeparator());
                    var del = new MenuFlyoutItem { Text = "删除歌单…", Icon = new FontIcon { Glyph = "\uE74D" } };
                    del.Click += async (_, _) => await ConfirmDeletePlaylistAsync(pl);
                    menu.Items.Add(del);
                }

                navItem.ContextFlyout = menu;
                items.Add(navItem);
            }
            items.Add(MakeActionNavItem("新建歌单", "\uE710", () => app.RequestCreatePlaylist()));

            SyncSelectedNavItem(app.Selection);
        }
        finally
        {
            _suppressNavSync = false;
        }
    }

    private static NavigationViewItem MakeNavItem(string title, string glyph, SidebarItem tag, int? badgeCount = null)
    {
        var item = new NavigationViewItem
        {
            Content = title,
            Icon = new FontIcon { Glyph = glyph },
            Tag = tag
        };
        if (badgeCount is > 0)
        {
            item.InfoBadge = new InfoBadge { Value = badgeCount.Value };
        }
        return item;
    }

    private static NavigationViewItem MakePlaylistNavItem(
        string title,
        string glyph,
        SidebarItem tag,
        bool hasPendingDot,
        bool isPinned)
    {
        var grid = new Grid { ColumnSpacing = 6 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var label = new TextBlock
        {
            Text = title,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(label, 0);
        grid.Children.Add(label);

        if (hasPendingDot)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = SyncOrangeBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(dot, "有待写回 Emby 的修改");
            Grid.SetColumn(dot, 1);
            grid.Children.Add(dot);
        }

        if (isPinned)
        {
            var pinIcon = new FontIcon
            {
                Glyph = "\uE718",
                FontSize = 10,
                Style = (Style)Application.Current.Resources["SecondaryFontIconStyle"],
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(pinIcon, 2);
            grid.Children.Add(pinIcon);
        }

        return new NavigationViewItem
        {
            Content = grid,
            Icon = new FontIcon { Glyph = glyph },
            Tag = tag
        };
    }

    private static NavigationViewItem MakeActionNavItem(string title, string glyph, Action onInvoke)
    {
        return new NavigationViewItem
        {
            Content = new TextBlock
            {
                Text = title,
                Style = (Style)Application.Current.Resources["SecondaryTextBlockStyle"],
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            },
            Icon = new FontIcon
            {
                Glyph = glyph,
                Style = (Style)Application.Current.Resources["SecondaryFontIconStyle"]
            },
            SelectsOnInvoked = false,
            Tag = onInvoke
        };
    }

    private void SyncSelectedNavItem(SidebarItem selection)
    {
        if (selection.Kind == SidebarKind.Settings)
        {
            NavView.SelectedItem = NavView.SettingsItem;
            return;
        }
        foreach (var obj in NavView.MenuItems)
        {
            if (obj is NavigationViewItem nvi && nvi.Tag is SidebarItem item && item == selection)
            {
                NavView.SelectedItem = nvi;
                return;
            }
        }
    }

    // MARK: - Navigation

    private void OnNavItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (_suppressNavSync || AppModel.Current is not { } app) return;

        if (!string.IsNullOrEmpty(app.SearchText))
        {
            app.SearchText = "";
            GlobalSearchBox.Text = "";
        }

        if (args.IsSettingsInvoked)
        {
            if (app.Selection != SidebarItem.Settings) app.Selection = SidebarItem.Settings;
            else NavigateToSelection(SidebarItem.Settings);
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem { Tag: Action action })
        {
            action();
            return;
        }

        if (args.InvokedItemContainer is NavigationViewItem { Tag: SidebarItem item })
        {
            if (app.Selection != item) app.Selection = item;
            else NavigateToSelection(item);
        }
    }

    private void NavigateToSelection(SidebarItem selection)
    {
        var app = AppModel.Current;
        if (app is null) return;

        SyncSelectedNavItem(selection);
        ContentFrame.BackStack.Clear();

        switch (selection.Kind)
        {
            case SidebarKind.Home:
                ContentFrame.Navigate(typeof(HomePage));
                break;
            case SidebarKind.Songs:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "全部歌曲",
                    () => app.Library.Snapshot.Tracks.Values.ToList(),
                    TrackSortKey.Title));
                break;
            case SidebarKind.Albums:
                ContentFrame.Navigate(typeof(AlbumsGridPage));
                break;
            case SidebarKind.Artists:
                ContentFrame.Navigate(typeof(ArtistsGridPage));
                break;
            case SidebarKind.Genres:
                ContentFrame.Navigate(typeof(GenresGridPage));
                break;
            case SidebarKind.Favorites:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "我喜欢",
                    () => app.Library.Snapshot.Tracks.Values.Where(t => t.Favorite).ToList(),
                    TrackSortKey.DateAdded,
                    DefaultDescending: true));
                break;
            case SidebarKind.RecentlyAdded:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "最近添加",
                    () => app.Library.Snapshot.Tracks.Values.SortedBy(TrackSortKey.DateAdded, descending: true).Take(200).ToList(),
                    TrackSortKey.DateAdded,
                    DefaultDescending: true));
                break;
            case SidebarKind.MostPlayed:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "最常播放",
                    () => app.Library.Snapshot.Tracks.Values.Where(t => t.PlayCount > 0).ToList(),
                    TrackSortKey.PlayCount,
                    DefaultDescending: true));
                break;
            case SidebarKind.RecentlyPlayed:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "最近播放",
                    () => app.Library.Snapshot.Tracks.Values.Where(t => t.LastPlayed > 0).ToList(),
                    TrackSortKey.LastPlayed,
                    DefaultDescending: true));
                break;
            case SidebarKind.Downloaded:
                ContentFrame.Navigate(typeof(SongsCollectionPage), new SongsCollectionArgs(
                    "已下载",
                    () => app.Library.Snapshot.Tracks.Values.Where(t => app.Cache.IsDownloaded(t.Id)).ToList(),
                    TrackSortKey.Title));
                break;
            case SidebarKind.SmartPlaylist when !string.IsNullOrEmpty(selection.TargetId):
                ContentFrame.Navigate(typeof(SmartPlaylistDetailPage), selection.TargetId);
                break;
            case SidebarKind.Playlist when !string.IsNullOrEmpty(selection.TargetId):
                ContentFrame.Navigate(typeof(PlaylistDetailPage), selection.TargetId);
                break;
            case SidebarKind.Settings:
                ContentFrame.Navigate(typeof(SettingsPage));
                break;
        }

        UpdateBackButton();
    }

    private void OnDetailRequested(DetailRoute route)
    {
        var transition = new DrillInNavigationTransitionInfo();
        switch (route.Kind)
        {
            case DetailRouteKind.Album:
                ContentFrame.Navigate(typeof(AlbumDetailPage), route.Value, transition);
                break;
            case DetailRouteKind.Artist:
                ContentFrame.Navigate(typeof(ArtistDetailPage), route.Value, transition);
                break;
            case DetailRouteKind.Genre:
                ContentFrame.Navigate(typeof(GenreDetailPage), route.Value, transition);
                break;
        }
        UpdateBackButton();
    }

    private void OnContentFrameNavigated(object sender, NavigationEventArgs e) => UpdateBackButton();

    private void UpdateBackButton()
    {
        TitleBackBtn.Visibility = ContentFrame.CanGoBack ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
            UpdateBackButton();
        }
    }

    // MARK: - Search

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (AppModel.Current is not { } app) return;
        var q = sender.Text?.Trim() ?? "";
        app.SearchText = q;
        if (string.IsNullOrEmpty(q))
        {
            if (ContentFrame.Content is SearchResultsPage)
                NavigateToSelection(app.Selection);
        }
        else if (ContentFrame.Content is SearchResultsPage existing)
        {
            existing.UpdateQuery(q);
        }
        else
        {
            ContentFrame.Navigate(typeof(SearchResultsPage), q);
        }
    }

    private void OnSearchQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var q = (args.QueryText ?? sender.Text)?.Trim() ?? "";
        if (string.IsNullOrEmpty(q)) return;
        if (ContentFrame.Content is SearchResultsPage existing)
            existing.UpdateQuery(q);
        else
            ContentFrame.Navigate(typeof(SearchResultsPage), q);
    }

    // MARK: - Reactive State Refresh

    private void OnAppPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        var app = AppModel.Current;
        if (app is null) return;

        switch (e.PropertyName)
        {
            case nameof(AppModel.Selection):
                if (string.IsNullOrWhiteSpace(app.SearchText))
                    NavigateToSelection(app.Selection);
                break;
            case nameof(AppModel.SearchText):
                if (GlobalSearchBox.Text != app.SearchText)
                    GlobalSearchBox.Text = app.SearchText;
                break;
            case nameof(AppModel.InspectorVisible):
            case nameof(AppModel.InspectorTab):
                RefreshInspectorLayout(animate: true);
                RefreshToolbarHighlights();
                break;
            case nameof(AppModel.NowPlayingExpanded):
                RefreshNowPlayingOverlay(animate: true);
                break;
        }
    }

    private void OnSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsStore.DesktopLyricsEnabled) or nameof(SettingsStore.Equalizer))
        {
            RefreshToolbarHighlights();
        }
    }

    private void OnLibraryPendingChanged()
    {
        RefreshSyncStatus();
        RebuildSidebar();
    }

    private void UpdateDownloadedBadge()
    {
        var app = AppModel.Current;
        if (app is null || _downloadedNavItem is null) return;

        var count = app.Cache.DownloadedIds.Count;
        if (count == _lastDownloadedCount) return;
        _lastDownloadedCount = count;
        _downloadedNavItem.InfoBadge = count > 0 ? new InfoBadge { Value = count } : null;
    }

    private void RefreshInspectorLayout(bool animate)
    {
        var visible = AppModel.Current?.InspectorVisible == true;
        if (!animate)
        {
            _lastInspectorVisible = visible;
            _inspectorStoryboard?.Stop();
            InspectorCol.Width = visible ? new GridLength(304) : new GridLength(0);
            InspectorHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            InspectorHost.Opacity = visible ? 1.0 : 0.0;
            InspectorSlideTransform.X = visible ? 0 : 304;
            return;
        }

        if (visible == _lastInspectorVisible) return;
        _lastInspectorVisible = visible;

        _inspectorStoryboard?.Stop();
        var sb = new Storyboard();

        if (visible)
        {
            InspectorCol.Width = new GridLength(304);
            InspectorHost.Visibility = Visibility.Visible;
            InspectorHost.Opacity = 0.0;
            InspectorSlideTransform.X = 72;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var slideIn = new DoubleAnimation
            {
                From = 72,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideIn, InspectorSlideTransform);
            Storyboard.SetTargetProperty(slideIn, "X");

            var fadeIn = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = ease
            };
            Storyboard.SetTarget(fadeIn, InspectorHost);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");

            sb.Children.Add(slideIn);
            sb.Children.Add(fadeIn);
            _inspectorStoryboard = sb;
            sb.Begin();
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var slideOut = new DoubleAnimation
            {
                To = 72,
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = ease
            };
            Storyboard.SetTarget(slideOut, InspectorSlideTransform);
            Storyboard.SetTargetProperty(slideOut, "X");

            var fadeOut = new DoubleAnimation
            {
                To = 0,
                Duration = TimeSpan.FromMilliseconds(160),
                EasingFunction = ease
            };
            Storyboard.SetTarget(fadeOut, InspectorHost);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");

            sb.Children.Add(slideOut);
            sb.Children.Add(fadeOut);
            sb.Completed += (_, _) =>
            {
                if (!_lastInspectorVisible)
                {
                    InspectorHost.Visibility = Visibility.Collapsed;
                    InspectorCol.Width = new GridLength(0);
                }
            };
            _inspectorStoryboard = sb;
            sb.Begin();
        }
    }

    private void RefreshNowPlayingOverlay(bool animate)
    {
        var expanded = AppModel.Current?.NowPlayingExpanded == true;
        if (!animate)
        {
            _lastNowPlayingExpanded = expanded;
            _nowPlayingStoryboard?.Stop();
            NowPlayingHost.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            NowPlayingHost.Opacity = expanded ? 1.0 : 0.0;
            NowPlayingTransform.TranslateY = expanded ? 0 : 48;
            NowPlayingTransform.ScaleX = expanded ? 1.0 : 0.97;
            NowPlayingTransform.ScaleY = expanded ? 1.0 : 0.97;
            return;
        }

        if (expanded == _lastNowPlayingExpanded) return;
        _lastNowPlayingExpanded = expanded;

        _nowPlayingStoryboard?.Stop();
        var sb = new Storyboard();

        if (expanded)
        {
            NowPlayingHost.Visibility = Visibility.Visible;
            NowPlayingHost.Opacity = 0.0;
            NowPlayingTransform.TranslateY = 54;
            NowPlayingTransform.ScaleX = 0.97;
            NowPlayingTransform.ScaleY = 0.97;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(290);

            var slideUp = new DoubleAnimation { From = 54, To = 0, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(slideUp, NowPlayingTransform);
            Storyboard.SetTargetProperty(slideUp, "TranslateY");

            var scaleX = new DoubleAnimation { From = 0.97, To = 1.0, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(scaleX, NowPlayingTransform);
            Storyboard.SetTargetProperty(scaleX, "ScaleX");

            var scaleY = new DoubleAnimation { From = 0.97, To = 1.0, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(scaleY, NowPlayingTransform);
            Storyboard.SetTargetProperty(scaleY, "ScaleY");

            var fadeIn = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(240), EasingFunction = ease };
            Storyboard.SetTarget(fadeIn, NowPlayingHost);
            Storyboard.SetTargetProperty(fadeIn, "Opacity");

            sb.Children.Add(slideUp);
            sb.Children.Add(scaleX);
            sb.Children.Add(scaleY);
            sb.Children.Add(fadeIn);
            _nowPlayingStoryboard = sb;
            sb.Begin();
        }
        else
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(210);

            var slideDown = new DoubleAnimation { To = 48, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(slideDown, NowPlayingTransform);
            Storyboard.SetTargetProperty(slideDown, "TranslateY");

            var scaleX = new DoubleAnimation { To = 0.97, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(scaleX, NowPlayingTransform);
            Storyboard.SetTargetProperty(scaleX, "ScaleX");

            var scaleY = new DoubleAnimation { To = 0.97, Duration = dur, EasingFunction = ease };
            Storyboard.SetTarget(scaleY, NowPlayingTransform);
            Storyboard.SetTargetProperty(scaleY, "ScaleY");

            var fadeOut = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = ease };
            Storyboard.SetTarget(fadeOut, NowPlayingHost);
            Storyboard.SetTargetProperty(fadeOut, "Opacity");

            sb.Children.Add(slideDown);
            sb.Children.Add(scaleX);
            sb.Children.Add(scaleY);
            sb.Children.Add(fadeOut);
            sb.Completed += (_, _) =>
            {
                if (!_lastNowPlayingExpanded)
                {
                    NowPlayingHost.Visibility = Visibility.Collapsed;
                }
            };
            _nowPlayingStoryboard = sb;
            sb.Begin();
        }
    }

    private void RefreshToolbarHighlights()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var accent = App.ResolveThemeBrush(this, "AccentTextFillColorPrimaryBrush");

        ApplyToolbarIconState(LyricsToolbarIcon, app.InspectorVisible && app.InspectorTab == InspectorTab.Lyrics, accent);
        ApplyToolbarIconState(QueueToolbarIcon, app.InspectorVisible && app.InspectorTab == InspectorTab.Queue, accent);
        ApplyToolbarIconState(DesktopLyricsIcon, app.Settings.DesktopLyricsEnabled, accent);
        ApplyToolbarIconState(EqToolbarIcon, app.Settings.Equalizer.Enabled, accent);
    }

    private static void ApplyToolbarIconState(FontIcon icon, bool isActive, Brush accent)
    {
        if (isActive)
        {
            icon.Foreground = accent;
        }
        else
        {
            icon.ClearValue(IconElement.ForegroundProperty);
        }
    }

    private void RefreshSyncStatus()
    {
        var app = AppModel.Current;
        if (app is null) return;

        var state = app.Library.SyncState;
        switch (state.Kind)
        {
            case SyncStatusKind.Idle:
                SyncToolbarIcon.Visibility = Visibility.Visible;
                SyncToolbarRing.Visibility = Visibility.Collapsed;
                SyncToolbarRing.IsActive = false;

                SyncStatusDot.Visibility = Visibility.Visible;
                SyncStatusDot.Fill = app.Library.Pending.IsEmpty ? SyncGreenBrush : SyncOrangeBrush;
                SyncFooterRing.Visibility = Visibility.Collapsed;
                SyncFooterRing.IsActive = false;
                SyncWarnIcon.Visibility = Visibility.Collapsed;
                SyncFooterText.Text = app.Library.Pending.IsEmpty ? "已同步" : "待同步";
                ToolTipService.SetToolTip(SyncFooterText, null);
                break;

            case SyncStatusKind.Running:
                SyncToolbarIcon.Visibility = Visibility.Collapsed;
                SyncToolbarRing.Visibility = Visibility.Visible;
                SyncToolbarRing.IsActive = true;

                SyncStatusDot.Visibility = Visibility.Collapsed;
                SyncFooterRing.Visibility = Visibility.Visible;
                SyncFooterRing.IsActive = true;
                SyncWarnIcon.Visibility = Visibility.Collapsed;
                SyncFooterText.Text = string.IsNullOrEmpty(state.Message) ? "同步中…" : state.Message;
                ToolTipService.SetToolTip(SyncFooterText, state.Message);
                break;

            case SyncStatusKind.Failed:
                SyncToolbarIcon.Visibility = Visibility.Visible;
                SyncToolbarRing.Visibility = Visibility.Collapsed;
                SyncToolbarRing.IsActive = false;

                SyncStatusDot.Visibility = Visibility.Collapsed;
                SyncFooterRing.Visibility = Visibility.Collapsed;
                SyncFooterRing.IsActive = false;
                SyncWarnIcon.Visibility = Visibility.Visible;
                SyncFooterText.Text = string.IsNullOrEmpty(state.Message) ? "同步失败" : state.Message;
                ToolTipService.SetToolTip(SyncFooterText, state.Message);
                break;
        }
    }

    private void RefreshToast()
    {
        var msg = AppModel.Current?.Library.ToastMessage;
        _toastStoryboard?.Stop();

        if (string.IsNullOrWhiteSpace(msg))
        {
            if (ToastBanner.Visibility == Visibility.Visible)
            {
                var sb = new Storyboard();
                var fadeOut = new DoubleAnimation { To = 0, Duration = TimeSpan.FromMilliseconds(160) };
                Storyboard.SetTarget(fadeOut, ToastBanner);
                Storyboard.SetTargetProperty(fadeOut, "Opacity");
                sb.Children.Add(fadeOut);
                sb.Completed += (_, _) =>
                {
                    if (string.IsNullOrWhiteSpace(AppModel.Current?.Library.ToastMessage))
                        ToastBanner.Visibility = Visibility.Collapsed;
                };
                _toastStoryboard = sb;
                sb.Begin();
            }
        }
        else
        {
            ToastText.Text = msg;
            ToastBanner.Visibility = Visibility.Visible;
            ToastBanner.Opacity = 0;
            ToastTransform.Y = -14;

            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var sb = new Storyboard();
            var slide = new DoubleAnimation { From = -14, To = 0, Duration = TimeSpan.FromMilliseconds(220), EasingFunction = ease };
            Storyboard.SetTarget(slide, ToastTransform);
            Storyboard.SetTargetProperty(slide, "Y");
            var fade = new DoubleAnimation { From = 0, To = 1, Duration = TimeSpan.FromMilliseconds(200), EasingFunction = ease };
            Storyboard.SetTarget(fade, ToastBanner);
            Storyboard.SetTargetProperty(fade, "Opacity");
            sb.Children.Add(slide);
            sb.Children.Add(fade);
            _toastStoryboard = sb;
            sb.Begin();
        }
    }

    // MARK: - Toolbar Actions & Shortcuts

    private async void OnSyncClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app)
            await app.Library.SyncAsync(full: false);
    }

    private void OnToggleDesktopLyricsClick(object sender, RoutedEventArgs e)
    {
        if (AppModel.Current is { } app)
            app.Settings.DesktopLyricsEnabled = !app.Settings.DesktopLyricsEnabled;
    }

    private void OnEqualizerClick(object sender, RoutedEventArgs e) => AppModel.Current?.RequestEqualizer();
    private void OnToggleLyricsClick(object sender, RoutedEventArgs e) => AppModel.Current?.ToggleInspector(InspectorTab.Lyrics);
    private void OnToggleQueueClick(object sender, RoutedEventArgs e) => AppModel.Current?.ToggleInspector(InspectorTab.Queue);

    private void OnShortcutPlayPause(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.Player.TogglePlayPause();
    }

    private void OnShortcutPrev(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.Player.PreviousTrack();
    }

    private void OnShortcutNext(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.Player.NextTrack();
    }

    private void OnShortcutShuffle(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.Player.ToggleShuffle();
    }

    private void OnShortcutRepeat(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.Player.CycleRepeatMode();
    }

    private void OnShortcutNowPlaying(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (AppModel.Current is { } app && app.Player.CurrentTrack is not null)
            app.NowPlayingExpanded = !app.NowPlayingExpanded;
    }

    private void OnShortcutEqualizer(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.RequestEqualizer();
    }

    private async void OnShortcutSync(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (AppModel.Current is { } app)
            await app.Library.SyncAsync(full: false);
    }

    private void OnShortcutNewPlaylist(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.RequestCreatePlaylist();
    }

    private void OnShortcutNewSmartPlaylist(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.RequestEditSmartPlaylist(null);
    }

    private void OnShortcutLyrics(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.ToggleInspector(InspectorTab.Lyrics);
    }

    private void OnShortcutQueue(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        AppModel.Current?.ToggleInspector(InspectorTab.Queue);
    }

    private void OnShortcutSearch(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (AppModel.Current is { } app) app.NowPlayingExpanded = false;
        GlobalSearchBox.Focus(FocusState.Programmatic);
    }

    // MARK: - Modal Dialogs

    private async Task ShowDialogSafeAsync(ContentDialog dialog)
    {
        if (_dialogOpen || XamlRoot is null) return;
        _dialogOpen = true;
        try
        {
            dialog.XamlRoot = XamlRoot;
            dialog.RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default;
            await dialog.ShowAsync();
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async void OnAddToPlaylistRequested(IReadOnlyList<Track> tracks) =>
        await ShowDialogSafeAsync(new AddToPlaylistDialog(tracks));

    private async void OnEditMetadataRequested(Track track) =>
        await ShowDialogSafeAsync(new MetadataEditorDialog(track));

    private async void OnEditSmartPlaylistRequested(Spindle.Core.Library.SmartPlaylist? existing) =>
        await ShowDialogSafeAsync(new SmartPlaylistEditorDialog(existing));

    private async void OnCreatePlaylistRequested() =>
        await ShowDialogSafeAsync(new CreatePlaylistDialog());

    private async void OnRenamePlaylistRequested(Playlist playlist) =>
        await ShowDialogSafeAsync(new RenamePlaylistDialog(playlist));

    private async void OnEqualizerRequested() =>
        await ShowDialogSafeAsync(new EqualizerDialog());

    private async Task ConfirmDeletePlaylistAsync(Playlist pl)
    {
        var dialog = new ContentDialog
        {
            Title = $"删除歌单「{pl.Name}」？",
            Content = "此操作会同步删除 Emby 服务器上的该歌单。",
            PrimaryButtonText = "删除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close
        };

        if (_dialogOpen || XamlRoot is null) return;
        _dialogOpen = true;
        try
        {
            dialog.XamlRoot = XamlRoot;
            dialog.RequestedTheme = AppModel.Current?.RequestedTheme ?? ElementTheme.Default;
            var res = await dialog.ShowAsync();
            if (res == ContentDialogResult.Primary && AppModel.Current is { } app)
            {
                try
                {
                    await app.Library.DeletePlaylistAsync(pl.Id);
                    if (app.Selection == SidebarItem.Playlist(pl.Id))
                        app.Selection = SidebarItem.Home;
                }
                catch (Exception ex)
                {
                    app.Library.Toast($"删除失败：{ex.Message}");
                }
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }
}
