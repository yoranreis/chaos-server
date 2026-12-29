using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;

namespace ChaosLauncher
{
    public static class IconCacheService
    {
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim NetGate = new SemaphoreSlim(6);
        private static readonly ConcurrentDictionary<string, BitmapImage> MemCache = new ConcurrentDictionary<string, BitmapImage>(StringComparer.OrdinalIgnoreCase);

        private static string CacheDir => Path.Combine(UpdaterEngine.AppDataDir, "icons");

        private static HttpClient CreateClient()
        {
            var c = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            c.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "ChaosLauncher/" + UpdaterEngine.LAUNCHER_VERSION);
            return c;
        }

        private static string HashKey(string url)
        {
            using (var md5 = MD5.Create())
            {
                byte[] b = md5.ComputeHash(Encoding.UTF8.GetBytes(url));
                var sb = new StringBuilder(32);
                foreach (byte x in b) sb.Append(x.ToString("x2"));
                return sb.ToString();
            }
        }

        public static BitmapImage TryGetCachedSync(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            if (MemCache.TryGetValue(url, out var cached)) return cached;
            return null;
        }

        public static async Task<BitmapImage> GetImageAsync(string url, int decodeWidth = 48)
        {
            if (string.IsNullOrWhiteSpace(url)) return null;
            string cacheKey = url + "|" + decodeWidth;
            if (MemCache.TryGetValue(cacheKey, out var mem)) return mem;

            // WPF net48 does not reliably decode .webp natively without OS codec; skip .webp cleanly
            if (url.EndsWith(".webp", StringComparison.OrdinalIgnoreCase))
                return null;

            string localPath = Path.Combine(CacheDir, HashKey(url) + ".img");
            byte[] bytes = null;

            try
            {
                if (File.Exists(localPath))
                {
                    bytes = File.ReadAllBytes(localPath);
                }
                else
                {
                    await NetGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (File.Exists(localPath))
                        {
                            bytes = File.ReadAllBytes(localPath);
                        }
                        else
                        {
                            using (var resp = await Http.GetAsync(url).ConfigureAwait(false))
                            {
                                if (!resp.IsSuccessStatusCode) return null;
                                bytes = await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                                if (bytes != null && bytes.Length > 32 && bytes.Length < 2 * 1024 * 1024)
                                {
                                    Directory.CreateDirectory(CacheDir);
                                    File.WriteAllBytes(localPath, bytes);
                                }
                            }
                        }
                    }
                    finally
                    {
                        NetGate.Release();
                    }
                }

                if (bytes == null || bytes.Length < 32) return null;

                var bmp = new BitmapImage();
                using (var ms = new MemoryStream(bytes))
                {
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.DecodePixelWidth = decodeWidth;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                }

                MemCache[cacheKey] = bmp;
                return bmp;
            }
            catch
            {
                try { if (File.Exists(localPath)) File.Delete(localPath); } catch { }
                return null;
            }
        }
    }
}
