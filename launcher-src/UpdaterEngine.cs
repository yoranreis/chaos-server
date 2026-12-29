using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace ChaosLauncher
{
    public class UpdaterEngine
    {
        public const string LAUNCHER_VERSION = "3.0.1";
        private const string API_MANIFEST_URL = "https://api.github.com/repos/yoranreis/chaos-server/contents/manifest.json";
        private const string RAW_MANIFEST_URL = "https://raw.githubusercontent.com/yoranreis/chaos-server/main/manifest.json";
        private const string API_WIKI_URL = "https://api.github.com/repos/yoranreis/chaos-server/contents/wiki.json";
        private const string RAW_WIKI_URL = "https://raw.githubusercontent.com/yoranreis/chaos-server/main/wiki.json";

        private static readonly HttpClient Http = CreateHttpClient(TimeSpan.FromSeconds(25));
        private static readonly HttpClient DownloadHttp = CreateHttpClient(TimeSpan.FromMinutes(10));
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };

        public static string AppDataDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ChaosServerLauncher"
        );

        private static string ConfigFile => Path.Combine(AppDataDir, "config.json");
        private static string WikiCacheFile => Path.Combine(AppDataDir, "wiki_cache.json");

        public static WikiDocument LoadBundledOrCachedWiki()
        {
            // 1. Try cached wiki (if downloaded from GitHub newer than bundled)
            try
            {
                if (File.Exists(WikiCacheFile))
                {
                    string cached = File.ReadAllText(WikiCacheFile, Encoding.UTF8);
                    var w = Json.Deserialize<WikiDocument>(cached);
                    if (w != null && w.entries != null && w.entries.Count > 0) return w;
                }
            }
            catch { }

            // 2. Fallback to embedded Assets/wiki.json inside the .exe (instant <20ms!)
            try
            {
                var uri = new Uri("pack://application:,,,/Assets/wiki.json", UriKind.Absolute);
                var sri = System.Windows.Application.GetResourceStream(uri);
                if (sri != null)
                {
                    using (var sr = new StreamReader(sri.Stream, Encoding.UTF8))
                    {
                        string raw = sr.ReadToEnd();
                        var w = Json.Deserialize<WikiDocument>(raw);
                        if (w != null && w.entries != null) return w;
                    }
                }
            }
            catch { }

            return new WikiDocument();
        }

        public static async Task<WikiDocument> FetchRemoteWikiAsync(CancellationToken ct)
        {
            try
            {
                string raw = null;
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, API_WIKI_URL))
                    {
                        req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.raw+json");
                        using (var resp = await Http.SendAsync(req, ct))
                        {
                            if (resp.IsSuccessStatusCode)
                                raw = await resp.Content.ReadAsStringAsync();
                        }
                    }
                }
                catch { }

                if (string.IsNullOrWhiteSpace(raw))
                {
                    string url = RAW_WIKI_URL + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    using (var resp = await Http.GetAsync(url, ct))
                    {
                        if (resp.IsSuccessStatusCode)
                            raw = await resp.Content.ReadAsStringAsync();
                    }
                }

                if (!string.IsNullOrWhiteSpace(raw))
                {
                    var doc = Json.Deserialize<WikiDocument>(raw);
                    if (doc != null && doc.entries != null && doc.entries.Count > 0)
                    {
                        try
                        {
                            Directory.CreateDirectory(AppDataDir);
                            File.WriteAllText(WikiCacheFile, raw, Encoding.UTF8);
                        }
                        catch { }
                        return doc;
                    }
                }
            }
            catch { }
            return null;
        }

        private static HttpClient CreateHttpClient(TimeSpan timeout)
        {
            var client = new HttpClient { Timeout = timeout };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ChaosLauncher/" + LAUNCHER_VERSION);
            return client;
        }

        public static LauncherConfig LoadConfig()
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                if (File.Exists(ConfigFile))
                {
                    string raw = File.ReadAllText(ConfigFile, Encoding.UTF8);
                    var cfg = Json.Deserialize<LauncherConfig>(raw);
                    if (cfg != null)
                    {
                        if (cfg.MaxParallelDownloads < 1 || cfg.MaxParallelDownloads > 10)
                            cfg.MaxParallelDownloads = 5;
                        return cfg;
                    }
                }
            }
            catch { }
            return new LauncherConfig();
        }

        public static void SaveConfig(LauncherConfig cfg)
        {
            try
            {
                Directory.CreateDirectory(AppDataDir);
                File.WriteAllText(ConfigFile, Json.Serialize(cfg), Encoding.UTF8);
            }
            catch { }
        }

        public static string DetectModsFolder(string savedPath)
        {
            if (!string.IsNullOrWhiteSpace(savedPath) && Directory.Exists(savedPath))
                return savedPath;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string mcDir = Path.Combine(appData, ".minecraft");

            string[] preferred =
            {
                Path.Combine(mcDir, "versions", "modpackdusguri", "mods"),
                Path.Combine(mcDir, "versions", "chaos-server", "mods"),
                Path.Combine(mcDir, "versions", "chaos", "mods"),
            };

            foreach (var p in preferred)
                if (Directory.Exists(p)) return p;

            string versionsDir = Path.Combine(mcDir, "versions");
            if (Directory.Exists(versionsDir))
            {
                try
                {
                    var dirs = Directory.GetDirectories(versionsDir);
                    foreach (var d in dirs)
                    {
                        string m = Path.Combine(d, "mods");
                        if (Directory.Exists(m) && Directory.GetFiles(m, "*mineradio*.jar").Length > 0)
                            return m;
                    }
                    foreach (var d in dirs)
                    {
                        string m = Path.Combine(d, "mods");
                        if (Directory.Exists(m) && Directory.GetFiles(m, "*.jar").Length > 40)
                            return m;
                    }
                }
                catch { }
            }

            // Default for brand-new player: create under versions/modpackdusguri/mods
            return Path.Combine(mcDir, "versions", "modpackdusguri", "mods");
        }

        public static string DetectTLauncher(string savedPath)
        {
            if (!string.IsNullOrWhiteSpace(savedPath) && File.Exists(savedPath))
                return savedPath;

            string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string publicDesktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);

            string[] candidates =
            {
                Path.Combine(appData, ".minecraft", "TLauncher.exe"),
                Path.Combine(appData, ".tlauncher", "starter", "TLauncher.exe"),
                Path.Combine(desktop, "TLauncher.lnk"),
                Path.Combine(desktop, "TLauncher.exe"),
                Path.Combine(publicDesktop, "TLauncher.lnk"),
            };

            foreach (var c in candidates)
                if (File.Exists(c)) return c;

            return "";
        }

        public static async Task<ModpackManifest> FetchManifestAsync()
        {
            // 1. GitHub Contents API (zero-second cache!)
            try
            {
                using (var req = new HttpRequestMessage(HttpMethod.Get, API_MANIFEST_URL))
                {
                    req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github.raw+json");
                    using (var resp = await Http.SendAsync(req))
                    {
                        if (resp.IsSuccessStatusCode)
                        {
                            string body = await resp.Content.ReadAsStringAsync();
                            var m = Json.Deserialize<ModpackManifest>(body);
                            if (m != null && m.mods != null && m.mods.Count > 0) return m;
                        }
                    }
                }
            }
            catch { }

            // 2. Fallback to raw.githubusercontent.com
            string rawUrl = RAW_MANIFEST_URL + "?t=" + DateTime.UtcNow.Ticks;
            string rawBody = await Http.GetStringAsync(rawUrl);
            var manifest = Json.Deserialize<ModpackManifest>(rawBody);
            if (manifest == null || manifest.mods == null)
                throw new Exception("Manifesto inválido retornado pelo GitHub.");
            return manifest;
        }

        public static string ComputeSha256(string filePath)
        {
            using (var sha = SHA256.Create())
            using (var fs = File.OpenRead(filePath))
            {
                byte[] hash = sha.ComputeHash(fs);
                var sb = new StringBuilder(64);
                foreach (byte b in hash) sb.Append(b.ToString("x2"));
                return sb.ToString();
            }
        }

        private static bool MatchesWildcard(string fileName, string pattern)
        {
            string regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return Regex.IsMatch(fileName, regex, RegexOptions.IgnoreCase);
        }

        /// <summary>
        /// Escaneia a pasta de mods.
        /// deepVerify = false (modo rápido "Verificar Atualizações"): confere nome + tamanho (instantâneo ~50ms), e SHA-256 para mods customizados.
        /// deepVerify = true (modo completo "Verificar Arquivos"): valida SHA-256 de TODOS os 309 mods em paralelo!
        /// </summary>
        public static async Task<SyncPlan> BuildPlanAsync(
            ModpackManifest manifest,
            string modsPath,
            bool deepVerify,
            Action<int, int, string> onScanProgress = null,
            CancellationToken ct = default,
            bool strictSync = true)
        {
            return await Task.Run(() =>
            {
                var plan = new SyncPlan
                {
                    TotalManagedCount = manifest.mods.Count
                };

                bool dirExists = Directory.Exists(modsPath);
                int existingJarCount = dirExists ? Directory.GetFiles(modsPath, "*.jar").Length : 0;
                plan.IsFullInstall = existingJarCount < 20;

                var keepNames = new HashSet<string>(
                    manifest.mods.Select(m => m.filename.ToLowerInvariant())
                );

                // 1. Extra / obsolete mods to remove
                if (dirExists)
                {
                    foreach (string fullPath in Directory.GetFiles(modsPath, "*.jar"))
                    {
                        string fn = Path.GetFileName(fullPath);
                        if (keepNames.Contains(fn.ToLowerInvariant())) continue;

                        if (strictSync)
                        {
                            // Strict mirror mode: any .jar not in official manifest.mods is removed
                            plan.ToRemove.Add(fullPath);
                        }
                        else if (manifest.remove != null)
                        {
                            foreach (string pat in manifest.remove)
                            {
                                if (MatchesWildcard(fn, pat))
                                {
                                    plan.ToRemove.Add(fullPath);
                                    break;
                                }
                            }
                        }
                    }
                }

                // 2. Check all 309 mods (parallel SHA-256 in deepVerify mode)
                var toDownloadBag = new ConcurrentBag<ModEntry>();
                int scanned = 0;
                int upToDate = 0;
                int total = manifest.mods.Count;

                Parallel.ForEach(
                    manifest.mods,
                    new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount, CancellationToken = ct },
                    mod =>
                    {
                        string target = Path.Combine(modsPath, mod.filename);
                        bool ok = false;

                        if (dirExists && File.Exists(target))
                        {
                            var fi = new FileInfo(target);
                            bool sizeMatches = (mod.size <= 0 || fi.Length == mod.size);
                            if (sizeMatches)
                            {
                                if (deepVerify || string.Equals(mod.source, "github", StringComparison.OrdinalIgnoreCase))
                                {
                                    string hash = ComputeSha256(target);
                                    ok = string.IsNullOrEmpty(mod.sha256) ||
                                         hash.Equals(mod.sha256, StringComparison.OrdinalIgnoreCase);
                                }
                                else
                                {
                                    ok = true;
                                }
                            }
                        }

                        if (ok) Interlocked.Increment(ref upToDate);
                        else toDownloadBag.Add(mod);

                        int cur = Interlocked.Increment(ref scanned);
                        if (onScanProgress != null && (cur % 8 == 0 || cur == total))
                            onScanProgress(cur, total, mod.filename);
                    }
                );

                plan.ToDownload = toDownloadBag.OrderBy(m => m.filename, StringComparer.OrdinalIgnoreCase).ToList();
                plan.UpToDateCount = upToDate;
                plan.TotalDownloadBytes = plan.ToDownload.Sum(m => Math.Max(0, m.size));
                return plan;
            }, ct);
        }

        public static async Task ExecuteSyncAsync(
            SyncPlan plan,
            string modsPath,
            int maxParallel,
            Action<string, string> onLog,
            Action<double, double, string, string> onProgress,
            CancellationToken ct)
        {
            Directory.CreateDirectory(modsPath);

            // 1. Remove obsolete mods
            var removedNames = new List<string>();
            foreach (string rf in plan.ToRemove)
            {
                ct.ThrowIfCancellationRequested();
                string fn = Path.GetFileName(rf);
                try
                {
                    if (File.Exists(rf)) File.Delete(rf);
                    removedNames.Add(fn);
                    onLog("DEL", fn);
                }
                catch (Exception ex)
                {
                    onLog("ERR", $"Falha ao remover {fn}: {ex.Message}");
                }
            }
            if (removedNames.Count > 0)
                CleanTLauncherAdditional(modsPath, removedNames, onLog);

            // 2. Parallel download with live speed + dual progress
            int totalFiles = plan.ToDownload.Count;
            if (totalFiles == 0)
            {
                onProgress(100, 100, "Todos os arquivos estão sincronizados.", "100%");
                return;
            }

            long totalBytes = Math.Max(1, plan.TotalDownloadBytes);
            long downloadedBytes = 0;
            int completedFiles = 0;
            long lastUiMs = 0;
            var sw = Stopwatch.StartNew();
            var sem = new SemaphoreSlim(Math.Max(1, Math.Min(8, maxParallel)));
            var errors = new ConcurrentBag<string>();
            var activeFileName = "";
            double activeFilePct = 0;

            var tasks = plan.ToDownload.Select(async mod =>
            {
                await sem.WaitAsync(ct);
                try
                {
                    ct.ThrowIfCancellationRequested();
                    string dest = Path.Combine(modsPath, mod.filename);
                    string tmp = dest + ".tmp";

                    for (int attempt = 1; attempt <= 3; attempt++)
                    {
                        long fileRead = 0;
                        try
                        {
                            if (File.Exists(tmp)) File.Delete(tmp);

                            using (var resp = await DownloadHttp.GetAsync(mod.url, HttpCompletionOption.ResponseHeadersRead, ct))
                            {
                                resp.EnsureSuccessStatusCode();
                                long fileLen = resp.Content.Headers.ContentLength ?? Math.Max(1, mod.size);

                                using (var src = await resp.Content.ReadAsStreamAsync())
                                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                                {
                                    byte[] buf = new byte[65536];
                                    int r;
                                    while ((r = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                                    {
                                        await dst.WriteAsync(buf, 0, r, ct);
                                        fileRead += r;
                                        long curTotal = Interlocked.Add(ref downloadedBytes, r);
                                        activeFileName = mod.filename;
                                        activeFilePct = Math.Min(100.0, (fileRead * 100.0) / Math.Max(1, fileLen));

                                        long nowMs = sw.ElapsedMilliseconds;
                                        long prevMs = Interlocked.Read(ref lastUiMs);
                                        if (nowMs - prevMs >= 80 && Interlocked.CompareExchange(ref lastUiMs, nowMs, prevMs) == prevMs)
                                        {
                                            double overallPct = Math.Min(99.5, (curTotal * 100.0) / totalBytes);
                                            double secs = Math.Max(0.25, nowMs / 1000.0);
                                            double mbps = (curTotal / (1024.0 * 1024.0)) / secs;
                                            long remBytes = Math.Max(0, totalBytes - curTotal);
                                            double etaSec = mbps > 0.05 ? (remBytes / (1024.0 * 1024.0)) / mbps : 0;
                                            string eta = TimeSpan.FromSeconds(Math.Min(3599, etaSec)).ToString(@"mm\:ss");
                                            string metrics = $"{mbps:F1} MB/s  •  {completedFiles}/{totalFiles} mods  •  ETA {eta}";

                                            onProgress(overallPct, activeFilePct, $"Baixando {activeFileName}...", metrics);
                                        }
                                    }
                                }
                            }

                            // Verify SHA-256
                            if (!string.IsNullOrEmpty(mod.sha256))
                            {
                                string actual = ComputeSha256(tmp);
                                if (!actual.Equals(mod.sha256, StringComparison.OrdinalIgnoreCase))
                                    throw new Exception("Hash SHA-256 inválido");
                            }

                            if (File.Exists(dest)) File.Delete(dest);
                            File.Move(tmp, dest);

                            int doneNow = Interlocked.Increment(ref completedFiles);
                            onLog("OK", $"{mod.filename} ({FormatSize(mod.size)})");
                            double overallDone = Math.Min(100.0, (Interlocked.Read(ref downloadedBytes) * 100.0) / totalBytes);
                            double sNow = Math.Max(0.25, sw.Elapsed.TotalSeconds);
                            double spd = (Interlocked.Read(ref downloadedBytes) / (1024.0 * 1024.0)) / sNow;
                            onProgress(overallDone, 100, $"Concluído: {mod.filename}", $"{spd:F1} MB/s  •  {doneNow}/{totalFiles} mods");
                            return;
                        }
                        catch (OperationCanceledException)
                        {
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                            throw;
                        }
                        catch (Exception ex)
                        {
                            if (fileRead > 0) Interlocked.Add(ref downloadedBytes, -fileRead);
                            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                            if (attempt == 3)
                            {
                                errors.Add($"{mod.filename}: {ex.Message}");
                                onLog("ERR", $"{mod.filename}: {ex.Message}");
                            }
                            else
                            {
                                await Task.Delay(700 * attempt, ct);
                            }
                        }
                    }
                }
                finally
                {
                    sem.Release();
                }
            }).ToList();

            await Task.WhenAll(tasks);

            if (!errors.IsEmpty)
                throw new Exception($"Falha ao baixar {errors.Count} mod(s):\n" + string.Join("\n", errors.Take(5)));

            onProgress(100, 100, $"Sincronização concluída ({totalFiles} mod(s) instalados)!", $"{totalFiles}/{totalFiles} mods • 100%");
        }

        private static void CleanTLauncherAdditional(string modsPath, List<string> removedNames, Action<string, string> onLog)
        {
            try
            {
                string versionDir = Path.GetDirectoryName(modsPath);
                if (string.IsNullOrEmpty(versionDir)) return;
                string tlFile = Path.Combine(versionDir, "TLauncherAdditional.json");
                if (!File.Exists(tlFile)) return;

                string raw = File.ReadAllText(tlFile, Encoding.UTF8);
                var root = Json.Deserialize<Dictionary<string, object>>(raw);
                if (root == null || !root.ContainsKey("modpack")) return;
                var mp = root["modpack"] as Dictionary<string, object>;
                var ver = mp?["version"] as Dictionary<string, object>;
                var mods = ver?["mods"] as System.Collections.ArrayList;
                if (mods == null) return;

                var rmSet = new HashSet<string>(removedNames, StringComparer.OrdinalIgnoreCase);
                var kept = new System.Collections.ArrayList();
                int dropped = 0;

                foreach (var entryObj in mods)
                {
                    var entry = entryObj as Dictionary<string, object>;
                    var ev = entry?["version"] as Dictionary<string, object>;
                    var meta = ev?["metadata"] as Dictionary<string, object>;
                    string p = meta?["path"] as string ?? "";
                    string fn = Path.GetFileName(p);
                    if (!string.IsNullOrEmpty(fn) && rmSet.Contains(fn))
                        dropped++;
                    else
                        kept.Add(entryObj);
                }

                if (dropped > 0)
                {
                    ver["mods"] = kept;
                    File.WriteAllText(tlFile, Json.Serialize(root), Encoding.UTF8);
                    onLog("INFO", $"TLauncherAdditional.json limpo ({dropped} entrada(s))");
                }
            }
            catch { }
        }

        public static bool IsNewerVersion(string remoteVersion, string currentVersion)
        {
            if (string.IsNullOrWhiteSpace(remoteVersion)) return false;
            try
            {
                var r = new Version(remoteVersion.Trim().TrimStart('v', 'V'));
                var c = new Version(currentVersion.Trim().TrimStart('v', 'V'));
                return r > c;
            }
            catch { return false; }
        }

        public static string GetShaderpacksFolder(string modsPath)
        {
            try
            {
                string profDir = Path.GetDirectoryName(modsPath);
                if (!string.IsNullOrEmpty(profDir))
                    return Path.Combine(profDir, "shaderpacks");
            }
            catch { }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "shaderpacks");
        }

        public static async Task DownloadShaderAsync(ShaderEntry shader, string modsPath, Action<double> onPct, CancellationToken ct)
        {
            string dir = GetShaderpacksFolder(modsPath);
            Directory.CreateDirectory(dir);
            string dest = Path.Combine(dir, shader.filename);
            string tmp = dest + ".tmp";

            using (var resp = await DownloadHttp.GetAsync(shader.url, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? Math.Max(1, shader.size);
                long read = 0;
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    byte[] buf = new byte[65536];
                    int r;
                    while ((r = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, r, ct);
                        read += r;
                        onPct?.Invoke(Math.Min(100.0, (read * 100.0) / Math.Max(1, total)));
                    }
                }
            }
            if (File.Exists(dest)) File.Delete(dest);
            File.Move(tmp, dest);
        }

        public static async Task ApplySelfUpdateAsync(string downloadUrl, Action<double> onPct, CancellationToken ct)
        {
            string currentExe = Process.GetCurrentProcess().MainModule.FileName;
            string newExe = currentExe + ".new";
            string batPath = Path.Combine(Path.GetTempPath(), "chaos_self_update_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".cmd");

            using (var resp = await DownloadHttp.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                long total = resp.Content.Headers.ContentLength ?? (3 * 1024 * 1024);
                long read = 0;
                using (var src = await resp.Content.ReadAsStreamAsync())
                using (var dst = new FileStream(newExe, FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
                {
                    byte[] buf = new byte[65536];
                    int r;
                    while ((r = await src.ReadAsync(buf, 0, buf.Length, ct)) > 0)
                    {
                        await dst.WriteAsync(buf, 0, r, ct);
                        read += r;
                        onPct?.Invoke(Math.Min(100.0, (read * 100.0) / Math.Max(1, total)));
                    }
                }
            }

            string script =
                "@echo off\r\n" +
                "timeout /t 1 /nobreak >nul\r\n" +
                ":retry\r\n" +
                $"move /y \"{newExe}\" \"{currentExe}\" >nul 2>&1\r\n" +
                "if errorlevel 1 (\r\n" +
                "  timeout /t 1 /nobreak >nul\r\n" +
                "  goto retry\r\n" +
                ")\r\n" +
                $"start \"\" \"{currentExe}\"\r\n" +
                "del \"%~f0\"\r\n";

            File.WriteAllText(batPath, script, Encoding.Default);
            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"{batPath}\"",
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                UseShellExecute = false
            });
        }

        public static string FormatSize(long bytes)
        {
            if (bytes >= 1024L * 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
            if (bytes >= 1024L * 1024L) return $"{bytes / (1024.0 * 1024.0):F1} MB";
            if (bytes >= 1024L) return $"{bytes / 1024.0:F0} KB";
            return $"{bytes} B";
        }

        public static string BeautifyModName(string filename)
        {
            string s = Path.GetFileNameWithoutExtension(filename);
            s = Regex.Replace(s, @"[-_+](neoforge|forge|fabric|mc)?[-_+]?1\.21(\.1)?.*$", "", RegexOptions.IgnoreCase);
            s = Regex.Replace(s, @"[-_+]v?\d+\.\d+.*$", "", RegexOptions.IgnoreCase);
            s = s.Replace("_", " ").Replace("-", " ").Trim();
            return string.IsNullOrWhiteSpace(s) ? filename : s;
        }
    }
}
