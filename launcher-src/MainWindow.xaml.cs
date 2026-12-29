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

        private string _selectedWikiCategory = "all";
        private List<ModRowItem> _allModRows = new List<ModRowItem>();
        private ObservableCollection<ActivityLogItem> _activityFeed = new ObservableCollection<ActivityLogItem>();

        private bool _isBusy;
        private CancellationTokenSource _cts;
        private DispatcherTimer _pingTimer;

        private FontFamily FontDisplay => (FontFamily)Application.Current.Resources["FontDisplay"];
        private FontFamily FontBody => (FontFamily)Application.Current.Resources["FontBody"];
        private FontFamily FontMono => (FontFamily)Application.Current.Resources["FontMono"];

        public MainWindow()
        {
            InitializeComponent();
            ListLiveFeed.ItemsSource = _activityFeed;

            _config = UpdaterEngine.LoadConfig();
            _modsPath = UpdaterEngine.DetectModsFolder(_config.ModsPath);
            if (_config.MaxParallelDownloads >= 1 && _config.MaxParallelDownloads <= 8)
                SliderThreads.Value = _config.MaxParallelDownloads;

            TxtSettingsModsPath.Text = _modsPath;
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            TxtSettingsTLauncher.Text = string.IsNullOrEmpty(tl) ? "Não detectado (clique em Selecionar .exe)" : tl;

            // Load embedded/cached Wiki instantly (<20ms)
            ApplyWikiDocument(UpdaterEngine.LoadBundledOrCachedWiki());

            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            AppendLog("INFO", "Chaos Launcher v" + UpdaterEngine.LAUNCHER_VERSION + " pronto.");
            AppendLog("INFO", "Wiki carregada: " + (_wiki?.playable_guides ?? 0) + " guias em PT-BR.");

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

        // ==================== COLOR-CODED LIVE FEED ====================
        private void AppendLog(string tag, string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                Brush bg, fg;
                switch (tag.ToUpperInvariant())
                {
                    case "OK":
                        bg = BrushFromHex("#102E29"); fg = BrushFromHex("#00E5B8"); break;
                    case "DL":
                        bg = BrushFromHex("#10283B"); fg = BrushFromHex("#38BDF8"); break;
                    case "DEL":
                        bg = BrushFromHex("#331422"); fg = BrushFromHex("#FF3B6B"); break;
                    case "ERR":
                        bg = BrushFromHex("#3B1219"); fg = BrushFromHex("#F87171"); break;
                    default:
                        bg = BrushFromHex("#1A2333"); fg = BrushFromHex("#94A3B8"); break;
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

        // ==================== LIVE SERVER PING ====================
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
                }
                else
                {
                    DotServerStatus.Fill = BrushFromHex("#FF3B6B");
                    TxtServerState.Text = "OFFLINE";
                    TxtServerState.Foreground = BrushFromHex("#FF3B6B");
                    TxtServerPing.Text = "-- ms";
                    TxtServerPing.Foreground = BrushFromHex("#64748B");
                    TxtServerPlayers.Text = "Servidor desligado ou reiniciando";
                    TxtServerPlayers.Foreground = BrushFromHex("#94A3B8");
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

        // ==================== WIKI SYSTEM ====================
        private void ApplyWikiDocument(WikiDocument doc, string preserveSelectionId = null)
        {
            if (doc == null) return;
            _wiki = doc;
            _wikiCatMap.Clear();
            _wikiByJar.Clear();
            _wikiById.Clear();

            if (_wiki.categories != null)
            {
                foreach (var c in _wiki.categories)
                    _wikiCatMap[c.id] = c;
            }
            if (_wiki.entries != null)
            {
                foreach (var e in _wiki.entries)
                {
                    if (!string.IsNullOrEmpty(e.jar)) _wikiByJar[e.jar] = e;
                    if (!string.IsNullOrEmpty(e.id)) _wikiById[e.id] = e;
                }
            }

            int playable = _wiki.entries?.Count(x => !x.is_library) ?? 0;
            TxtNavWikiCount.Text = playable.ToString();
            TxtWikiBadge.Text = $"PT-BR • {playable} guias ({_wiki.entries?.Count ?? 0} mods)";

            BuildWikiCategoryPills();
            RefreshWikiList(preserveSelectionId);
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
                    Margin = new Thickness(0, 0, 7, 6),
                    Background = active ? BrushFromHex("#142830") : BrushFromHex("#101622"),
                    BorderBrush = active ? accent : BrushFromHex("#1F2C40"),
                    BorderThickness = new Thickness(1)
                };

                var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                sp.Children.Add(new System.Windows.Shapes.Ellipse
                {
                    Width = 7, Height = 7, Fill = accent, Margin = new Thickness(0, 0, 7, 0),
                    VerticalAlignment = VerticalAlignment.Center
                });
                sp.Children.Add(new TextBlock
                {
                    Text = cat.name,
                    FontFamily = FontBody,
                    FontSize = 11.5,
                    FontWeight = active ? FontWeights.SemiBold : FontWeights.Medium,
                    Foreground = active ? Brushes.White : BrushFromHex("#94A3B8")
                });

                btn.Content = sp;
                btn.Template = CreatePillButtonTemplate(8, new Thickness(11, 5, 11, 5));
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
            string q = (TxtWikiSearch?.Text ?? "").Trim();
            bool showLibs = ChkShowLibraries?.IsChecked == true || !string.IsNullOrEmpty(q) || _selectedWikiCategory == "biblioteca";

            IEnumerable<WikiEntry> seq = _wiki.entries;
            if (!showLibs)
                seq = seq.Where(e => !e.is_library);
            if (!string.IsNullOrEmpty(_selectedWikiCategory) && _selectedWikiCategory != "all")
                seq = seq.Where(e => string.Equals(e.category, _selectedWikiCategory, StringComparison.OrdinalIgnoreCase));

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
                return new WikiListItem
                {
                    Entry = e,
                    CategoryName = cat?.name ?? "Mod",
                    CategoryBrush = BrushFromHex(cat?.color ?? "#00E5B8")
                };
            }).ToList();

            ListWikiMods.ItemsSource = items;
            TxtWikiListCount.Text = items.Count == 1 ? "1 mod encontrado" : $"Exibindo {items.Count} mods";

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
                    Text = "Nenhum mod encontrado para essa busca. Tente outro termo ou clique em 'Todos'.",
                    FontSize = 13.5, Foreground = BrushFromHex("#94A3B8"), Margin = new Thickness(0, 20, 0, 0)
                });
            }
        }

        private void ListWikiMods_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = ListWikiMods.SelectedItem as WikiListItem;
            if (item?.Entry != null)
                RenderWikiArticle(item.Entry);
        }

        private void RenderWikiArticle(WikiEntry entry)
        {
            PanelWikiArticle.Children.Clear();
            ScrollWikiReader.ScrollToTop();

            _wikiCatMap.TryGetValue(entry.category ?? "", out var cat);
            string catHex = cat?.color ?? "#00E5B8";
            var catBrush = BrushFromHex(catHex);
            bool installed = !string.IsNullOrEmpty(entry.jar) && _installedJars.Contains(entry.jar);

            // 1. HERO HEADER CARD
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

            // Badges + Copy JEI Row
            var topGrid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            var badges = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            badges.Children.Add(MakeBadge(cat?.name ?? "Mod", "#162032", catBrush, catBrush));
            if (!string.IsNullOrEmpty(entry.difficulty))
                badges.Children.Add(MakeBadge("Nível: " + entry.difficulty, "#161E2C", BrushFromHex("#293750"), BrushFromHex("#CBD5E1")));
            if (entry.featured)
                badges.Children.Add(MakeBadge("★ Destaque", "#2B1E0D", BrushFromHex("#6B4716"), BrushFromHex("#FBBF24")));
            badges.Children.Add(installed
                ? MakeBadge("✓ Instalado", "#0D2824", BrushFromHex("#19574D"), BrushFromHex("#00E5B8"))
                : MakeBadge("○ Pendente", "#2B1E0D", BrushFromHex("#6B4716"), BrushFromHex("#F59E0B")));
            topGrid.Children.Add(badges);

            if (!string.IsNullOrWhiteSpace(entry.jei))
            {
                string jeiTag = entry.jei;
                var btnJei = new Button
                {
                    Content = "Copiar JEI: " + jeiTag,
                    Style = (Style)Resources["MiniPillBtn"],
                    FontFamily = FontMono,
                    FontSize = 11,
                    Foreground = BrushFromHex("#00E5B8"),
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = "Copia a tag para você colar direto na busca do JEI dentro do Minecraft!"
                };
                btnJei.Click += async (s, ev) =>
                {
                    try { Clipboard.SetText(jeiTag); } catch { }
                    btnJei.Content = "✓ Copiado!";
                    await Task.Delay(1400);
                    btnJei.Content = "Copiar JEI: " + jeiTag;
                };
                topGrid.Children.Add(btnJei);
            }
            headerStack.Children.Add(topGrid);

            // Title + Lead summary
            headerStack.Children.Add(new TextBlock
            {
                Text = entry.name,
                FontFamily = FontDisplay,
                FontSize = 25,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            headerStack.Children.Add(new TextBlock
            {
                Text = entry.summary ?? entry.tagline ?? "",
                FontFamily = FontBody,
                FontSize = 13.5,
                LineHeight = 22,
                Foreground = BrushFromHex("#CBD5E1"),
                TextWrapping = TextWrapping.Wrap
            });

            headerCard.Child = headerStack;
            PanelWikiArticle.Children.Add(headerCard);

            // 2. COMO COMEÇAR (Step-by-step)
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
                        Background = BrushFromHex("#10302C"),
                        BorderBrush = BrushFromHex("#1E6359"),
                        BorderThickness = new Thickness(1),
                        VerticalAlignment = VerticalAlignment.Top,
                        HorizontalAlignment = HorizontalAlignment.Left,
                        Margin = new Thickness(0, 1, 0, 0)
                    };
                    circle.Child = new TextBlock
                    {
                        Text = (i + 1).ToString(),
                        FontFamily = FontMono,
                        FontSize = 11,
                        FontWeight = FontWeights.Medium,
                        Foreground = BrushFromHex("#00E5B8"),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    Grid.SetColumn(circle, 0);
                    row.Children.Add(circle);

                    var txt = new TextBlock
                    {
                        Text = entry.getting_started[i],
                        FontSize = 13,
                        LineHeight = 21,
                        Foreground = BrushFromHex("#E2E8F0"),
                        TextWrapping = TextWrapping.Wrap
                    };
                    Grid.SetColumn(txt, 1);
                    row.Children.Add(txt);
                    stack.Children.Add(row);
                }
                PanelWikiArticle.Children.Add(startCard);
            }

            // 3. PRIMEIROS CRAFTS & ITENS ESSENCIAIS
            if (entry.first_crafts != null && entry.first_crafts.Count > 0)
            {
                var craftCard = MakeSectionCard("PRIMEIROS CRAFTS & ITENS-CHAVE", "#38BDF8");
                var stack = (StackPanel)craftCard.Child;

                foreach (var c in entry.first_crafts)
                {
                    var itemBox = new Border
                    {
                        Background = BrushFromHex("#0C121C"),
                        BorderBrush = BrushFromHex("#1E2C42"),
                        BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(13, 10, 13, 10),
                        Margin = new Thickness(0, 0, 0, 8)
                    };
                    var boxStack = new StackPanel();
                    var titleRow = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                    titleRow.Children.Add(new TextBlock
                    {
                        Text = c.item,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = Brushes.White,
                        VerticalAlignment = VerticalAlignment.Center
                    });

                    if (!string.IsNullOrWhiteSpace(c.jei))
                    {
                        string term = c.jei;
                        var btnTerm = new Button
                        {
                            Content = "JEI: " + term,
                            Style = (Style)Resources["MiniPillBtn"],
                            FontFamily = FontMono,
                            FontSize = 10.5,
                            Foreground = BrushFromHex("#38BDF8"),
                            Padding = new Thickness(8, 2, 8, 2),
                            HorizontalAlignment = HorizontalAlignment.Right,
                            ToolTip = "Clique para copiar o termo de busca do JEI"
                        };
                        btnTerm.Click += async (s, ev) =>
                        {
                            try { Clipboard.SetText(term); } catch { }
                            btnTerm.Content = "✓ Copiado";
                            await Task.Delay(1200);
                            btnTerm.Content = "JEI: " + term;
                        };
                        titleRow.Children.Add(btnTerm);
                    }
                    boxStack.Children.Add(titleRow);

                    boxStack.Children.Add(new TextBlock
                    {
                        Text = c.desc,
                        FontSize = 12.5,
                        LineHeight = 19,
                        Foreground = BrushFromHex("#94A3B8"),
                        TextWrapping = TextWrapping.Wrap
                    });

                    itemBox.Child = boxStack;
                    stack.Children.Add(itemBox);
                }
                PanelWikiArticle.Children.Add(craftCard);
            }

            // 4. PROGRESSÃO & COMO FICAR FORTE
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
                    sp.Children.Add(new TextBlock
                    {
                        Text = p, FontSize = 13, LineHeight = 20.5,
                        Foreground = BrushFromHex("#E2E8F0"), TextWrapping = TextWrapping.Wrap
                    });
                    stack.Children.Add(sp);
                }
                PanelWikiArticle.Children.Add(progCard);
            }

            // 5. DICAS & SEGREDOS DA GALERA (Amber Callout)
            if (entry.tips != null && entry.tips.Count > 0)
            {
                var tipOuter = new Border
                {
                    Background = BrushFromHex("#19150E"),
                    BorderBrush = BrushFromHex("#4A3614"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Margin = new Thickness(0, 0, 0, 14)
                };
                var tipGrid = new Grid();
                tipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(4) });
                tipGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var bar = new Border { Background = BrushFromHex("#F59E0B"), CornerRadius = new CornerRadius(12, 0, 0, 12) };
                Grid.SetColumn(bar, 0);
                tipGrid.Children.Add(bar);

                var tipStack = new StackPanel { Margin = new Thickness(16, 14, 16, 12) };
                tipStack.Children.Add(new TextBlock
                {
                    Text = "DICAS & SEGREDOS DA GALERA",
                    FontFamily = FontMono,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = BrushFromHex("#FBBF24"),
                    Margin = new Thickness(0, 0, 0, 9)
                });
                foreach (var t in entry.tips)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var b = new TextBlock { Text = "•", Foreground = BrushFromHex("#F59E0B"), FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 8, 0) };
                    DockPanel.SetDock(b, Dock.Left);
                    row.Children.Add(b);
                    row.Children.Add(new TextBlock
                    {
                        Text = t, FontSize = 12.5, LineHeight = 20,
                        Foreground = BrushFromHex("#FDE68A"), TextWrapping = TextWrapping.Wrap
                    });
                    tipStack.Children.Add(row);
                }
                Grid.SetColumn(tipStack, 1);
                tipGrid.Children.Add(tipStack);
                tipOuter.Child = tipGrid;
                PanelWikiArticle.Children.Add(tipOuter);
            }

            // 6. FOOTER JAR METADATA
            if (!string.IsNullOrEmpty(entry.jar))
            {
                PanelWikiArticle.Children.Add(new TextBlock
                {
                    Text = "Arquivo no modpack: " + entry.jar,
                    FontFamily = FontMono,
                    FontSize = 10.5,
                    Foreground = BrushFromHex("#475569"),
                    Margin = new Thickness(2, 2, 0, 6)
                });
            }
        }

        private Border MakeSectionCard(string headerTitle, string accentHex)
        {
            var card = new Border
            {
                Background = BrushFromHex("#0F1521"),
                BorderBrush = BrushFromHex("#1E293B"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(18, 15, 18, 15),
                Margin = new Thickness(0, 0, 0, 14)
            };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock
            {
                Text = headerTitle,
                FontFamily = FontMono,
                FontSize = 10.5,
                FontWeight = FontWeights.Medium,
                Foreground = BrushFromHex(accentHex),
                Margin = new Thickness(0, 0, 0, 11)
            });
            card.Child = sp;
            return card;
        }

        private Border MakeBadge(string text, string bgHex, Brush borderBrush, Brush fgBrush)
        {
            return new Border
            {
                Background = BrushFromHex(bgHex),
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Child = new TextBlock
                {
                    Text = text,
                    FontFamily = FontMono,
                    FontSize = 10.5,
                    FontWeight = FontWeights.Medium,
                    Foreground = fgBrush
                }
            };
        }

        private void TxtWikiSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            TxtWikiSearchHint.Visibility = string.IsNullOrEmpty(TxtWikiSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            RefreshWikiList();
        }

        private void WikiFilter_Changed(object sender, RoutedEventArgs e)
        {
            RefreshWikiList();
        }

        private void OpenModInWiki(string wikiId)
        {
            if (string.IsNullOrEmpty(wikiId) || !_wikiById.TryGetValue(wikiId, out var entry))
            {
                NavWiki.IsChecked = true;
                return;
            }
            _selectedWikiCategory = "all";
            TxtWikiSearch.Text = "";
            if (entry.is_library) ChkShowLibraries.IsChecked = true;
            BuildWikiCategoryPills();
            RefreshWikiList(selectId: entry.id);
            NavWiki.IsChecked = true;
        }

        private void BtnModOpenWiki_Click(object sender, RoutedEventArgs e)
        {
            var id = (sender as Button)?.Tag as string;
            OpenModInWiki(id);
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

                AppendLog("INFO", $"Manifesto v{_manifest.version} ({_manifest.title}) sincronizado.");

                _plan = await UpdaterEngine.BuildPlanAsync(
                    _manifest,
                    _modsPath,
                    deepVerify,
                    (checkedCount, total, fn) =>
                    {
                        double pct = (checkedCount * 100.0) / Math.Max(1, total);
                        SetDockProgress(pct, pct, $"Verificando {fn}...", $"{checkedCount}/{total} SHA-256");
                    },
                    _cts.Token
                );

                // Refresh installed set for Wiki badges + Mods list
                _installedJars.Clear();
                var pendingSet = new HashSet<string>(_plan.ToDownload.Select(x => x.filename), StringComparer.OrdinalIgnoreCase);
                foreach (var mod in _manifest.mods)
                    if (!pendingSet.Contains(mod.filename)) _installedJars.Add(mod.filename);

                PopulateModsList();
                if (ListWikiMods.SelectedItem is WikiListItem sel && sel.Entry != null)
                    RenderWikiArticle(sel.Entry);

                UpdateDockStateFromPlan();

                if (_plan.IsUpToDate)
                {
                    AppendLog("OK", $"Modpack 100% em dia ({_plan.TotalManagedCount}/{_plan.TotalManagedCount} mods).");
                }
                else
                {
                    AppendLog("INFO", $"Pendentes: {_plan.ToDownload.Count} baixar ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)}) | {_plan.ToRemove.Count} remover.");
                }
            }
            catch (OperationCanceledException)
            {
                AppendLog("INFO", "Operação cancelada pelo usuário.");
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
                AppendLog("DL", $"Iniciando sincronização ({_plan.ToDownload.Count} mods • {threads} threads)...");

                await UpdaterEngine.ExecuteSyncAsync(
                    _plan,
                    _modsPath,
                    threads,
                    (tag, msg) => AppendLog(tag, msg),
                    (overall, filePct, status, metrics) => SetDockProgress(overall, filePct, status, metrics),
                    _cts.Token
                );

                _plan = await UpdaterEngine.BuildPlanAsync(_manifest, _modsPath, false, null, CancellationToken.None);
                _installedJars.Clear();
                var pendingSet = new HashSet<string>(_plan.ToDownload.Select(x => x.filename), StringComparer.OrdinalIgnoreCase);
                foreach (var mod in _manifest.mods)
                    if (!pendingSet.Contains(mod.filename)) _installedJars.Add(mod.filename);

                PopulateModsList();
                UpdateDockStateFromPlan();
                AppendLog("OK", "Todos os 309 mods estão prontos para jogar!");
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
                MessageBox.Show("Erro durante a sincronização:\n\n" + ex.Message, "Chaos Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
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

            // Highlights (compact & clean, all 5 visible without ugly scrollbar)
            PanelHighlights.Children.Clear();
            foreach (var h in _manifest.highlights)
            {
                var row = new DockPanel { Margin = new Thickness(0, 0, 0, 9) };
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = 6, Height = 6, Fill = BrushFromHex("#00E5B8"),
                    VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 6, 10, 0)
                };
                DockPanel.SetDock(dot, Dock.Left);
                row.Children.Add(dot);
                row.Children.Add(new TextBlock
                {
                    Text = h, FontSize = 12.5, LineHeight = 19,
                    Foreground = BrushFromHex("#CBD5E1"), TextWrapping = TextWrapping.Wrap
                });
                PanelHighlights.Children.Add(row);
            }

            // Patch notes
            PanelPatches.Children.Clear();
            foreach (var p in _manifest.patches)
            {
                var card = new Border
                {
                    Background = BrushFromHex("#111722"),
                    BorderBrush = BrushFromHex("#1E293B"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(20, 16, 20, 16),
                    Margin = new Thickness(0, 0, 0, 14)
                };
                var sp = new StackPanel();
                var hdr = new Grid { Margin = new Thickness(0, 0, 0, 12) };
                hdr.Children.Add(new TextBlock
                {
                    Text = p.title, FontFamily = FontDisplay, FontSize = 16.5,
                    FontWeight = FontWeights.Bold, Foreground = Brushes.White
                });
                hdr.Children.Add(new TextBlock
                {
                    Text = p.date, FontFamily = FontMono, FontSize = 11,
                    Foreground = BrushFromHex("#00E5B8"), HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                });
                sp.Children.Add(hdr);

                foreach (var line in p.items)
                {
                    Brush fg = BrushFromHex("#CBD5E1");
                    string badgeTxt = "•";
                    Brush badgeBg = BrushFromHex("#1E293B");
                    Brush badgeFg = BrushFromHex("#94A3B8");
                    string cleanLine = line;

                    if (line.StartsWith("+ ")) { badgeTxt = "ADD"; badgeBg = BrushFromHex("#0F2D27"); badgeFg = BrushFromHex("#00E5B8"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("^ ")) { badgeTxt = "UPD"; badgeBg = BrushFromHex("#10273B"); badgeFg = BrushFromHex("#38BDF8"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("* ")) { badgeTxt = "FIX"; badgeBg = BrushFromHex("#2E230E"); badgeFg = BrushFromHex("#FBBF24"); cleanLine = line.Substring(2); }
                    else if (line.StartsWith("- ")) { badgeTxt = "REM"; badgeBg = BrushFromHex("#331422"); badgeFg = BrushFromHex("#FF3B6B"); cleanLine = line.Substring(2); }

                    var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                    var pill = new Border
                    {
                        Background = badgeBg, CornerRadius = new CornerRadius(5),
                        Padding = new Thickness(6, 2, 6, 2), HorizontalAlignment = HorizontalAlignment.Left,
                        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0),
                        Child = new TextBlock { Text = badgeTxt, FontFamily = FontMono, FontSize = 9.5, FontWeight = FontWeights.Medium, Foreground = badgeFg }
                    };
                    Grid.SetColumn(pill, 0);
                    row.Children.Add(pill);

                    var tb = new TextBlock { Text = cleanLine, FontSize = 12.5, LineHeight = 19, Foreground = fg, TextWrapping = TextWrapping.Wrap };
                    Grid.SetColumn(tb, 1);
                    row.Children.Add(tb);
                    sp.Children.Add(row);
                }
                card.Child = sp;
                PanelPatches.Children.Add(card);
            }

            // Featured categories on Mods page
            PanelFeaturedCats.Children.Clear();
            foreach (var cat in _manifest.featured_categories)
            {
                var card = new Border
                {
                    Background = BrushFromHex("#111722"),
                    BorderBrush = BrushFromHex("#1E293B"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(14, 11, 14, 11),
                    Margin = new Thickness(0, 0, 8, 8)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = cat.name, FontFamily = FontDisplay, FontSize = 13, FontWeight = FontWeights.Bold,
                    Foreground = BrushFromHex(cat.color ?? "#00E5B8"), Margin = new Thickness(0, 0, 0, 4)
                });
                sp.Children.Add(new TextBlock
                {
                    Text = cat.mods, FontSize = 11.5, LineHeight = 16.5,
                    Foreground = BrushFromHex("#94A3B8"), TextWrapping = TextWrapping.Wrap
                });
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
                string detail = $"{_plan.ToDownload.Count} baixar ({UpdaterEngine.FormatSize(_plan.TotalDownloadBytes)})";
                if (_plan.ToRemove.Count > 0) detail += $" • {_plan.ToRemove.Count} remover";
                SetDockProgress((_plan.UpToDateCount * 100.0) / Math.Max(1, _plan.TotalManagedCount), 0, $"Atualização disponível: {detail}", $"{_plan.UpToDateCount}/{_plan.TotalManagedCount} OK");

                TxtTopBadge.Text = $"Atualização v{_manifest.version} disponível";
                TxtTopContext.Text = detail;
                BadgeSyncState.Background = BrushFromHex("#2E1420");
                BadgeSyncState.BorderBrush = BrushFromHex("#6B2440");
                TxtTopBadge.Foreground = BrushFromHex("#FF3B6B");

                BtnPrimaryAction.Content = "⬇  ATUALIZAR";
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

        // ==================== EVENT HANDLERS ====================
        private void DragWindow(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            _cts?.Cancel();
            Close();
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (PageHome == null) return;
            PageHome.Visibility = NavHome.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageWiki.Visibility = NavWiki.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageNews.Visibility = NavNews.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageMods.Visibility = NavMods.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            PageSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnGoNews_Click(object sender, RoutedEventArgs e) => NavNews.IsChecked = true;
        private void BtnGoWiki_Click(object sender, RoutedEventArgs e) => NavWiki.IsChecked = true;

        private async void BtnCopyIp_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TxtServerIp.Text); } catch { }
            BtnCopyIp.Content = "Copiado!";
            await Task.Delay(1500);
            BtnCopyIp.Content = "Copiar";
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
                var ans = MessageBox.Show(
                    $"A verificação encontrou {_plan.ToDownload.Count} arquivo(s) faltando/corrompido(s) e {_plan.ToRemove.Count} obsoleto(s).\n\nDeseja reparar automaticamente agora?",
                    "Chaos Launcher — Verificação",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);
                if (ans == MessageBoxResult.Yes)
                    await ExecuteSyncAsync();
            }
        }

        private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
        {
            await CheckForUpdatesAsync(deepVerify: false);
        }

        private async void BtnPrimaryAction_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                _cts?.Cancel();
                return;
            }
            if (_manifest == null || _plan == null)
            {
                await CheckForUpdatesAsync(deepVerify: false);
                return;
            }
            if (_plan.IsUpToDate) LaunchMinecraft();
            else await ExecuteSyncAsync();
        }

        private void LaunchMinecraft()
        {
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            if (!string.IsNullOrEmpty(tl) && File.Exists(tl))
            {
                AppendLog("OK", "Abrindo TLauncher...");
                try
                {
                    Process.Start(new ProcessStartInfo(tl) { UseShellExecute = true });
                    WindowState = WindowState.Minimized;
                }
                catch (Exception ex)
                {
                    MessageBox.Show("Erro ao abrir o TLauncher:\n" + ex.Message, "Chaos Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            else
            {
                MessageBox.Show(
                    "Modpack 100% pronto para jogar!\n\nNão localizamos o TLauncher.exe automaticamente. Abra o TLauncher manualmente (ou selecione o .exe na aba Configurações) e conecte em:\n\nchaos.jogar.io",
                    "Chaos Server — Pronto!",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
        }

        private void TxtModSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyModSearchFilter();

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
                    AppendLog("INFO", "Pasta mods alterada para " + _modsPath);
                    await CheckForUpdatesAsync(deepVerify: false);
                }
            }
        }

        private void BtnOpenModsFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_modsPath);
                Process.Start(new ProcessStartInfo("explorer.exe", _modsPath) { UseShellExecute = true });
            }
            catch { }
        }

        private void BtnBrowseTLauncher_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Selecione o executável do TLauncher ou outro Launcher",
                Filter = "Executáveis (*.exe)|*.exe"
            };
            if (dlg.ShowDialog() == true)
            {
                _config.TLauncherPath = dlg.FileName;
                UpdaterEngine.SaveConfig(_config);
                TxtSettingsTLauncher.Text = dlg.FileName;
                AppendLog("INFO", "Launcher configurado: " + Path.GetFileName(dlg.FileName));
            }
        }

        private void SliderThreads_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtThreadCount == null) return;
            int v = (int)e.NewValue;
            TxtThreadCount.Text = v == 1 ? "1 thread" : $"{v} threads";
            if (_config != null)
            {
                _config.MaxParallelDownloads = v;
                UpdaterEngine.SaveConfig(_config);
            }
        }

        private static Brush BrushFromHex(string hex)
        {
            try { return (SolidColorBrush)new BrushConverter().ConvertFromString(hex); }
            catch { return Brushes.White; }
        }
    }
}
