using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace ChaosLauncher
{
    public partial class MainWindow : Window
    {
        private LauncherConfig _config;
        private string _modsPath;
        private ModpackManifest _manifest;
        private SyncPlan _plan;
        private WikiDocument _wiki;

        private Dictionary<string, WikiCategory> _wikiCatMap = new Dictionary<string, WikiCategory>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, WikiEntry> _wikiByJar = new Dictionary<string, WikiEntry>(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, WikiEntry> _wikiById = new Dictionary<string, WikiEntry>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _installedJars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> _favoriteWikiIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string _selectedWikiCategory = "all";
        private List<ModRowItem> _allModRows = new List<ModRowItem>();
        private ObservableCollection<ActivityLogItem> _activityFeed = new ObservableCollection<ActivityLogItem>();

        private bool _isBusy;
        private CancellationTokenSource _cts;
        private CancellationTokenSource _toastCts;
        private DispatcherTimer _pingTimer;
        private Storyboard _pulseStoryboard;
        private TaskCompletionSource<bool> _modalTcs;

        private FontFamily FontDisplay => (FontFamily)Application.Current.Resources["FontDisplay"];
        private FontFamily FontBody => (FontFamily)Application.Current.Resources["FontBody"];
        private FontFamily FontMono => (FontFamily)Application.Current.Resources["FontMono"];

        public MainWindow()
        {
            InitializeComponent();
            ListLiveFeed.ItemsSource = _activityFeed;
            _pulseStoryboard = (Storyboard)Resources["PulseOnlineDot"];

            _config = UpdaterEngine.LoadConfig();
            if (_config.FavoriteWikiIds != null)
                foreach (var fid in _config.FavoriteWikiIds) _favoriteWikiIds.Add(fid);

            _modsPath = UpdaterEngine.DetectModsFolder(_config.ModsPath);
            if (_config.MaxParallelDownloads >= 1 && _config.MaxParallelDownloads <= 8)
                SliderThreads.Value = _config.MaxParallelDownloads;
            ChkStrictSync.IsChecked = _config.StrictModSync;

            TxtSettingsModsPath.Text = _modsPath;
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            TxtSettingsTLauncher.Text = string.IsNullOrEmpty(tl) ? "Não detectado (clique em Selecionar .exe)" : tl;

            // Load bundled/cached Wiki instantly (<20ms)
            ApplyWikiDocument(UpdaterEngine.LoadBundledOrCachedWiki());

            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            AppendLog("INFO", "Chaos Launcher v" + UpdaterEngine.LAUNCHER_VERSION + " iniciado.");
            RefreshDiagnosticsUi();

            await CheckForUpdatesAsync(deepVerify: false);

            // Refresh Wiki silently from GitHub in background
            var _bgWiki = Task.Run(async () =>
            {
                var remoteWiki = await UpdaterEngine.FetchRemoteWikiAsync(CancellationToken.None);
                if (remoteWiki != null && remoteWiki.entries != null && remoteWiki.entries.Count > 0)
                {
                    await Dispatcher.BeginInvoke(new Action(() =>
                    {
                        string prevId = (ListWikiMods.SelectedItem as WikiListItem)?.Entry?.id;
                        ApplyWikiDocument(remoteWiki, preserveSelectionId: prevId);
                        if (_manifest != null && _plan != null) PopulateModsList();
                    }));
                }
            });

            _pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _pingTimer.Tick += async (s, ev) => await RefreshServerPingAsync();
            _pingTimer.Start();
            await RefreshServerPingAsync();
        }

        // ==================== TOAST & IN-APP DARK MODAL (ZERO WINDOWS MESSAGEBOX!) ====================
        private async void ShowToast(string message, string accentHex = "#00E5B8")
        {
            _toastCts?.Cancel();
            _toastCts = new CancellationTokenSource();
            var token = _toastCts.Token;

            var brush = BrushFromHex(accentHex);
            ToastOverlay.BorderBrush = brush;
            ToastDot.Fill = brush;
            TxtToastMessage.Text = message;
            ToastOverlay.Visibility = Visibility.Visible;

            var fadeIn = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var slideIn = new DoubleAnimation(12, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            ToastOverlay.BeginAnimation(OpacityProperty, fadeIn);
            ToastTranslate.BeginAnimation(TranslateTransform.YProperty, slideIn);

            try
            {
                await Task.Delay(2500, token);
                var fadeOut = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(220));
                fadeOut.Completed += (s, ev) =>
                {
                    if (!token.IsCancellationRequested)
                        ToastOverlay.Visibility = Visibility.Collapsed;
                };
                ToastOverlay.BeginAnimation(OpacityProperty, fadeOut);
            }
            catch (TaskCanceledException) { }
        }

        private Task<bool> ShowModalAsync(string title, string body, string primaryText = "OK", string secondaryText = null, string primaryHex = "#00E5B8")
        {
            _modalTcs = new TaskCompletionSource<bool>();
            TxtModalTitle.Text = title;
            TxtModalBody.Text = body;
            BtnModalPrimary.Content = primaryText;

            if (primaryHex == "#00E5B8")
            {
                BtnModalPrimary.Background = (Brush)Resources["PrimaryCtaGradient"];
                BtnModalPrimary.Foreground = BrushFromHex("#041512");
            }
            else
            {
                BtnModalPrimary.Background = BrushFromHex(primaryHex);
                BtnModalPrimary.Foreground = Brushes.White;
            }

            if (string.IsNullOrEmpty(secondaryText))
            {
                BtnModalSecondary.Visibility = Visibility.Collapsed;
            }
            else
            {
                BtnModalSecondary.Content = secondaryText;
                BtnModalSecondary.Visibility = Visibility.Visible;
            }

            ModalOverlay.Opacity = 0;
            ModalOverlay.Visibility = Visibility.Visible;
            ModalOverlay.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
            return _modalTcs.Task;
        }

        private void CloseModal(bool result)
        {
            ModalOverlay.Visibility = Visibility.Collapsed;
            _modalTcs?.TrySetResult(result);
        }

        private void BtnModalPrimary_Click(object sender, RoutedEventArgs e) => CloseModal(true);
        private void BtnModalSecondary_Click(object sender, RoutedEventArgs e) => CloseModal(false);

        // ==================== COLOR-CODED LIVE FEED ====================
        private void AppendLog(string tag, string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Brush bg, fg;
                switch (tag.ToUpperInvariant())
                {
                    case "OK": bg = BrushFromHex("#102E29"); fg = BrushFromHex("#00E5B8"); break;
                    case "DL": bg = BrushFromHex("#10283B"); fg = BrushFromHex("#38BDF8"); break;
                    case "DEL": bg = BrushFromHex("#331422"); fg = BrushFromHex("#FF3B6B"); break;
                    case "ERR": bg = BrushFromHex("#3B1219"); fg = BrushFromHex("#F87171"); break;
                    default: bg = BrushFromHex("#1A2333"); fg = BrushFromHex("#94A3B8"); break;
                }

                _activityFeed.Add(new ActivityLogItem
                {
                    Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                    Tag = tag.ToUpperInvariant(),
                    Message = message,
                    TagBg = bg,
                    TagFg = fg
                });
                while (_activityFeed.Count > 120) _activityFeed.RemoveAt(0);
                ScrollLiveFeed.ScrollToEnd();
            }));
        }

        private void SetDockProgress(double overall, double filePct, string status, string metrics)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                ProgOverall.Value = Math.Max(0, Math.Min(100, overall));
                ProgFile.Value = Math.Max(0, Math.Min(100, filePct));
                if (status != null) TxtDockStatus.Text = status;
                if (metrics != null) TxtDockMetrics.Text = metrics;
            }));
        }

        // ==================== LIVE SERVER PING + PLAYER SKIN HEADS ====================
        private async Task RefreshServerPingAsync()
        {
            string host = _manifest?.server_ping_host ?? "enx-cirion-36.enx.host";
            int port = _manifest?.server_ping_port > 0 ? _manifest.server_ping_port : 10171;

            var ping = await ServerPinger.PingAsync(host, port);
            Dispatcher.Invoke(() =>
            {
                if (ping.Online)
                {
                    DotServerStatus.Fill = BrushFromHex("#00E5B8");
                    TxtServerState.Text = "ONLINE";
                    TxtServerState.Foreground = BrushFromHex("#00E5B8");
                    TxtServerPing.Text = ping.LatencyMs + " ms";
                    TxtServerPing.Foreground = BrushFromHex("#00E5B8");
                    TxtServerPlayers.Text = ping.PlayersOnline == 0
                        ? $"0 / {ping.PlayersMax} jogadores online"
                        : $"{ping.PlayersOnline} / {ping.PlayersMax} jogando agora";
                    TxtServerPlayers.Foreground = BrushFromHex("#E2E8F0");
                    try { _pulseStoryboard.Begin(this, true); } catch { }

                    // Populate online players skin heads!
                    PanelOnlinePlayers.Children.Clear();
                    if (ping.PlayerNames != null && ping.PlayerNames.Count > 0)
                    {
                        PanelOnlinePlayers.Visibility = Visibility.Visible;
                        foreach (var nick in ping.PlayerNames.Take(6))
                        {
                            var chip = new Border
                            {
                                Background = BrushFromHex("#0A101B"),
                                BorderBrush = BrushFromHex("#1F3047"),
                                BorderThickness = new Thickness(1),
                                CornerRadius = new CornerRadius(6),
                                Padding = new Thickness(5, 3, 7, 3),
                                Margin = new Thickness(0, 0, 5, 4)
                            };
                            var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                            var img = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 5, 0) };
                            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
                            sp.Children.Add(img);
                            sp.Children.Add(new TextBlock { Text = nick, FontFamily = FontMono, FontSize = 10, Foreground = BrushFromHex("#CBD5E1"), VerticalAlignment = VerticalAlignment.Center });
                            chip.Child = sp;
                            PanelOnlinePlayers.Children.Add(chip);

                            string capturedNick = nick;
                            var _loadHead = Task.Run(async () =>
                            {
                                var bmp = await IconCacheService.GetImageAsync($"https://mc-heads.net/avatar/{Uri.EscapeDataString(capturedNick)}/24", 24);
                                if (bmp != null)
                                    await Dispatcher.BeginInvoke(new Action(() => img.Source = bmp));
                            });
                        }
                    }
                    else
                    {
                        PanelOnlinePlayers.Visibility = Visibility.Collapsed;
                    }
                }
                else
                {
                    try { _pulseStoryboard.Stop(this); } catch { }
                    DotServerPulse.Opacity = 0;
                    DotServerStatus.Fill = BrushFromHex("#FF3B6B");
                    TxtServerState.Text = "OFFLINE";
                    TxtServerState.Foreground = BrushFromHex("#FF3B6B");
                    TxtServerPing.Text = "-- ms";
                    TxtServerPing.Foreground = BrushFromHex("#64748B");
                    TxtServerPlayers.Text = "Servidor desligado ou reiniciando";
                    TxtServerPlayers.Foreground = BrushFromHex("#94A3B8");
                    PanelOnlinePlayers.Visibility = Visibility.Collapsed;
                }
            });
        }

        private async void BtnRefreshPing_Click(object sender, RoutedEventArgs e)
        {
            TxtServerState.Text = "PING...";
            TxtServerState.Foreground = BrushFromHex("#38BDF8");
            DotServerStatus.Fill = BrushFromHex("#38BDF8");
            await RefreshServerPingAsync();
        }

        // ==================== WIKI SYSTEM (REAL ICONS + 5 ROADMAPS + FAVORITES) ====================
        private void ApplyWikiDocument(WikiDocument doc, string preserveSelectionId = null)
        {
            if (doc == null) return;
            _wiki = doc;
            _wikiCatMap.Clear();
            _wikiByJar.Clear();
            _wikiById.Clear();

            if (_wiki.categories != null)
                foreach (var c in _wiki.categories) _wikiCatMap[c.id] = c;
            if (_wiki.entries != null)
            {
                foreach (var e in _wiki.entries)
                {
                    if (!string.IsNullOrEmpty(e.jar)) _wikiByJar[e.jar] = e;
                    if (!string.IsNullOrEmpty(e.id)) _wikiById[e.id] = e;
                }
            }

            int playable = _wiki.entries?.Count(x => !x.is_library) ?? 0;
            int roadmapsCount = _wiki.roadmaps?.Count ?? 0;
            TxtNavWikiCount.Text = playable.ToString();
            TabWikiMods.Content = $"📖 Mods ({playable})";
            TabWikiRoadmaps.Content = $"🗺️ Trilhas & Guias ({roadmapsCount})";
            UpdateFavoritesTabLabel();

            ListWikiRoadmaps.ItemsSource = _wiki.roadmaps;
            BuildWikiCategoryPills();
            RefreshWikiList(preserveSelectionId);
        }

        private void UpdateFavoritesTabLabel()
        {
            if (TabWikiFavorites != null)
                TabWikiFavorites.Content = $"★ Favoritos ({_favoriteWikiIds.Count})";
        }

        private void WikiSubTab_Changed(object sender, RoutedEventArgs e)
        {
            if (ListWikiMods == null || ListWikiRoadmaps == null) return;
            bool isRoadmaps = TabWikiRoadmaps.IsChecked == true;

            PanelWikiCategories.Visibility = TabWikiMods.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PanelWikiSearchControls.Visibility = isRoadmaps ? Visibility.Collapsed : Visibility.Visible;
            ListWikiMods.Visibility = isRoadmaps ? Visibility.Collapsed : Visibility.Visible;
            ListWikiRoadmaps.Visibility = isRoadmaps ? Visibility.Visible : Visibility.Collapsed;

            if (isRoadmaps)
            {
                TxtWikiListCount.Text = $"Exibindo {_wiki?.roadmaps?.Count ?? 0} trilhas oficiais";
                if (ListWikiRoadmaps.SelectedItem == null && _wiki?.roadmaps?.Count > 0)
                    ListWikiRoadmaps.SelectedIndex = 0;
                else if (ListWikiRoadmaps.SelectedItem is WikiRoadmap rm)
                    RenderRoadmapArticle(rm);
            }
            else
            {
                RefreshWikiList();
            }
        }

        private void ListWikiRoadmaps_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListWikiRoadmaps.SelectedItem is WikiRoadmap rm)
                RenderRoadmapArticle(rm);
        }

        private void RenderRoadmapArticle(WikiRoadmap rm)
        {
            PanelWikiArticle.Children.Clear();
            ScrollWikiReader.ScrollToTop();

            var accent = BrushFromHex(rm.color ?? "#00E5B8");

            // Hero Header Card
            var hdr = new Border
            {
                Background = BrushFromHex("#0D131E"),
                BorderBrush = BrushFromHex("#23324B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20, 18, 20, 18),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var hs = new StackPanel();
            var bp = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
            bp.Children.Add(MakeBadge(rm.badge ?? "GUIA", "#142230", accent, accent));
            if (!string.IsNullOrEmpty(rm.estimated_time))
                bp.Children.Add(MakeBadge("⏱ " + rm.estimated_time, "#161E2C", BrushFromHex("#2A3954"), BrushFromHex("#CBD5E1")));
            hs.Children.Add(bp);

            hs.Children.Add(new TextBlock
            {
                Text = rm.title, FontFamily = FontDisplay, FontSize = 24, FontWeight = FontWeights.Bold,
                Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6)
            });
            hs.Children.Add(new TextBlock
            {
                Text = rm.subtitle, FontSize = 13.5, LineHeight = 21, Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap
            });
            hdr.Child = hs;
            PanelWikiArticle.Children.Add(hdr);

            // Roadmap Steps with Clickable Related Mod Jump Chips!
            if (rm.steps != null)
            {
                for (int i = 0; i < rm.steps.Count; i++)
                {
                    var st = rm.steps[i];
                    var card = new Border
                    {
                        Background = BrushFromHex("#0F1521"),
                        BorderBrush = BrushFromHex("#1F2B3F"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(12),
                        Padding = new Thickness(18, 15, 18, 15),
                        Margin = new Thickness(0, 0, 0, 12)
                    };
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = st.title, FontFamily = FontDisplay, FontSize = 15, FontWeight = FontWeights.Bold,
                        Foreground = accent, Margin = new Thickness(0, 0, 0, 6)
                    });
                    sp.Children.Add(new TextBlock
                    {
                        Text = st.desc, FontSize = 13, LineHeight = 21, Foreground = BrushFromHex("#E2E8F0"), TextWrapping = TextWrapping.Wrap
                    });

                    // Clickable jump buttons to related Wiki mods!
                    if (st.related_mods != null && st.related_mods.Count > 0)
                    {
                        var chips = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
                        foreach (var modId in st.related_mods)
                        {
                            WikiEntry linked = null;
                            if (!_wikiById.TryGetValue(modId, out linked))
                                linked = _wiki?.entries?.FirstOrDefault(x => x.id.IndexOf(modId, StringComparison.OrdinalIgnoreCase) >= 0);

                            if (linked != null)
                            {
                                string targetId = linked.id;
                                var btnJump = new Button
                                {
                                    Content = "📖 Ver mod: " + linked.name + " →",
                                    Style = (Style)Resources["MiniPillBtn"],
                                    Margin = new Thickness(0, 0, 7, 4),
                                    Foreground = BrushFromHex("#00E5B8")
                                };
                                btnJump.Click += (s, ev) => OpenModInWiki(targetId);
                                chips.Children.Add(btnJump);
                            }
                        }
                        if (chips.Children.Count > 0) sp.Children.Add(chips);
                    }

                    card.Child = sp;
                    PanelWikiArticle.Children.Add(card);
                }
            }
        }

        private void BuildWikiCategoryPills()
        {
            PanelWikiCategories.Children.Clear();
            if (_wiki?.categories == null) return;

            foreach (var cat in _wiki.categories)
            {
                bool active = string.Equals(_selectedWikiCategory, cat.id, StringComparison.OrdinalIgnoreCase);
                var accent = BrushFromHex(cat.color ?? "#00E5B8");

                var btn = new Button
                {
                    Tag = cat.id,
                    Cursor = Cursors.Hand,
                    Margin = new Thickness(0, 0, 6, 5),
                    Background = active ? BrushFromHex("#142830") : BrushFromHex("#101622"),
                    BorderBrush = active ? accent : BrushFromHex("#1F2C40"),
                    BorderThickness = new Thickness(1)
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 7, Height = 7, Fill = accent, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
                });
                sp.Children.Add(new TextBlock
                {
                    Text = cat.name, FontFamily = FontBody, FontSize = 11.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = active ? Brushes.White : BrushFromHex("#94A3B8")
                });

                btn.Content = sp;
                btn.Template = CreatePillButtonTemplate(8, new Thickness(10, 4, 10, 4));
                btn.Click += (s, ev) =>
                {
                    _selectedWikiCategory = (string)((Button)s).Tag;
                    if (_selectedWikiCategory == "biblioteca" && ChkShowLibraries.IsChecked != true)
                        ChkShowLibraries.IsChecked = true;
                    BuildWikiCategoryPills();
                    RefreshWikiList();
                };
                PanelWikiCategories.Children.Add(btn);
            }
        }

        private ControlTemplate CreatePillButtonTemplate(double radius, Thickness padding)
        {
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            bd.SetValue(Border.PaddingProperty, padding);
            bd.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            bd.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });

            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            cp.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            cp.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            return tpl;
        }

        private void RefreshWikiList(string selectId = null)
        {
            if (_wiki?.entries == null) return;
            bool favOnly = TabWikiFavorites?.IsChecked == true;
            string q = (TxtWikiSearch?.Text ?? "").Trim();
            bool showLibs = favOnly || ChkShowLibraries?.IsChecked == true || !string.IsNullOrEmpty(q) || _selectedWikiCategory == "biblioteca";

            IEnumerable<WikiEntry> seq = _wiki.entries;
            if (favOnly)
                seq = seq.Where(e => _favoriteWikiIds.Contains(e.id));
            else
            {
                if (!showLibs) seq = seq.Where(e => !e.is_library);
                if (!string.IsNullOrEmpty(_selectedWikiCategory) && _selectedWikiCategory != "all")
                    seq = seq.Where(e => string.Equals(e.category, _selectedWikiCategory, StringComparison.OrdinalIgnoreCase));
            }

            if (!string.IsNullOrEmpty(q))
            {
                seq = seq.Where(e =>
                    (e.name != null && e.name.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (e.tagline != null && e.tagline.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (e.summary != null && e.summary.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (e.jar != null && e.jar.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (e.jei != null && e.jei.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (e.first_crafts != null && e.first_crafts.Any(c =>
                        (c.item != null && c.item.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                        (c.desc != null && c.desc.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0))) ||
                    (e.tips != null && e.tips.Any(t => t.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)));
            }

            var items = seq.Select(e =>
            {
                _wikiCatMap.TryGetValue(e.category ?? "", out var cat);
                var li = new WikiListItem
                {
                    Entry = e,
                    CategoryName = cat?.name ?? "Mod",
                    CategoryBrush = BrushFromHex(cat?.color ?? "#00E5B8"),
                    IsFavorite = _favoriteWikiIds.Contains(e.id),
                    IconBitmap = IconCacheService.TryGetCachedSync(e.icon_url)
                };
                return li;
            }).ToList();

            ListWikiMods.ItemsSource = items;
            TxtWikiListCount.Text = favOnly
                ? $"{items.Count} mod(s) favoritado(s)"
                : (items.Count == 1 ? "1 mod encontrado" : $"Exibindo {items.Count} mods");

            // Lazy-load real Modrinth icons for top visible items smoothly in background!
            var _bgIcons = Task.Run(async () =>
            {
                foreach (var it in items.Take(45))
                {
                    if (it.IconBitmap == null && !string.IsNullOrEmpty(it.Entry.icon_url))
                    {
                        var bmp = await IconCacheService.GetImageAsync(it.Entry.icon_url, 48);
                        if (bmp != null)
                            await Dispatcher.BeginInvoke(new Action(() => it.IconBitmap = bmp));
                    }
                }
            });

            if (items.Count > 0)
            {
                WikiListItem target = null;
                if (!string.IsNullOrEmpty(selectId))
                    target = items.FirstOrDefault(x => string.Equals(x.Entry.id, selectId, StringComparison.OrdinalIgnoreCase));
                ListWikiMods.SelectedItem = target ?? items[0];
                if (ListWikiMods.SelectedItem != null)
                    ListWikiMods.ScrollIntoView(ListWikiMods.SelectedItem);
            }
            else
            {
                PanelWikiArticle.Children.Clear();
                PanelWikiArticle.Children.Add(new TextBlock
                {
                    Text = favOnly
                        ? "Você ainda não favoritou nenhum mod! Abra qualquer guia na aba 'Mods' e clique em '☆ Favoritar' para fixar seus mods favoritos aqui."
                        : "Nenhum mod encontrado para essa busca. Tente outro termo ou clique em 'Todos'.",
                    FontSize = 13.5, LineHeight = 22, Foreground = BrushFromHex("#94A3B8"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 20, 0, 0)
                });
            }
        }

        private void ListWikiMods_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ListWikiMods.SelectedItem is WikiListItem item && item.Entry != null)
                RenderWikiArticle(item.Entry, item);
        }

        private void RenderWikiArticle(WikiEntry entry, WikiListItem listItem = null)
        {
            PanelWikiArticle.Children.Clear();
            ScrollWikiReader.ScrollToTop();

            _wikiCatMap.TryGetValue(entry.category ?? "", out var cat);
            string catHex = cat?.color ?? "#00E5B8";
            var catBrush = BrushFromHex(catHex);
            bool installed = !string.IsNullOrEmpty(entry.jar) && _installedJars.Contains(entry.jar);
            bool isFav = _favoriteWikiIds.Contains(entry.id);

            // 1. HERO HEADER CARD WITH REAL 48x48 ICON + FAVORITE + COPY @JEI
            var headerCard = new Border
            {
                Background = BrushFromHex("#0D131E"),
                BorderBrush = BrushFromHex("#223047"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(20, 18, 20, 18),
                Margin = new Thickness(0, 0, 0, 16)
            };
            var headerStack = new StackPanel();

            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var badges = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            badges.Children.Add(MakeBadge(cat?.name ?? "Mod", "#162032", catBrush, catBrush));
            if (!string.IsNullOrEmpty(entry.difficulty))
                badges.Children.Add(MakeBadge("Nível: " + entry.difficulty, "#161E2C", BrushFromHex("#293750"), BrushFromHex("#CBD5E1")));
            badges.Children.Add(installed
                ? MakeBadge("✓ Instalado", "#0D2824", BrushFromHex("#19574D"), BrushFromHex("#00E5B8"))
                : MakeBadge("○ Pendente", "#2B1E0D", BrushFromHex("#6B4716"), BrushFromHex("#F59E0B")));
            topGrid.Children.Add(badges);

            var rightBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };

            // Favorite Toggle Button
            var btnFav = new Button
            {
                Content = isFav ? "★ Favorito" : "☆ Favoritar",
                Style = (Style)Resources["MiniPillBtn"],
                Foreground = isFav ? BrushFromHex("#FBBF24") : BrushFromHex("#CBD5E1"),
                BorderBrush = isFav ? BrushFromHex("#B45309") : BrushFromHex("#293850"),
                Margin = new Thickness(0, 0, 6, 0)
            };
            btnFav.Click += (s, ev) =>
            {
                if (_favoriteWikiIds.Contains(entry.id))
                {
                    _favoriteWikiIds.Remove(entry.id);
                    btnFav.Content = "☆ Favoritar";
                    btnFav.Foreground = BrushFromHex("#CBD5E1");
                    btnFav.BorderBrush = BrushFromHex("#293850");
                    if (listItem != null) listItem.IsFavorite = false;
                    ShowToast($"Removido dos favoritos: {entry.name}", "#94A3B8");
                }
                else
                {
                    _favoriteWikiIds.Add(entry.id);
                    btnFav.Content = "★ Favorito";
                    btnFav.Foreground = BrushFromHex("#FBBF24");
                    btnFav.BorderBrush = BrushFromHex("#B45309");
                    if (listItem != null) listItem.IsFavorite = true;
                    ShowToast($"★ {entry.name} salvo nos Favoritos!", "#FBBF24");
                }
                _config.FavoriteWikiIds = _favoriteWikiIds.ToList();
                UpdaterEngine.SaveConfig(_config);
                UpdateFavoritesTabLabel();
            };
            rightBtns.Children.Add(btnFav);

            if (!string.IsNullOrWhiteSpace(entry.jei))
            {
                string jeiTag = entry.jei;
                var btnJei = new Button
                {
                    Content = "JEI: " + jeiTag,
                    Style = (Style)Resources["MiniPillBtn"],
                    FontFamily = FontMono,
                    FontSize = 11,
                    Foreground = BrushFromHex("#00E5B8"),
                    ToolTip = "Copia a tag para colar na busca do JEI dentro do Minecraft!"
                };
                btnJei.Click += (s, ev) =>
                {
                    try { Clipboard.SetText(jeiTag); } catch { }
                    ShowToast($"✓ Tag '{jeiTag}' copiada para o JEI!");
                };
                rightBtns.Children.Add(btnJei);
            }
            topGrid.Children.Add(rightBtns);
            headerStack.Children.Add(topGrid);

            // Real Mod Icon + Title Row
            var titleRow = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var iconBorder = new Border
            {
                Width = 48, Height = 48, CornerRadius = new CornerRadius(11),
                Background = BrushFromHex("#0A0F18"),
                BorderBrush = catBrush, BorderThickness = new Thickness(1),
                ClipToBounds = true, Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var iconGrid = new Grid();
            iconGrid.Children.Add(new TextBlock
            {
                Text = !string.IsNullOrEmpty(entry.name) ? entry.name.Substring(0, 1).ToUpperInvariant() : "M",
                FontFamily = FontDisplay, FontSize = 20, FontWeight = FontWeights.Bold,
                Foreground = catBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            var headerImg = new Image { Stretch = Stretch.UniformToFill };
            RenderOptions.SetBitmapScalingMode(headerImg, BitmapScalingMode.HighQuality);
            iconGrid.Children.Add(headerImg);
            iconBorder.Child = iconGrid;
            DockPanel.SetDock(iconBorder, Dock.Left);
            titleRow.Children.Add(iconBorder);

            if (!string.IsNullOrEmpty(entry.icon_url))
            {
                var _loadHeroIcon = Task.Run(async () =>
                {
                    var bmp = await IconCacheService.GetImageAsync(entry.icon_url, 64);
                    if (bmp != null)
                        await Dispatcher.BeginInvoke(new Action(() =>
                        {
                            headerImg.Source = bmp;
                            if (listItem != null && listItem.IconBitmap == null) listItem.IconBitmap = bmp;
                        }));
                });
            }

            titleRow.Children.Add(new TextBlock
            {
                Text = entry.name, FontFamily = FontDisplay, FontSize = 24, FontWeight = FontWeights.Bold,
                Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            });
            headerStack.Children.Add(titleRow);

            headerStack.Children.Add(new TextBlock
            {
                Text = entry.summary ?? entry.tagline ?? "", FontFamily = FontBody, FontSize = 13.5,
                LineHeight = 22, Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap
            });
            headerCard.Child = headerStack;
            PanelWikiArticle.Children.Add(headerCard);

            // 2. COMO COMEÇAR
            if (entry.getting_started != null && entry.getting_started.Count > 0)
            {
                var startCard = MakeSectionCard("COMO COMEÇAR", "#00E5B8");
                var stack = (StackPanel)startCard.Child;
                for (int i = 0; i < entry.getting_started.Count; i++)
                {
                    var row = new Grid { Margin = new Thickness(0, 0, 0, i < entry.getting_started.Count - 1 ? 10 : 0) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var circle = new Border
                    {
                        Width = 22, Height = 22, CornerRadius = new CornerRadius(11),
                        Background = BrushFromHex("#10302C"), BorderBrush = BrushFromHex("#1E6359"), BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 1, 0, 0),
                        Child = new TextBlock { Text = (i + 1).ToString(), FontFamily = FontMono, FontSize = 11, Foreground = BrushFromHex("#00E5B8"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                    };
                    Grid.SetColumn(circle, 0);
                    row.Children.Add(circle);

                    var txt = new TextBlock { Text = entry.getting_started[i], FontSize = 13, LineHeight = 21, Foreground = BrushFromHex("#E2E8F0"), TextWrapping = TextWrapping.Wrap };
                    Grid.SetColumn(txt, 1);
                    row.Children.Add(txt);
                    stack.Children.Add(row);
                }
                PanelWikiArticle.Children.Add(startCard);
            }

            // 3. PRIMEIROS CRAFTS
            if (entry.first_crafts != null && entry.first_crafts.Count > 0)
            {
                var craftCard = MakeSectionCard("PRIMEIROS CRAFTS & ITENS-CHAVE", "#38BDF8");
                var stack = (StackPanel)craftCard.Child;
                foreach (var c in entry.first_crafts)
                {
                    var itemBox = new Border
                    {
                        Background = BrushFromHex("#0C121C"), BorderBrush = BrushFromHex("#1E2C42"), BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(13, 10, 13, 10), Margin = new Thickness(0, 0, 0, 8)
                    };
                    var boxStack = new StackPanel();
                    var tr = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                    tr.Children.Add(new TextBlock { Text = c.item, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center });

                    if (!string.IsNullOrWhiteSpace(c.jei))
                    {
                        string term = c.jei;
                        var btnTerm = new Button
                        {
                            Content = "JEI: " + term, Style = (Style)Resources["MiniPillBtn"], FontFamily = FontMono,
                            FontSize = 10.5, Foreground = BrushFromHex("#38BDF8"), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right
                        };
                        btnTerm.Click += (s, ev) =>
                        {
                            try { Clipboard.SetText(term); } catch { }
                            ShowToast($"✓ '{term}' copiado para buscar no JEI!", "#38BDF8");
                        };
                        tr.Children.Add(btnTerm);
                    }
                    boxStack.Children.Add(tr);
                    boxStack.Children.Add(new TextBlock { Text = c.desc, FontSize = 12.5, LineHeight = 19, Foreground = BrushFromHex("#94A3B8"), TextWrapping = TextWrapping.Wrap });
                    itemBox.Child = boxStack;
                    stack.Children.Add(itemBox);
                }
                PanelWikiArticle.Children.Add(craftCard);
            }

            // 4. PROGRESSÃO
            if (entry.progression != null && entry.progression.Count > 0)
            {
                var progCard = MakeSectionCard("PROGRESSÃO & COMO FICAR FORTE", "#A855F7");
                var stack = (StackPanel)progCard.Child;
                foreach (var p in entry.progression)
                {
                    var sp = new DockPanel { Margin = new Thickness(0, 0, 0, 7) };
                    var dot = new TextBlock { Text = "▸", Foreground = BrushFromHex("#A855F7"), FontSize = 13, Margin = new Thickness(0, 1, 9, 0) };
                    DockPanel.SetDock(dot, Dock.Left);
                    sp.Children.Add(dot);
                    sp.Children.Add(new TextBlock { Text = p, FontSize = 13, LineHeight = 20.5, Foreground = BrushFromHex("#E2E8F0"), TextWrapping = TextWrapping.Wrap });
                    stack.Children.Add(sp);
                }
                PanelWikiArticle.Children.Add(progCard);
            }

            // 5. DICAS (Amber Callout)
            if (entry.tips != null && entry.tips.Count > 0)
            {
                var tipOuter = new Border { Background = BrushFromHex("#19150E"), BorderBrush = BrushFromHex("#4A3614"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Margin = new Thickness(0, 0, 0, 14) };
                var tipGrid = new Grid();
                tipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
                tipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var bar = new Border { Background = BrushFromHex("#F59E0B"), CornerRadius = new CornerRadius(12, 0, 0, 12) };
                Grid.SetColumn(bar, 0);
                tipGrid.Children.Add(bar);

                var tipStack = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
                tipStack.Children.Add(new TextBlock { Text = "DICAS & SEGREDOS DA GALERA", FontFamily = FontMono, FontSize = 10.5, Foreground = BrushFromHex("#FBBF24"), Margin = new Thickness(0, 0, 0, 9) });
                foreach (var t in entry.tips)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var b = new TextBlock { Text = "•", Foreground = BrushFromHex("#F59E0B"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(b, Dock.Left);
                    row.Children.Add(b);
                    row.Children.Add(new TextBlock { Text = t, FontSize = 12.5, LineHeight = 20, Foreground = BrushFromHex("#FDE68A"), TextWrapping = TextWrapping.Wrap });
                    tipStack.Children.Add(row);
                }
                Grid.SetColumn(tipStack, 1);
                tipGrid.Children.Add(tipStack);
                tipOuter.Child = tipGrid;
                PanelWikiArticle.Children.Add(tipOuter);
            }

            if (!string.IsNullOrEmpty(entry.jar))
            {
                PanelWikiArticle.Children.Add(new TextBlock
                {
                    Text = "Arquivo no modpack: " + entry.jar, FontFamily = FontMono, FontSize = 10.5,
                    Foreground = BrushFromHex("#475569"), Margin = new Thickness(2, 2, 0, 6)
                });
            }
        }

        // ==================== 1-CLICK SHADERS MANAGER ====================
        private void PopulateShadersUi()
        {
            PanelShadersList.Children.Clear();
            if (_manifest?.shaders == null || _manifest.shaders.Count == 0) return;

            TxtNavShadersCount.Text = _manifest.shaders.Count.ToString();
            string shaderDir = UpdaterEngine.GetShaderpacksFolder(_modsPath);

            foreach (var sh in _manifest.shaders)
            {
                string destFile = Path.Combine(shaderDir, sh.filename);
                bool installed = File.Exists(destFile);
                var tierBrush = BrushFromHex(sh.tier_color ?? "#00E5B8");

                var card = new Border
                {
                    Background = BrushFromHex("#111722"),
                    BorderBrush = installed ? BrushFromHex("#1C5249") : BrushFromHex("#1E293B"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(18, 15, 18, 15),
                    Margin = new Thickness(0, 0, 0, 12)
                };

                var g = new Grid();
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                // Shader Icon
                var iconBox = new Border
                {
                    Width = 46, Height = 46, CornerRadius = new CornerRadius(11),
                    Background = BrushFromHex("#0A0F18"), BorderBrush = tierBrush, BorderThickness = new Thickness(1),
                    ClipToBounds = true, VerticalAlignment = VerticalAlignment.Center
                };
                var iconImg = new Image { Stretch = Stretch.UniformToFill };
                RenderOptions.SetBitmapScalingMode(iconImg, BitmapScalingMode.HighQuality);
                iconBox.Child = iconImg;
                Grid.SetColumn(iconBox, 0);
                g.Children.Add(iconBox);

                if (!string.IsNullOrEmpty(sh.icon_url))
                {
                    string u = sh.icon_url;
                    var _loadShIcon = Task.Run(async () =>
                    {
                        var bmp = await IconCacheService.GetImageAsync(u, 64);
                        if (bmp != null) await Dispatcher.BeginInvoke(new Action(() => iconImg.Source = bmp));
                    });
                }

                // Info
                var info = new StackPanel { Margin = new Thickness(10, 0, 18, 0), VerticalAlignment = VerticalAlignment.Center };
                var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 5) };
                titleLine.Children.Add(new TextBlock
                {
                    Text = sh.name, FontFamily = FontDisplay, FontSize = 15.5, FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0)
                });
                titleLine.Children.Add(MakeBadge(sh.tier ?? "SHADER", "#162032", tierBrush, tierBrush));
                titleLine.Children.Add(MakeBadge(UpdaterEngine.FormatSize(sh.size), "#141C2A", BrushFromHex("#27354C"), BrushFromHex("#94A3B8")));
                info.Children.Add(titleLine);

                info.Children.Add(new TextBlock
                {
                    Text = sh.desc, FontSize = 12.5, LineHeight = 19, Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4)
                });
                info.Children.Add(new TextBlock
                {
                    Text = "PC recomendado: " + sh.recommended_gpu + "  •  Arquivo: " + sh.filename,
                    FontFamily = FontMono, FontSize = 10.5, Foreground = BrushFromHex("#64748B")
                });
                Grid.SetColumn(info, 1);
                g.Children.Add(info);

                // Action Buttons
                var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                ShaderEntry captured = sh;

                if (installed)
                {
                    actions.Children.Add(MakeBadge("✓ Instalado", "#0D2824", BrushFromHex("#19574D"), BrushFromHex("#00E5B8")));
                    var btnRem = new Button { Content = "Remover", Style = (Style)Resources["MiniPillBtn"], Margin = new Thickness(6, 0, 0, 0) };
                    btnRem.Click += (s, ev) =>
                    {
                        try
                        {
                            if (File.Exists(destFile)) File.Delete(destFile);
                            ShowToast($"Shader '{captured.name}' removido.", "#FF3B6B");
                            PopulateShadersUi();
                        }
                        catch (Exception ex) { ShowToast("Erro: " + ex.Message, "#FF3B6B"); }
                    };
                    actions.Children.Add(btnRem);
                }
                else
                {
                    var btnInst = new Button
                    {
                        Content = "⬇ Instalar", Style = (Style)Resources["GhostButtonStyle"], Height = 36,
                        BorderBrush = tierBrush, Foreground = Brushes.White
                    };
                    btnInst.Click += async (s, ev) =>
                    {
                        btnInst.IsEnabled = false;
                        btnInst.Content = "Baixando...";
                        try
                        {
                            await UpdaterEngine.DownloadShaderAsync(captured, _modsPath, pct =>
                                Dispatcher.BeginInvoke(new Action(() => btnInst.Content = $"{pct:F0}%")), CancellationToken.None);
                            AppendLog("OK", $"Shader instalado: {captured.name}");
                            ShowToast($"✓ Shader '{captured.name}' instalado! Aperte O no jogo.");
                            PopulateShadersUi();
                        }
                        catch (Exception ex)
                        {
                            btnInst.IsEnabled = true;
                            btnInst.Content = "⬇ Instalar";
                            ShowToast("Falha ao baixar shader: " + ex.Message, "#FF3B6B");
                        }
                    };
                    actions.Children.Add(btnInst);
                }

                Grid.SetColumn(actions, 2);
                g.Children.Add(actions);

                card.Child = g;
                PanelShadersList.Children.Add(card);
            }
        }

        private void BtnOpenShadersFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string dir = UpdaterEngine.GetShaderpacksFolder(_modsPath);
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }
            catch { }
        }

        // ==================== PC DIAGNOSTICS & BACKUP ====================
        private void RefreshDiagnosticsUi()
        {
            var diag = DiagnosticsService.RunDiagnostics(_modsPath);
            TxtDiagSummary.Text = diag.SummaryText;
            TxtDiagSummary.Foreground = BrushFromHex(diag.SummaryColorHex);
            TxtDiagDetail.Text =
                $"RAM do PC: {(diag.TotalRamGb > 0 ? diag.TotalRamGb + " GB" : "?")}  •  " +
                $"Minecraft: {(diag.IsMinecraftRunning ? "Aberto" : "Fechado")}  •  " +
                $"Perfil '{diag.ProfileName}': {(diag.ProfileExists ? "Detectado ✓" : "Novo perfil")}";
        }

        private void BtnRunDiag_Click(object sender, RoutedEventArgs e)
        {
            RefreshDiagnosticsUi();
            ShowToast("✓ Diagnóstico do PC atualizado!");
        }

        private void BtnAddServerDat_Click(object sender, RoutedEventArgs e)
        {
            string ip = _manifest?.server_ip ?? "chaos.jogar.io";
            bool added = MinecraftNbtHelper.EnsureServerInList(_modsPath, "Chaos Server", ip, out string msg);
            AppendLog(added ? "OK" : "INFO", msg);
            ShowToast(added ? "✓ Chaos Server adicionado no Multiplayer!" : "ℹ " + msg, added ? "#00E5B8" : "#38BDF8");
        }

        private void BtnBackupUser_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Salvar Backup de Waypoints, Mapa e Controles",
                Filter = "Arquivo ZIP (*.zip)|*.zip",
                FileName = $"ChaosServer_Backup_{DateTime.Now:yyyyMMdd_HHmm}.zip",
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    string res = BackupService.CreateBackup(_modsPath, dlg.FileName);
                    AppendLog("OK", res);
                    ShowToast("✓ " + res);
                }
                catch (Exception ex)
                {
                    ShowToast("Erro no backup: " + ex.Message, "#FF3B6B");
                }
            }
        }

        private async void BtnRestoreUser_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Selecionar Backup do Chaos Server (.zip)",
                Filter = "Arquivo ZIP (*.zip)|*.zip"
            };
            if (dlg.ShowDialog() == true)
            {
                bool ok = await ShowModalAsync(
                    "Restaurar Backup?",
                    "Isso vai restaurar seus Waypoints do Xaero, Mapa explorado, Controles (options.txt) e Lista de Servidores a partir do arquivo selecionado.\n\nCertifique-se de que o Minecraft está fechado.",
                    "Restaurar agora", "Cancelar");
                if (!ok) return;

                try
                {
                    string res = BackupService.RestoreBackup(_modsPath, dlg.FileName);
                    AppendLog("OK", res);
                    ShowToast("✓ " + res);
                }
                catch (Exception ex)
                {
                    await ShowModalAsync("Erro ao restaurar", ex.Message, "Fechar", null, "#FF3B6B");
                }
            }
        }

        // ==================== SELF-UPDATER ====================
        private async void BtnSelfUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_manifest == null || string.IsNullOrEmpty(_manifest.launcher_download_url)) return;
            bool ok = await ShowModalAsync(
                $"Atualizar Chaos Launcher para v{_manifest.launcher_version}?",
                "O launcher vai baixar a versão mais recente do GitHub, substituir este executável automaticamente e reabrir em poucos segundos!",
                "Atualizar e Reabrir", "Agora não");
            if (!ok) return;

            SetBusy(true);
            try
            {
                SetDockProgress(0, 0, $"Baixando ChaosLauncher v{_manifest.launcher_version}...", "Self-Update");
                await UpdaterEngine.ApplySelfUpdateAsync(_manifest.launcher_download_url, pct =>
                    SetDockProgress(pct, pct, $"Baixando nova versão do Launcher...", $"{pct:F0}%"), CancellationToken.None);
                Application.Current.Shutdown();
            }
            catch (Exception ex)
            {
                SetBusy(false);
                await ShowModalAsync("Erro na auto-atualização", ex.Message, "Fechar", null, "#FF3B6B");
            }
        }

        // ==================== CHECK & SYNC ENGINE ====================
        private async Task CheckForUpdatesAsync(bool deepVerify)
        {
            if (_isBusy) return;
            SetBusy(true);
            _cts = new CancellationTokenSource();

            try
            {
                SetDockProgress(0, 0, deepVerify ? "Verificando integridade SHA-256 dos 309 mods..." : "Consultando manifesto oficial no GitHub...", "");
                TxtTopBadge.Text = deepVerify ? "Verificando SHA-256..." : "Checando atualizações...";
                TxtTopContext.Text = "Conectando ao GitHub...";

                _manifest = await UpdaterEngine.FetchManifestAsync();
                PopulateManifestUi();
                PopulateShadersUi();

                // Check for newer Launcher EXE version!
                if (UpdaterEngine.IsNewerVersion(_manifest.launcher_version, UpdaterEngine.LAUNCHER_VERSION))
                {
                    TxtSelfUpdateLabel.Text = $"✨ Nova versão v{_manifest.launcher_version} — Atualizar";
                    BtnSelfUpdate.Visibility = Visibility.Visible;
                }

                AppendLog("INFO", $"Manifesto v{_manifest.version} ({_manifest.title}) sincronizado.");

                _plan = await UpdaterEngine.BuildPlanAsync(
                    _manifest, _modsPath, deepVerify,
                    (checkedCount, total, fn) =>
                    {
                        double pct = (checkedCount * 100.0) / Math.Max(1, total);
                        SetDockProgress(pct, pct, $"Verificando {fn}...", $"{checkedCount}/{total} SHA-256");
                    },
                    _cts.Token,
                    strictSync: _config.StrictModSync
                );

                _installedJars.Clear();
                var pendingSet = new HashSet<string>(_plan.ToDownload.Select(x => x.filename), StringComparer.OrdinalIgnoreCase);
                foreach (var mod in _manifest.mods)
                    if (!pendingSet.Contains(mod.filename)) _installedJars.Add(mod.filename);

                PopulateModsList();
                if (TabWikiMods.IsChecked == true && ListWikiMods.SelectedItem is WikiListItem sel && sel.Entry != null)
                    RenderWikiArticle(sel.Entry, sel);

                UpdateDockStateFromPlan();
                RefreshDiagnosticsUi();

                if (_plan.IsUpToDate)
                    AppendLog("OK", $"Modpack 100% em dia ({_plan.TotalManagedCount}/{_plan.TotalManagedCount} mods).");
                else
                    AppendLog("INFO", $"Pendentes: {_plan.ToDownload.Count} baixar ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)}) | {_plan.ToRemove.Count} remover.");
            }
            catch (OperationCanceledException)
            {
                AppendLog("INFO", "Operação cancelada.");
                SetDockProgress(0, 0, "Cancelado.", "");
            }
            catch (Exception ex)
            {
                AppendLog("ERR", ex.Message);
                SetDockProgress(0, 0, "Falha ao conectar no GitHub. Tente 'Atualizações'.", "Offline");
                TxtTopBadge.Text = "Sem conexão";
                BadgeSyncState.Background = BrushFromHex("#2E1420");
                BadgeSyncState.BorderBrush = BrushFromHex("#6B2440");
                TxtTopBadge.Foreground = BrushFromHex("#FF3B6B");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private async Task ExecuteSyncAsync()
        {
            if (_isBusy || _manifest == null || _plan == null) return;

            // Pre-flight check: warn if Minecraft is still running!
            if (DiagnosticsService.IsMinecraftRunning())
            {
                bool proceed = await ShowModalAsync(
                    "Minecraft ainda está aberto!",
                    "Detectamos que o Minecraft/NeoForge está rodando agora. Atualizar ou remover mods com o jogo aberto pode causar arquivos bloqueados.\n\nRecomendamos fechar o Minecraft primeiro.",
                    "Continuar mesmo assim", "Cancelar e fechar o jogo", "#F59E0B");
                if (!proceed) return;
            }

            SetBusy(true);
            _cts = new CancellationTokenSource();

            try
            {
                TxtTopBadge.Text = _plan.IsFullInstall ? "Instalando modpack..." : "Atualizando modpack...";
                TxtTopContext.Text = $"Baixando {_plan.ToDownload.Count} mods...";
                BtnPrimaryAction.Content = "✕  CANCELAR";
                BtnPrimaryAction.Background = BrushFromHex("#FF3B6B");
                BtnPrimaryAction.Foreground = Brushes.White;
                BtnPrimaryAction.IsEnabled = true;

                int threads = Math.Max(1, Math.Min(8, (int)SliderThreads.Value));
                AppendLog("DL", $"Sincronizando {_plan.ToDownload.Count} mods ({threads} threads)...");

                await UpdaterEngine.ExecuteSyncAsync(
                    _plan, _modsPath, threads,
                    (tag, msg) => AppendLog(tag, msg),
                    (overall, filePct, status, metrics) => SetDockProgress(overall, filePct, status, metrics),
                    _cts.Token
                );

                // Auto-inject chaos.jogar.io into servers.dat if not already present!
                string ip = _manifest.server_ip ?? "chaos.jogar.io";
                if (MinecraftNbtHelper.EnsureServerInList(_modsPath, "Chaos Server", ip, out string srvMsg))
                    AppendLog("OK", srvMsg);

                _plan = await UpdaterEngine.BuildPlanAsync(_manifest, _modsPath, false, null, CancellationToken.None, strictSync: _config.StrictModSync);
                _installedJars.Clear();
                var pendingSet = new HashSet<string>(_plan.ToDownload.Select(x => x.filename), StringComparer.OrdinalIgnoreCase);
                foreach (var mod in _manifest.mods)
                    if (!pendingSet.Contains(mod.filename)) _installedJars.Add(mod.filename);

                PopulateModsList();
                UpdateDockStateFromPlan();
                AppendLog("OK", "Todos os 309 mods estão prontos para jogar!");
                ShowToast("✓ Modpack 100% atualizado e pronto!");
            }
            catch (OperationCanceledException)
            {
                AppendLog("INFO", "Download cancelado pelo usuário.");
                SetDockProgress(0, 0, "Download cancelado.", "");
                UpdateDockStateFromPlan();
            }
            catch (Exception ex)
            {
                AppendLog("ERR", ex.Message);
                await ShowModalAsync("Erro na sincronização", ex.Message, "Entendi", null, "#FF3B6B");
                UpdateDockStateFromPlan();
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void PopulateManifestUi()
        {
            if (_manifest == null) return;
            TxtHeroVersion.Text = "ATUALIZAÇÃO v" + _manifest.version;
            TxtHeroDate.Text = _manifest.date;
            TxtHeroTitle.Text = _manifest.title;
            TxtHeroSubtitle.Text = _manifest.subtitle;
            TxtServerIp.Text = _manifest.server_ip;
            TxtNavModsLabel.Text = $"Mods ({_manifest.mods.Count})";
            TxtModsHeader.Text = $"Pacote Completo ({_manifest.mods.Count} Mods)";
            TxtFooterPack.Text = $"Pack v{_manifest.version} • {_manifest.mods.Count} mods";
            TxtFeedCount.Text = $"{_manifest.mods.Count} mods";

            // Dynamic Community Notice & Funding Widget
            var com = _manifest.community;
            if (com != null && com.notice_enabled && !string.IsNullOrWhiteSpace(com.notice_text))
            {
                TxtNoticeTag.Text = com.notice_tag ?? "AVISO";
                TxtNoticeText.Text = com.notice_text;
                BannerCommunityNotice.Visibility = Visibility.Visible;
            }
            else
            {
                BannerCommunityNotice.Visibility = Visibility.Collapsed;
            }

            if (com != null && com.funding_enabled && com.funding_total > 0)
            {
                TxtFundingTitle.Text = com.funding_title ?? "Servidor EnxadaHost";
                TxtFundingRatio.Text = $"{com.funding_paid}/{com.funding_total} pagos";
                TxtFundingPrice.Text = com.funding_price ?? "";
                ProgFunding.Value = Math.Min(100, (com.funding_paid * 100.0) / Math.Max(1, com.funding_total));
                BtnCopyPix.Visibility = string.IsNullOrWhiteSpace(com.funding_pix) ? Visibility.Collapsed : Visibility.Visible;
                CardFunding.Visibility = Visibility.Visible;
            }
            else
            {
                CardFunding.Visibility = Visibility.Collapsed;
            }

            // Highlights
            PanelHighlights.Children.Clear();
            foreach (var h in _manifest.highlights)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
                var dot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = BrushFromHex("#00E5B8"), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0) };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock { Text = h, FontSize = 12.5, LineHeight = 18.5, Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap });
                PanelHighlights.Children.Add(row);
            }

            // Patch notes
            PanelPatches.Children.Clear();
            foreach (var p in _manifest.patches)
            {
                var card = new Border { Background = BrushFromHex("#111722"), BorderBrush = BrushFromHex("#1E293B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 16, 20, 16), Margin = new Thickness(0, 0, 0, 14) };
                var sp = new StackPanel();
                var hdr = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                hdr.Children.Add(new TextBlock { Text = p.title, FontFamily = FontDisplay, FontSize = 16.5, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
                hdr.Children.Add(new TextBlock { Text = p.date, FontFamily = FontMono, FontSize = 11, Foreground = BrushFromHex("#00E5B8"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
                sp.Children.Add(hdr);

                foreach (var line in p.items)
                {
                    string badgeTxt = "•"; Brush badgeBg = BrushFromHex("#1E293B"); Brush badgeFg = BrushFromHex("#94A3B8"); string cleanLine = line;
                    if (line.StartsWith("+ ")) { badgeTxt = "ADD"; badgeBg = BrushFromHex("#0F2D27"); badgeFg = BrushFromHex("#00E5B8"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("^ ")) { badgeTxt = "UPD"; badgeBg = BrushFromHex("#10273B"); badgeFg = BrushFromHex("#38BDF8"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("* ")) { badgeTxt = "FIX"; badgeBg = BrushFromHex("#2E230E"); badgeFg = BrushFromHex("#FBBF24"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("- ")) { badgeTxt = "REM"; badgeBg = BrushFromHex("#331422"); badgeFg = BrushFromHex("#FF3B6B"); cleanLine = line.Substring(2); }

                    var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var pill = new Border { Background = badgeBg, CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0), Child = new TextBlock { Text = badgeTxt, FontFamily = FontMono, FontSize = 9.5, Foreground = badgeFg } };
                    Grid.SetColumn(pill, 0); row.Children.Add(pill);
                    var tb = new TextBlock { Text = cleanLine, FontSize = 12.5, LineHeight = 19, Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap };
                    Grid.SetColumn(tb, 1); row.Children.Add(tb);
                    sp.Children.Add(row);
                }
                card.Child = sp;
                PanelPatches.Children.Add(card);
            }

            // Featured categories on Mods page
            PanelFeaturedCats.Children.Clear();
            foreach (var cat in _manifest.featured_categories)
            {
                var card = new Border { Background = BrushFromHex("#111722"), BorderBrush = BrushFromHex("#1E293B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 8, 8) };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock { Text = cat.name, FontFamily = FontDisplay, FontSize = 13, FontWeight = FontWeights.Bold, Foreground = BrushFromHex(cat.color ?? "#00E5B8"), Margin = new Thickness(0, 0, 0, 3) });
                sp.Children.Add(new TextBlock { Text = cat.mods, FontSize = 11.5, LineHeight = 16, Foreground = BrushFromHex("#94A3B8"), TextWrapping = TextWrapping.Wrap });
                card.Child = sp;
                PanelFeaturedCats.Children.Add(card);
            }
        }

        private void PopulateModsList()
        {
            if (_manifest == null) return;
            var missing = new HashSet<string>(_plan?.ToDownload.Select(x => x.filename) ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);

            _allModRows = _manifest.mods.Select(m =>
            {
                bool ok = !missing.Contains(m.filename);
                _wikiByJar.TryGetValue(m.filename, out var we);
                string catName = "Modpack";
                string catColor = "#64748B";
                if (we != null && _wikiCatMap.TryGetValue(we.category ?? "", out var wc))
                {
                    catName = wc.name;
                    catColor = wc.color;
                }
                return new ModRowItem
                {
                    DisplayName = we?.name ?? UpdaterEngine.BeautifyModName(m.filename),
                    Filename = m.filename,
                    CategoryName = catName,
                    CategoryColor = catColor,
                    SizeText = UpdaterEngine.FormatSize(m.size),
                    IsInstalled = ok,
                    StatusText = ok ? "✓ OK" : "⬇ Baixar",
                    WikiId = we?.id ?? ""
                };
            }).OrderBy(r => r.IsInstalled).ThenBy(r => r.DisplayName).ToList();

            ApplyModSearchFilter();
        }

        private void ApplyModSearchFilter()
        {
            string q = (TxtModSearch.Text ?? "").Trim();
            TxtSearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;
            if (string.IsNullOrEmpty(q))
                ListMods.ItemsSource = _allModRows;
            else
                ListMods.ItemsSource = _allModRows.Where(m =>
                    m.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    m.Filename.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    m.CategoryName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        private void UpdateDockStateFromPlan()
        {
            if (_plan == null) return;
            if (_plan.IsUpToDate)
            {
                SetDockProgress(100, 100, $"Todos os {_plan.TotalManagedCount} mods sincronizados e prontos", $"{_plan.TotalManagedCount}/{_plan.TotalManagedCount} OK");
                TxtTopBadge.Text = $"✓ Atualizado • v{_manifest.version}";
                TxtTopContext.Text = "Pronto para entrar em chaos.jogar.io";
                BadgeSyncState.Background = BrushFromHex("#0D2824");
                BadgeSyncState.BorderBrush = BrushFromHex("#19574D");
                TxtTopBadge.Foreground = BrushFromHex("#00E5B8");

                BtnPrimaryAction.Content = "▶  JOGAR";
                BtnPrimaryAction.Background = (Brush)Resources["PrimaryCtaGradient"];
                BtnPrimaryAction.Foreground = BrushFromHex("#041512");
            }
            else if (_plan.IsFullInstall)
            {
                SetDockProgress(0, 0, $"Instalação completa: {_plan.ToDownload.Count} mods ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)})", "Novo jogador");
                TxtTopBadge.Text = $"Instalação Completa • v{_manifest.version}";
                TxtTopContext.Text = $"{_plan.ToDownload.Count} mods serão instalados automaticamente";
                BadgeSyncState.Background = BrushFromHex("#10273B");
                BadgeSyncState.BorderBrush = BrushFromHex("#1E5078");
                TxtTopBadge.Foreground = BrushFromHex("#38BDF8");

                BtnPrimaryAction.Content = "⬇  INSTALAR MODPACK";
                BtnPrimaryAction.Background = BrushFromHex("#38BDF8");
                BtnPrimaryAction.Foreground = BrushFromHex("#04131E");
            }
            else
            {
                string detail;
                if (_plan.ToDownload.Count > 0 && _plan.ToRemove.Count > 0)
                    detail = $"{_plan.ToDownload.Count} baixar ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)}) • {_plan.ToRemove.Count} remover";
                else if (_plan.ToDownload.Count > 0)
                    detail = $"{_plan.ToDownload.Count} baixar ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)})";
                else
                    detail = $"{_plan.ToRemove.Count} mod(s) fora do pack para remover";

                SetDockProgress((_plan.UpToDateCount * 100.0) / Math.Max(1, _plan.TotalManagedCount), 0, $"Sincronização pendente: {detail}", $"{_plan.UpToDateCount}/{_plan.TotalManagedCount} OK");

                TxtTopBadge.Text = _plan.ToDownload.Count == 0 ? $"{_plan.ToRemove.Count} mod(s) extra(s) detectado(s)" : $"Atualização v{_manifest.version} disponível";
                TxtTopContext.Text = detail;
                BadgeSyncState.Background = BrushFromHex("#2E1420");
                BadgeSyncState.BorderBrush = BrushFromHex("#6B2440");
                TxtTopBadge.Foreground = BrushFromHex("#FF3B6B");

                BtnPrimaryAction.Content = _plan.ToDownload.Count == 0 ? "🧹  LIMPAR EXTRAS" : "⬇  ATUALIZAR";
                BtnPrimaryAction.Background = BrushFromHex("#FF3B6B");
                BtnPrimaryAction.Foreground = Brushes.White;
            }
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            BtnVerify.IsEnabled = !busy;
            BtnCheckUpdate.IsEnabled = !busy;
            if (!busy) BtnPrimaryAction.IsEnabled = true;
        }

        // ==================== HELPERS & UI EVENTS ====================
        private Border MakeSectionCard(string headerTitle, string accentHex)
        {
            var card = new Border { Background = BrushFromHex("#0F1521"), BorderBrush = BrushFromHex("#1E293B"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(18, 15, 18, 15), Margin = new Thickness(0, 0, 0, 14) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = headerTitle, FontFamily = FontMono, FontSize = 10.5, Foreground = BrushFromHex(accentHex), Margin = new Thickness(0, 0, 0, 11) });
            card.Child = sp;
            return card;
        }

        private Border MakeBadge(string text, string bgHex, Brush borderBrush, Brush fgBrush)
        {
            return new Border
            {
                Background = BrushFromHex(bgHex), BorderBrush = borderBrush, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock { Text = text, FontFamily = FontMono, FontSize = 10.5, Foreground = fgBrush }
            };
        }

        private void DragWindow(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnClose_Click(object sender, RoutedEventArgs e) { _cts?.Cancel(); Close(); }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageHome == null) return;
            PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageWiki.Visibility = NavWiki.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageShaders.Visibility = NavShaders.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageNews.Visibility = NavNews.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageMods.Visibility = NavMods.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (NavSettings.IsChecked == true) RefreshDiagnosticsUi();

            // Smooth 170ms fade + gentle vertical slide transition
            var fade = new DoubleAnimation(0.35, 1, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            var slide = new DoubleAnimation(7, 0, TimeSpan.FromMilliseconds(170)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            ContentHost.BeginAnimation(OpacityProperty, fade);
            ContentSlideTransform.BeginAnimation(TranslateTransform.YProperty, slide);
        }

        private void BtnGoNews_Click(object sender, RoutedEventArgs e) => NavNews.IsChecked = true;
        private void BtnGoWiki_Click(object sender, RoutedEventArgs e) => NavWiki.IsChecked = true;

        private void BtnGoRoadmaps_Click(object sender, RoutedEventArgs e)
        {
            NavWiki.IsChecked = true;
            TabWikiRoadmaps.IsChecked = true;
        }

        private void OpenModInWiki(string wikiId)
        {
            if (string.IsNullOrEmpty(wikiId) || !_wikiById.TryGetValue(wikiId, out var entry))
            {
                NavWiki.IsChecked = true;
                return;
            }
            TabWikiMods.IsChecked = true;
            _selectedWikiCategory = "all";
            TxtWikiSearch.Text = "";
            if (entry.is_library) ChkShowLibraries.IsChecked = true;
            BuildWikiCategoryPills();
            RefreshWikiList(selectId: entry.id);
            NavWiki.IsChecked = true;
        }

        private void BtnModOpenWiki_Click(object sender, RoutedEventArgs e) => OpenModInWiki((sender as Button)?.Tag as string);
        private void TxtWikiSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtWikiSearchHint.Visibility = string.IsNullOrEmpty(TxtWikiSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            RefreshWikiList();
        }
        private void WikiFilter_Changed(object sender, RoutedEventArgs e) => RefreshWikiList();
        private void TxtModSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyModSearchFilter();

        private void BtnCopyIp_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TxtServerIp.Text); } catch { }
            ShowToast($"✓ IP '{TxtServerIp.Text}' copiado!");
        }

        private void BtnCopyPix_Click(object sender, RoutedEventArgs e)
        {
            string pix = _manifest?.community?.funding_pix;
            if (!string.IsNullOrWhiteSpace(pix))
            {
                try { Clipboard.SetText(pix); } catch { }
                ShowToast($"✓ Chave Pix '{pix}' copiada!", "#00E5B8");
            }
        }

        private void BtnOpenGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("https://github.com/yoranreis/chaos-server") { UseShellExecute = true }); } catch { }
        }

        private async void BtnVerify_Click(object sender, RoutedEventArgs e)
        {
            AppendLog("INFO", "Iniciando verificação profunda SHA-256...");
            await CheckForUpdatesAsync(deepVerify: true);
            if (_plan != null && !_plan.IsUpToDate)
            {
                bool repair = await ShowModalAsync(
                    "Arquivos pendentes encontrados",
                    $"A verificação SHA-256 encontrou {_plan.ToDownload.Count} mod(s) faltando ou desatualizado(s) e {_plan.ToRemove.Count} obsoleto(s).\n\nDeseja reparar automaticamente agora?",
                    "Reparar agora", "Depois");
                if (repair) await ExecuteSyncAsync();
            }
            else if (_plan != null)
            {
                ShowToast("✓ Todos os 309 mods validados via SHA-256!");
            }
        }

        private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(deepVerify: false);

        private async void BtnPrimaryAction_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) { _cts?.Cancel(); return; }
            if (_manifest == null || _plan == null) { await CheckForUpdatesAsync(deepVerify: false); return; }
            if (_plan.IsUpToDate) await LaunchMinecraftAsync();
            else await ExecuteSyncAsync();
        }

        private async Task LaunchMinecraftAsync()
        {
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            if (!string.IsNullOrEmpty(tl) && File.Exists(tl))
            {
                // Auto-ensure Chaos Server is in Multiplayer list before launching!
                string ip = _manifest?.server_ip ?? "chaos.jogar.io";
                MinecraftNbtHelper.EnsureServerInList(_modsPath, "Chaos Server", ip, out _);

                AppendLog("OK", "Abrindo TLauncher...");
                ShowToast("▶ Abrindo TLauncher — bom jogo!");
                try
                {
                    Process.Start(new ProcessStartInfo(tl) { UseShellExecute = true });
                    await Task.Delay(700);
                    WindowState = WindowState.Minimized;
                }
                catch (Exception ex)
                {
                    await ShowModalAsync("Erro ao abrir TLauncher", ex.Message, "Fechar", null, "#FF3B6B");
                }
            }
            else
            {
                await ShowModalAsync(
                    "Modpack 100% pronto!",
                    "Não encontramos o TLauncher.exe automaticamente no seu PC.\n\nAbra seu launcher manualmente (ou selecione o .exe na aba Configurações) e entre no servidor:\n\nchaos.jogar.io",
                    "Entendi");
            }
        }

        private async void BtnBrowseMods_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Selecione a pasta 'mods' do perfil modpackdusguri (NeoForge 1.21.1)";
                if (Directory.Exists(_modsPath)) dlg.SelectedPath = _modsPath;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    _modsPath = dlg.SelectedPath;
                    _config.ModsPath = _modsPath;
                    UpdaterEngine.SaveConfig(_config);
                    TxtSettingsModsPath.Text = _modsPath;
                    AppendLog("INFO", "Pasta mods alterada.");
                    ShowToast("✓ Pasta mods atualizada!");
                    await CheckForUpdatesAsync(deepVerify: false);
                }
            }
        }

        private void BtnOpenModsFolder_Click(object sender, RoutedEventArgs e)
        {
            try { Directory.CreateDirectory(_modsPath); Process.Start(new ProcessStartInfo("explorer.exe", _modsPath) { UseShellExecute = true }); } catch { }
        }

        private void BtnBrowseTLauncher_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Selecione o executável do TLauncher ou outro Launcher", Filter = "Executáveis (*.exe)|*.exe" };
            if (dlg.ShowDialog() == true)
            {
                _config.TLauncherPath = dlg.FileName;
                UpdaterEngine.SaveConfig(_config);
                TxtSettingsTLauncher.Text = dlg.FileName;
                ShowToast("✓ Executável do Launcher salvo!");
            }
        }

        private void SliderThreads_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtThreadCount == null) return;
            int v = (int)e.NewValue;
            TxtThreadCount.Text = v == 1 ? "1 thread" : $"{v} threads";
            if (_config != null) { _config.MaxParallelDownloads = v; UpdaterEngine.SaveConfig(_config); }
        }

        private async void ChkStrictSync_Changed(object sender, RoutedEventArgs e)
        {
            if (_config == null || !IsLoaded) return;
            _config.StrictModSync = ChkStrictSync.IsChecked == true;
            UpdaterEngine.SaveConfig(_config);
            ShowToast(_config.StrictModSync ? "✓ Sincronização Estrita ativada!" : "ℹ Sincronização Estrita desativada.", _config.StrictModSync ? "#00E5B8" : "#94A3B8");
            await CheckForUpdatesAsync(deepVerify: false);
        }

        private static Brush BrushFromHex(string hex)
        {
            try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex); }
            catch { return Brushes.White; }
        }
    }
}
