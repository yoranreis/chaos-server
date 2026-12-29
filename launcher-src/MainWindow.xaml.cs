using System;
using System.Collections.Generic;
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
        private List<ModRowItem> _allModRows = new List<ModRowItem>();
        private bool _isBusy;
        private CancellationTokenSource _cts;
        private DispatcherTimer _pingTimer;

        public MainWindow()
        {
            InitializeComponent();
            _config = UpdaterEngine.LoadConfig();
            _modsPath = UpdaterEngine.DetectModsFolder(_config.ModsPath);
            if (_config.MaxParallelDownloads >= 1 && _config.MaxParallelDownloads <= 8)
                SliderThreads.Value = _config.MaxParallelDownloads;

            TxtSettingsModsPath.Text = _modsPath;
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            TxtSettingsTLauncher.Text = string.IsNullOrEmpty(tl) ? "Não detectado (clique em Selecionar .exe)" : tl;

            Loaded += MainWindow_Loaded;
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            AppendLog("INFO", "Chaos Launcher v" + UpdaterEngine.LAUNCHER_VERSION + " iniciado.");
            AppendLog("INFO", "Pasta mods: " + _modsPath);

            await CheckForUpdatesAsync(deepVerify: false);

            _pingTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            _pingTimer.Tick += async (s, ev) => await RefreshServerPingAsync();
            _pingTimer.Start();
            await RefreshServerPingAsync();
        }

        private void AppendLog(string tag, string message)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                string ts = DateTime.Now.ToString("HH:mm:ss");
                TxtLiveFeed.AppendText($"[{ts}] [{tag}] {message}{Environment.NewLine}");
                TxtLiveFeed.ScrollToEnd();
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

        private async Task RefreshServerPingAsync()
        {
            string host = _manifest?.server_ping_host ?? "enx-cirion-36.enx.host";
            int port = _manifest?.server_ping_port > 0 ? _manifest.server_ping_port : 10171;

            var ping = await ServerPinger.PingAsync(host, port);
            if (ping.Online)
            {
                DotServerStatus.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00D4AA"));
                TxtServerStatus.Text = "SERVIDOR ONLINE";
                TxtServerPing.Text = $"{ping.LatencyMs} ms";
                TxtServerPlayers.Text = $"{ping.PlayersOnline} / {ping.PlayersMax} jogadores online";
            }
            else
            {
                DotServerStatus.Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF4D6D"));
                TxtServerStatus.Text = "OFFLINE";
                TxtServerPing.Text = "-- ms";
                TxtServerPlayers.Text = "Servidor desligado ou reiniciando";
            }
        }

        private async Task CheckForUpdatesAsync(bool deepVerify)
        {
            if (_isBusy) return;
            _isBusy = true;
            SetButtonsEnabled(false);
            TxtTopSyncPill.Text = deepVerify ? "Verificando integridade SHA-256..." : "Consultando GitHub...";
            TxtTopSyncPill.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#38BDF8"));
            SetDockProgress(0, 0, deepVerify ? "Verificando integridade de todos os mods..." : "Verificando atualizações no GitHub...", "");

            try
            {
                _manifest = await UpdaterEngine.FetchManifestAsync();
                PopulateManifestUI(_manifest);

                AppendLog("INFO", deepVerify
                    ? $"Iniciando verificação profunda (SHA-256) de {_manifest.mods.Count} mods..."
                    : $"Manifesto v{_manifest.version} ({_manifest.title}) carregado. Checando mods...");

                _plan = await UpdaterEngine.BuildPlanAsync(
                    _manifest,
                    _modsPath,
                    deepVerify,
                    (cur, total, fn) =>
                    {
                        double pct = (cur * 100.0) / Math.Max(1, total);
                        SetDockProgress(pct, pct, $"Verificando ({cur}/{total}): {fn}", $"{cur}/{total} mods");
                    }
                );

                RebuildModListUI();
                UpdateActionStateAfterPlan(deepVerify);
            }
            catch (Exception ex)
            {
                AppendLog("ERR", "Falha ao consultar GitHub: " + ex.Message);
                TxtTopSyncPill.Text = "Sem conexão com GitHub";
                TxtTopSyncPill.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF4D6D"));
                SetDockProgress(0, 0, "Não foi possível consultar atualizações. Você ainda pode jogar.", "Offline");
                SetPrimaryButton("▶  JOGAR", "#00D4AA", "#061411", enabled: true);
            }
            finally
            {
                _isBusy = false;
                SetButtonsEnabled(true);
            }
        }

        private void PopulateManifestUI(ModpackManifest m)
        {
            TxtHeroBadge.Text = $"ATUALIZAÇÃO v{m.version}";
            TxtHeroDate.Text = m.date;
            TxtHeroTitle.Text = m.title;
            TxtHeroSubtitle.Text = m.subtitle;
            TxtIpLabel.Text = m.server_ip;
            TxtPackVerFooter.Text = $"Pack v{m.version} • {m.mods.Count} mods";
            NavMods.Content = $"  Mods ({m.mods.Count})";
            TxtModCountMini.Text = $"{m.mods.Count} mods";
            TxtModsHeaderSub.Text = $"{m.mods.Count} mods sincronizados ({UpdaterEngine.FormatSize(m.mods.Sum(x => x.size))} total)";

            ListHighlights.ItemsSource = m.highlights;
            ListPatches.ItemsSource = m.patches;
            ListCategories.ItemsSource = m.featured_categories;
        }

        private void RebuildModListUI()
        {
            if (_manifest == null || _plan == null) return;
            var missingSet = new HashSet<string>(_plan.ToDownload.Select(x => x.filename), StringComparer.OrdinalIgnoreCase);

            _allModRows = _manifest.mods.Select(m =>
            {
                bool pending = missingSet.Contains(m.filename);
                return new ModRowItem
                {
                    Filename = m.filename,
                    DisplayName = UpdaterEngine.BeautifyModName(m.filename),
                    SizeText = UpdaterEngine.FormatSize(m.size),
                    StatusText = pending ? "PENDENTE" : "OK",
                    StatusColor = pending ? "#FFB84D" : "#00D4AA",
                    SourceLabel = m.source
                };
            }).ToList();

            ApplyModSearchFilter();
        }

        private void ApplyModSearchFilter()
        {
            string q = (TxtModSearch.Text ?? "").Trim();
            TxtModSearchPlaceholder.Visibility = string.IsNullOrEmpty(q) ? Visibility.Visible : Visibility.Collapsed;

            if (string.IsNullOrEmpty(q))
            {
                ListAllMods.ItemsSource = _allModRows;
            }
            else
            {
                ListAllMods.ItemsSource = _allModRows
                    .Where(r => r.DisplayName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                                r.Filename.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    .ToList();
            }
        }

        private void UpdateActionStateAfterPlan(bool wasDeepVerify)
        {
            int dl = _plan.ToDownload.Count;
            int rm = _plan.ToRemove.Count;
            string dlSize = UpdaterEngine.FormatSize(_plan.TotalDownloadBytes);

            if (dl == 0 && rm == 0)
            {
                TxtTopSyncPill.Text = $"✓ Atualizado (v{_manifest.version})";
                TxtTopSyncPill.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#00D4AA"));
                SetDockProgress(100, 100, "Todos os arquivos verificados e prontos para jogar!", $"{_plan.UpToDateCount}/{_plan.TotalManagedCount} mods OK");
                SetPrimaryButton("▶  JOGAR", "#00D4AA", "#061411", enabled: true);
                AppendLog("OK", wasDeepVerify
                    ? $"Verificação completa: todos os {_plan.UpToDateCount} mods passaram no SHA-256!"
                    : $"Modpack 100% em dia ({_plan.UpToDateCount}/{_plan.TotalManagedCount} mods).");
            }
            else if (_plan.IsFullInstall)
            {
                TxtTopSyncPill.Text = $"Instalação Completa ({dl} mods • {dlSize})";
                TxtTopSyncPill.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FF5C85"));
                SetDockProgress(0, 0, $"Pronto para instalar o modpack completo ({dl} mods • {dlSize}).", $"{dl} mods pendentes");
                SetPrimaryButton($"⬇  INSTALAR ({dlSize})", "#FF3366", "#FFFFFF", enabled: true);
                AppendLog("INFO", $"Modo Instalação Completa detectado: {dl} mods ({dlSize}) para baixar.");
            }
            else
            {
                TxtTopSyncPill.Text = $"Atualização disponível ({dl} baixar • {rm} remover)";
                TxtTopSyncPill.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFB84D"));
                SetDockProgress(0, 0, $"Encontrados {dl} mod(s) para baixar ({dlSize}) e {rm} antigo(s) para remover.", "Pronto para atualizar");
                SetPrimaryButton($"⬇  ATUALIZAR ({dlSize})", "#FF3366", "#FFFFFF", enabled: true);
                AppendLog("INFO", $"Pendente: {dl} mod(s) para baixar ({dlSize}), {rm} mod(s) obsoletos para remover.");
            }
        }

        private void SetPrimaryButton(string text, string bgHex, string fgHex, bool enabled)
        {
            BtnPrimaryAction.Content = text;
            BtnPrimaryAction.Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(bgHex));
            BtnPrimaryAction.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString(fgHex));
            BtnPrimaryAction.IsEnabled = enabled;
        }

        private void SetButtonsEnabled(bool enabled)
        {
            BtnVerify.IsEnabled = enabled;
            BtnCheckUpdates.IsEnabled = enabled;
            if (!enabled) BtnPrimaryAction.IsEnabled = false;
        }

        private async void BtnPrimaryAction_Click(object sender, RoutedEventArgs e)
        {
            // Se estiver baixando, o botão funciona como CANCELAR
            if (_isBusy && _cts != null)
            {
                _cts.Cancel();
                AppendLog("INFO", "Cancelando download...");
                return;
            }

            // Se houver updates / arquivos faltando -> BAIXAR / INSTALAR
            if (_plan != null && (_plan.ToDownload.Count > 0 || _plan.ToRemove.Count > 0))
            {
                await RunSyncAsync();
                return;
            }

            // Tudo atualizado -> JOGAR (Abrir TLauncher)
            LaunchGame();
        }

        private async Task RunSyncAsync()
        {
            _isBusy = true;
            _cts = new CancellationTokenSource();
            BtnVerify.IsEnabled = false;
            BtnCheckUpdates.IsEnabled = false;
            SetPrimaryButton("✕  CANCELAR", "#334155", "#FFFFFF", enabled: true);

            try
            {
                AppendLog("INFO", $"Iniciando sincronização ({_config.MaxParallelDownloads} conexões paralelas)...");
                await UpdaterEngine.ExecuteSyncAsync(
                    _plan,
                    _modsPath,
                    _config.MaxParallelDownloads,
                    AppendLog,
                    SetDockProgress,
                    _cts.Token
                );

                _config.ModsPath = _modsPath;
                _config.InstalledVersion = _manifest?.version ?? "";
                UpdaterEngine.SaveConfig(_config);

                _isBusy = false;
                await CheckForUpdatesAsync(deepVerify: false);
            }
            catch (OperationCanceledException)
            {
                AppendLog("INFO", "Sincronização cancelada pelo usuário.");
                SetDockProgress(0, 0, "Atualização cancelada.", "");
            }
            catch (Exception ex)
            {
                AppendLog("ERR", ex.Message);
                MessageBox.Show("Ocorreu um erro durante a sincronização:\n\n" + ex.Message,
                    "Chaos Launcher", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _cts?.Dispose();
                _cts = null;
                _isBusy = false;
                BtnVerify.IsEnabled = true;
                BtnCheckUpdates.IsEnabled = true;
                if (_plan != null && _manifest != null)
                    UpdateActionStateAfterPlan(false);
            }
        }

        private void LaunchGame()
        {
            string tl = UpdaterEngine.DetectTLauncher(_config.TLauncherPath);
            if (!string.IsNullOrEmpty(tl) && File.Exists(tl))
            {
                AppendLog("OK", "Abrindo TLauncher...");
                Process.Start(new ProcessStartInfo(tl) { UseShellExecute = true });
                WindowState = WindowState.Minimized;
                return;
            }

            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Selecione o executável do seu TLauncher (ou outro launcher de Minecraft)",
                Filter = "Executáveis (*.exe;*.lnk)|*.exe;*.lnk|Todos (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                _config.TLauncherPath = dlg.FileName;
                UpdaterEngine.SaveConfig(_config);
                TxtSettingsTLauncher.Text = dlg.FileName;
                Process.Start(new ProcessStartInfo(dlg.FileName) { UseShellExecute = true });
                WindowState = WindowState.Minimized;
            }
        }

        private async void BtnVerify_Click(object sender, RoutedEventArgs e)
        {
            NavHome.IsChecked = true;
            await CheckForUpdatesAsync(deepVerify: true);
        }

        private async void BtnCheckUpdates_Click(object sender, RoutedEventArgs e)
        {
            await CheckForUpdatesAsync(deepVerify: false);
            await RefreshServerPingAsync();
        }

        private void Nav_Checked(object sender, RoutedEventArgs e)
        {
            if (ViewHome == null) return;
            ViewHome.Visibility     = NavHome.IsChecked == true     ? Visibility.Visible : Visibility.Collapsed;
            ViewNews.Visibility     = NavNews.IsChecked == true     ? Visibility.Visible : Visibility.Collapsed;
            ViewMods.Visibility     = NavMods.IsChecked == true     ? Visibility.Visible : Visibility.Collapsed;
            ViewSettings.Visibility = NavSettings.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        }

        private void BtnGoNews_Click(object sender, RoutedEventArgs e) => NavNews.IsChecked = true;

        private void TxtModSearch_TextChanged(object sender, TextChangedEventArgs e) => ApplyModSearchFilter();

        private async void BtnCopyIp_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(TxtIpLabel.Text);
                BtnCopyIp.Content = "OK!";
                await Task.Delay(1100);
                BtnCopyIp.Content = "Copiar";
            }
            catch { }
        }

        private async void BtnBrowseMods_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "Selecione a pasta 'mods' do seu Modpack no TLauncher";
                if (Directory.Exists(_modsPath)) dlg.SelectedPath = _modsPath;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    string chosen = dlg.SelectedPath;
                    string subMods = Path.Combine(chosen, "mods");
                    if (Directory.Exists(subMods) && !Path.GetFileName(chosen).Equals("mods", StringComparison.OrdinalIgnoreCase))
                        chosen = subMods;

                    _modsPath = chosen;
                    _config.ModsPath = chosen;
                    UpdaterEngine.SaveConfig(_config);
                    TxtSettingsModsPath.Text = chosen;
                    AppendLog("INFO", "Pasta mods alterada: " + chosen);
                    await CheckForUpdatesAsync(deepVerify: false);
                }
            }
        }

        private void BtnOpenMods_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_modsPath);
                Process.Start(new ProcessStartInfo(_modsPath) { UseShellExecute = true });
            }
            catch { }
        }

        private void BtnBrowseTLauncher_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Selecione o executável do TLauncher",
                Filter = "Executáveis (*.exe;*.lnk)|*.exe;*.lnk|Todos (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                _config.TLauncherPath = dlg.FileName;
                UpdaterEngine.SaveConfig(_config);
                TxtSettingsTLauncher.Text = dlg.FileName;
            }
        }

        private void SliderThreads_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtThreadsVal == null || _config == null) return;
            int val = (int)Math.Round(e.NewValue);
            TxtThreadsVal.Text = val == 1 ? "1 conexão" : $"{val} conexões";
            _config.MaxParallelDownloads = val;
            UpdaterEngine.SaveConfig(_config);
        }

        private void BtnOpenGitHub_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo("https://github.com/yoranreis/chaos-server") { UseShellExecute = true }); }
            catch { }
        }

        private void TopBar_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.LeftButton == MouseButtonState.Pressed) DragMove();
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

        private void BtnClose_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy)
            {
                var r = MessageBox.Show("Um download está em andamento. Deseja cancelar e fechar?",
                    "Chaos Launcher", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (r != MessageBoxResult.Yes) return;
                _cts?.Cancel();
            }
            Close();
        }
    }
}
